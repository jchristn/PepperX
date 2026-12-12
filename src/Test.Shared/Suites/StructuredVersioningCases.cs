namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.Database.Postgresql.Implementations;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using Test.Shared.Suites.EngineContract;
    using Touchstone.Core;

    /// <summary>
    /// Versioning cases for structured values (D10, V23): every content-changing command keeps the value it changed as
    /// a noncurrent version, readable member by member; no-op and bookkeeping commands keep none. They run on the
    /// Durable target only: Memory keeps the latest structured version until V24, which enables them there (remove
    /// their entries from <see cref="MemorySkips"/>).
    /// </summary>
    internal static class StructuredVersioningCases
    {
        #region Public-Members

        /// <summary>
        /// The cases' skips on the Memory target.
        /// </summary>
        internal static readonly IReadOnlyDictionary<string, string> MemorySkips = new Dictionary<string, string>
        {
            { "StructuredPerCommand", _MemoryReason },
            { "StructuredMulti", _MemoryReason },
            { "StructuredReplaceDelete", _MemoryReason },
            { "StructuredSuspended", _MemoryReason },
            { "StructuredPromotion", _MemoryReason },
            { "StructuredCompactionBlocking", _MemoryReason },
            { "StructuredSearch", _MemoryReason },
            { "StructuredRetention", _MemoryReason },
            { "StructuredAtomic", _MemoryReason },
            { "StructuredPromotionSnapshot", "Snapshot files and extent references are a Durable-mode feature" }
        };

        #endregion

        #region Private-Members

        private const string _Suite = "Versioning";
        private const string _MemoryReason = "Memory keeps only the latest structured version until V24";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add the cases.
        /// </summary>
        /// <param name="cases">Case list.</param>
        internal static void Add(List<TestCaseDescriptor> cases)
        {
            cases.Add(DbTest.StackCase(_Suite, "StructuredPerCommand", "Structured values: one version per content-changing command; no-op and bookkeeping commands keep none (D10)", async (stack, ct) =>
            {
                Fixture f = await Fixture.CreateAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                try
                {
                    await f.Expect(":1\r\n", ct, "HSET", "h", "f", "1");
                    string v1 = (await f.VersionsAsync("h", ct))[0].VersionId;
                    await f.Expect(":0\r\n", ct, "HSET", "h", "f", "2");
                    string v2 = (await f.VersionsAsync("h", ct))[0].VersionId;
                    await f.Expect(":1\r\n", ct, "HSET", "h", "g", "3");
                    List<ObjectVersion> versions = await f.VersionsAsync("h", ct);
                    Check.Equal(3, versions.Count, "three versions");
                    Check.True(versions[0].IsLatest && !versions[1].IsLatest && !versions[2].IsLatest, "only the newest is latest");
                    Check.Equal(v2, versions[1].VersionId, "the second command's version kept its ID");
                    Check.Equal(v1, versions[2].VersionId, "the first command's version kept its ID");
                    Check.True(versions[0].VersionId != v2 && v2 != v1, "every command made a new version ID");

                    List<Extent> noncurrent = await f.NoncurrentAsync("h", ct);
                    Check.Equal(2, noncurrent.Count, "two noncurrent rows");
                    Check.Equal("f=2", await f.DescribeAsync(noncurrent[0], ct), "the newer noncurrent version's members");
                    Check.Equal("f=1", await f.DescribeAsync(noncurrent[1], ct), "the older noncurrent version's members");
                    await f.CheckCountersAsync(2, ct);

                    // No-ops change nothing and keep no version.
                    await f.Expect(":0\r\n", ct, "HDEL", "h", "missing");
                    await f.Expect(":1\r\n", ct, "SADD", "s", "a");
                    await f.Expect(":0\r\n", ct, "SADD", "s", "a");
                    await f.Expect(":0\r\n", ct, "SREM", "s", "missing");
                    await f.Expect(":1\r\n", ct, "ZADD", "z", "1", "a");
                    await f.Expect(":0\r\n", ct, "ZADD", "z", "1", "a");
                    await f.Expect(":0\r\n", ct, "ZREM", "z", "missing");
                    await f.Expect(":1\r\n", ct, "RPUSH", "l", "a");
                    await f.Expect(":0\r\n", ct, "LREM", "l", "0", "missing");
                    await f.Expect("+OK\r\n", ct, "LTRIM", "l", "0", "-1");
                    await f.Expect("$1\r\n2\r\n", ct, "HGET", "h", "f");
                    Check.Equal(3, (await f.VersionsAsync("h", ct)).Count, "reads and HDEL of a missing field keep no version");
                    Check.Equal(1, (await f.VersionsAsync("s", ct)).Count, "SADD of a member and SREM of a missing one keep no version");
                    Check.Equal(1, (await f.VersionsAsync("z", ct)).Count, "ZADD of an unchanged score and ZREM of a missing member keep no version");
                    Check.Equal(1, (await f.VersionsAsync("l", ct)).Count, "LREM of a missing element and a whole-list LTRIM keep no version");

                    // Bookkeeping changes the current version in place.
                    await f.Expect("*1\r\n:1\r\n", ct, "HEXPIRE", "h", "1000", "FIELDS", "1", "f");
                    await f.Expect("*1\r\n:1\r\n", ct, "HPERSIST", "h", "FIELDS", "1", "f");
                    await f.Expect("*1\r\n:1\r\n", ct, "SEXPIRE", "s", "1000", "MEMBERS", "1", "a");
                    Check.Equal(3, (await f.VersionsAsync("h", ct)).Count, "field TTL keeps no version");
                    Check.Equal(1, (await f.VersionsAsync("s", ct)).Count, "member TTL keeps no version");
                    string id = await f.Run(ct, "XADD", "x", "*", "a", "1");
                    Check.True(id.StartsWith("$", StringComparison.Ordinal), "XADD");
                    await f.Expect("+OK\r\n", ct, "XGROUP", "CREATE", "x", "g", "0");
                    await f.Run(ct, "XREADGROUP", "GROUP", "g", "c", "COUNT", "1", "STREAMS", "x", ">");
                    Check.Equal(1, (await f.VersionsAsync("x", ct)).Count, "consumer groups and pending entries keep no version");
                    await f.Run(ct, "XADD", "x", "*", "b", "2");
                    Check.Equal(2, (await f.VersionsAsync("x", ct)).Count, "XADD keeps a version");
                    Check.Equal("entries=1", await f.DescribeAsync((await f.NoncurrentAsync("x", ct))[0], ct), "the stream as it was");
                    await f.CheckCountersAsync(3, ct);
                }
                finally
                {
                    f.Dispose();
                }
            }));

            cases.Add(DbTest.StackCase(_Suite, "StructuredMulti", "Structured values: each command of a MULTI keeps its own version (D10)", async (stack, ct) =>
            {
                Fixture f = await Fixture.CreateAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                try
                {
                    await f.Expect(":1\r\n", ct, "HSET", "h", "a", "0");
                    IDataTypeTransactionEngine tx = (IDataTypeTransactionEngine)f.Engine;
                    DataTypeTransactionRequest request = new DataTypeTransactionRequest();
                    request.Entries.Add(new DataTypeTransactionEntry(f.Context, DataTypeCommandParser.Parse(new string[] { "HSET", "h", "a", "1" })));
                    request.Entries.Add(new DataTypeTransactionEntry(f.Context, DataTypeCommandParser.Parse(new string[] { "HDEL", "h", "missing" })));
                    request.Entries.Add(new DataTypeTransactionEntry(f.Context, DataTypeCommandParser.Parse(new string[] { "HSET", "h", "b", "2" })));
                    request.Entries.Add(new DataTypeTransactionEntry(f.Context, DataTypeCommandParser.Parse(new string[] { "RPUSH", "l", "x" })));
                    request.Entries.Add(new DataTypeTransactionEntry(f.Context, DataTypeCommandParser.Parse(new string[] { "RPUSH", "l", "y" })));
                    DataTypeTransactionResult result = await tx.TransactionExecuteAsync(f.Context, request, ct);
                    Check.True(result.Executed, "executed");
                    Check.Equal(3, (await f.VersionsAsync("h", ct)).Count, "h: the first write and two commands of the MULTI");
                    Check.Equal(2, (await f.VersionsAsync("l", ct)).Count, "l: created, then one more version");
                    List<Extent> h = await f.NoncurrentAsync("h", ct);
                    Check.Equal("a=1", await f.DescribeAsync(h[0], ct), "the value between the two HSETs");
                    Check.Equal("a=0", await f.DescribeAsync(h[1], ct), "the value before the MULTI");
                    Check.Equal("x", await f.DescribeAsync((await f.NoncurrentAsync("l", ct))[0], ct), "the list after its first command");
                    await f.CheckCountersAsync(3, ct);
                }
                finally
                {
                    f.Dispose();
                }
            }));

            cases.Add(DbTest.StackCase(_Suite, "StructuredReplaceDelete", "Structured values: replaced, deleted, renamed, and emptied values stay as noncurrent versions (D10)", async (stack, ct) =>
            {
                Fixture f = await Fixture.CreateAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                try
                {
                    await f.Expect(":2\r\n", ct, "RPUSH", "l", "a", "b");
                    await f.Expect("+OK\r\n", ct, "SET", "l", "str");
                    List<ObjectVersion> l = await f.VersionsAsync("l", ct);
                    Check.Equal(2, l.Count, "the string and the replaced list");
                    Check.True(l[1].ValueType == ValueTypeEnum.List, "the list is the noncurrent version");
                    Check.Equal("a,b", await f.DescribeAsync((await f.NoncurrentAsync("l", ct))[0], ct), "the replaced list's elements");

                    await f.Expect(":1\r\n", ct, "HSET", "h", "f", "v");
                    await f.Expect(":1\r\n", ct, "DEL", "h");
                    List<ObjectVersion> h = await f.VersionsAsync("h", ct);
                    Check.Equal(2, h.Count, "a marker and the deleted hash");
                    Check.True(h[0].IsDeleteMarker && h[0].IsLatest, "the marker is latest");
                    Check.Equal("f=v", await f.DescribeAsync((await f.NoncurrentAsync("h", ct))[0], ct), "the deleted hash's fields");

                    await f.Expect(":1\r\n", ct, "SADD", "r", "m");
                    await f.Expect("+OK\r\n", ct, "RENAME", "r", "r2");
                    List<ObjectVersion> r = await f.VersionsAsync("r", ct);
                    Check.Equal(2, r.Count, "the source key: a marker and the set it held");
                    Check.True(r[0].IsDeleteMarker, "marker");
                    Check.Equal("m", await f.DescribeAsync((await f.NoncurrentAsync("r", ct))[0], ct), "the renamed set as it was at the source");
                    Check.Equal(1, (await f.VersionsAsync("r2", ct)).Count, "the destination has one version");
                    await f.Expect(":1\r\n", ct, "SADD", "r2", "n");
                    Check.Equal(2, (await f.VersionsAsync("r2", ct)).Count, "the renamed value is versioned at its new key");

                    // A command that empties a value deletes it: the value it emptied is kept, then a marker.
                    await f.Expect(":2\r\n", ct, "SADD", "e", "x", "y");
                    await f.Expect(":2\r\n", ct, "SREM", "e", "x", "y");
                    List<ObjectVersion> e = await f.VersionsAsync("e", ct);
                    Check.Equal(2, e.Count, "a marker and the set before the SREM");
                    Check.True(e[0].IsDeleteMarker, "marker");
                    Check.Equal("x,y", await f.DescribeAsync((await f.NoncurrentAsync("e", ct))[0], ct), "the emptied set's members");
                    await f.Expect(":1\r\n", ct, "RPUSH", "p", "only");
                    await f.Expect("$4\r\nonly\r\n", ct, "LPOP", "p");
                    Check.Equal(2, (await f.VersionsAsync("p", ct)).Count, "LPOP of the last element: a marker and the list");

                    // STORE over a value replaces it; an empty result deletes it.
                    await f.Expect(":1\r\n", ct, "SADD", "d", "old");
                    await f.Expect(":1\r\n", ct, "SADD", "src", "new");
                    await f.Expect(":1\r\n", ct, "SUNIONSTORE", "d", "src");
                    Check.Equal(2, (await f.VersionsAsync("d", ct)).Count, "the stored set and the replaced one");
                    Check.Equal("old", await f.DescribeAsync((await f.NoncurrentAsync("d", ct))[0], ct), "the replaced set");
                    await f.Expect(":0\r\n", ct, "SINTERSTORE", "d", "src", "missing");
                    List<ObjectVersion> d = await f.VersionsAsync("d", ct);
                    Check.Equal(3, d.Count, "an empty result leaves a marker over both sets");
                    Check.True(d[0].IsDeleteMarker, "marker");

                    Container row = await f.RowAsync(ct);
                    Check.Equal(5L, row.DeleteMarkerCount, "markers for h, r, e, p, and d");
                    await f.CheckCountersAsync(-1, ct);
                }
                finally
                {
                    f.Dispose();
                }
            }));

            cases.Add(DbTest.StackCase(_Suite, "StructuredSuspended", "Structured values, Suspended: a null version changes in place; a real version is kept and the key's other null version goes (D10)", async (stack, ct) =>
            {
                Fixture f = await Fixture.CreateAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                try
                {
                    await f.Expect(":1\r\n", ct, "HSET", "h", "f", "1");
                    string v1 = (await f.VersionsAsync("h", ct))[0].VersionId;
                    await stack.Containers.SetVersioningAsync(f.Name, ContainerVersioningStateEnum.Suspended, ct);
                    await f.Expect(":0\r\n", ct, "HSET", "h", "f", "2");
                    List<ObjectVersion> h = await f.VersionsAsync("h", ct);
                    Check.Equal(2, h.Count, "the real version is kept");
                    Check.Equal("null", h[0].VersionId, "the current version is null");
                    Check.Equal(v1, h[1].VersionId, "the real version keeps its ID");
                    await f.Expect(":0\r\n", ct, "HSET", "h", "f", "3");
                    Check.Equal(2, (await f.VersionsAsync("h", ct)).Count, "the null version changes in place");
                    await f.Expect("$1\r\n3\r\n", ct, "HGET", "h", "f");

                    await stack.Containers.SetVersioningAsync(f.Name, ContainerVersioningStateEnum.Enabled, ct);
                    await f.Expect(":0\r\n", ct, "HSET", "h", "f", "4");
                    h = await f.VersionsAsync("h", ct);
                    Check.Equal(3, h.Count, "Enabled again: the null version is kept");
                    Check.Equal("null", h[1].VersionId, "the noncurrent null version");
                    string v4 = h[0].VersionId;

                    await stack.Containers.SetVersioningAsync(f.Name, ContainerVersioningStateEnum.Suspended, ct);
                    await f.Expect(":0\r\n", ct, "HSET", "h", "f", "5");
                    h = await f.VersionsAsync("h", ct);
                    Check.Equal(3, h.Count, "the real version is kept and the older null version goes");
                    Check.Equal("null", h[0].VersionId, "current null");
                    Check.Equal(v4, h[1].VersionId, "then the real version the command changed");
                    Check.Equal(v1, h[2].VersionId, "then the first version");
                    List<Extent> noncurrent = await f.NoncurrentAsync("h", ct);
                    Check.Equal("f=4", await f.DescribeAsync(noncurrent[0], ct), "the kept version's members");
                    Check.Equal("f=1", await f.DescribeAsync(noncurrent[1], ct), "the first version's members");

                    await f.Expect(":1\r\n", ct, "DEL", "h");
                    h = await f.VersionsAsync("h", ct);
                    Check.Equal(3, h.Count, "a null marker replaces the null version");
                    Check.True(h[0].IsDeleteMarker && h[0].VersionId == "null", "null marker");
                    await f.CheckCountersAsync(-1, ct);
                }
                finally
                {
                    f.Dispose();
                }
            }));

            cases.Add(DbTest.StackCase(_Suite, "StructuredPromotion", "Structured values: deleting the current version promotes the previous one, which is live and mutable again", async (stack, ct) =>
            {
                Fixture f = await Fixture.CreateAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                try
                {
                    await f.Expect(":1\r\n", ct, "ZADD", "z", "1", "a");
                    await f.Expect(":1\r\n", ct, "ZADD", "z", "2", "b");
                    List<ObjectVersion> z = await f.VersionsAsync("z", ct);
                    await stack.Deletes.DeleteVersionAsync(f.Name, "z", z[0].VersionId, ct);
                    await f.Expect(":1\r\n", ct, "ZCARD", "z");
                    await f.Expect(",1\r\n", ct, "ZSCORE", "z", "a");
                    Check.Equal(1, (await f.VersionsAsync("z", ct)).Count, "one version left");
                    Check.Equal(z[1].VersionId, (await f.VersionsAsync("z", ct))[0].VersionId, "the promoted version keeps its ID");

                    await f.Expect(":1\r\n", ct, "ZADD", "z", "3", "c");
                    await f.Expect(":2\r\n", ct, "ZCARD", "z");
                    List<ObjectVersion> after = await f.VersionsAsync("z", ct);
                    Check.Equal(2, after.Count, "the promoted value changed into a new version");
                    Check.Equal(z[1].VersionId, after[1].VersionId, "the promoted version is noncurrent again");
                    Check.Equal("a:1", await f.DescribeAsync((await f.NoncurrentAsync("z", ct))[0], ct), "its members");
                    await f.CheckCountersAsync(1, ct);
                }
                finally
                {
                    f.Dispose();
                }
            }));

            cases.Add(DbTest.StackCase(_Suite, "StructuredPromotionSnapshot", "Structured values (M7): a promoted copy releases the snapshot file it shared once it has its own; the file stays while another copy or a backup references it", async (stack, ct) =>
            {
                Fixture f = await Fixture.CreateAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                try
                {
                    ExtentReclaimer reclaimer = new ExtentReclaimer(stack.Db, stack.Storage);

                    // One copy, nothing else: the shared file goes as soon as the promoted copy has its own snapshot.
                    Extent sharedA = await f.SharedSnapshotAsync("a", ct);
                    await f.Expect(":0\r\n", ct, "HSET", "a", "f", "2");
                    Extent copyA = (await f.NoncurrentAsync("a", ct))[0];
                    Check.Equal(sharedA.Id, copyA.FileExtentId ?? "", "the copy shares the current snapshot file");
                    await stack.Deletes.DeleteVersionAsync(f.Name, "a", (await f.VersionsAsync("a", ct))[0].VersionId, ct);
                    Extent promotedA = (await stack.Db.Extents.ReadByIdAsync(copyA.Id, ct))!;
                    Check.True(promotedA.State == ExtentStateEnum.Active, "the copy is promoted");
                    Check.Equal(sharedA.Id, promotedA.FileExtentId ?? "", "the promoted copy still needs the shared file");
                    Check.Equal("Retained", await f.StateAsync(sharedA.Id, ct), "the shared file is retained for the promoted copy");
                    Check.True(await stack.Storage.ExistsAsync(sharedA.StorageLocation, ct), "the shared file is kept");
                    using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 0))
                    {
                        Check.True(await writer.WriteSnapshotAsync(copyA.Id, ct), "the promoted copy's own snapshot is written");
                    }
                    promotedA = (await stack.Db.Extents.ReadByIdAsync(copyA.Id, ct))!;
                    Check.True(String.IsNullOrEmpty(promotedA.FileExtentId), "the promoted copy no longer references the shared file");
                    Check.True(promotedA.StorageLocation != sharedA.StorageLocation, "the promoted copy points at its own snapshot");
                    Check.True(promotedA.HasMetadataObject, "the promoted copy keeps its metadata object flag");
                    Check.Equal("(none)", await f.StateAsync(sharedA.Id, ct), "the shared file's row is reclaimed at once");
                    Check.False(await stack.Storage.ExistsAsync(sharedA.StorageLocation, ct), "the shared file is removed at once");
                    Check.True(await stack.Storage.ExistsAsync(promotedA.StorageLocation, ct), "the promoted copy's own snapshot exists");
                    await f.Expect("$1\r\n1\r\n", ct, "HGET", "a", "f");

                    // Two copies share the file and a backup references it: it stays until the last reference goes.
                    Extent sharedB = await f.SharedSnapshotAsync("b", ct);
                    await f.Expect(":0\r\n", ct, "HSET", "b", "f", "2");
                    await f.Expect(":0\r\n", ct, "HSET", "b", "f", "3");
                    List<Extent> copies = await f.NoncurrentAsync("b", ct);
                    Check.Equal(2, copies.Count, "two copies");
                    Check.True(copies[0].FileExtentId == sharedB.Id && copies[1].FileExtentId == sharedB.Id, "both copies share the snapshot file");
                    Backup backup = new Backup { Id = IdGenerator.GenerateBackupId(), Name = "m7", ContainerId = f.Row.Id, ContainerName = f.Name, State = BackupStateEnum.Completed, CompletedUtc = DateTime.UtcNow };
                    await stack.Db.Backups!.RegisterAsync(backup, new List<Extent> { sharedB }, ct);

                    await stack.Deletes.DeleteVersionAsync(f.Name, "b", (await f.VersionsAsync("b", ct))[0].VersionId, ct);
                    Check.Equal("Active", await f.StateAsync(copies[0].Id, ct), "the newer copy is promoted");
                    using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 0))
                    {
                        Check.True(await writer.WriteSnapshotAsync(copies[0].Id, ct), "the promoted copy's own snapshot is written");
                    }
                    Check.True(String.IsNullOrEmpty((await stack.Db.Extents.ReadByIdAsync(copies[0].Id, ct))!.FileExtentId), "the promoted copy released its reference");
                    Check.Equal("Retained", await f.StateAsync(sharedB.Id, ct), "the other copy and the backup keep the file");
                    Check.True(await stack.Storage.ExistsAsync(sharedB.StorageLocation, ct), "the file is kept for the other copy");
                    await f.Expect("$1\r\n2\r\n", ct, "HGET", "b", "f");

                    await stack.Deletes.DeleteVersionAsync(f.Name, "b", copies[1].VersionId, ct);
                    Check.Equal("(none)", await f.StateAsync(copies[1].Id, ct), "the older copy is removed");
                    Check.Equal("Retained", await f.StateAsync(sharedB.Id, ct), "the backup still keeps the file");
                    Check.True(await stack.Storage.ExistsAsync(sharedB.StorageLocation, ct), "the file is kept for the backup");
                    await stack.Janitor.RunOnceAsync(ct);
                    Check.Equal("Retained", await f.StateAsync(sharedB.Id, ct), "the janitor keeps a file a backup references");

                    IReadOnlyList<Extent>? released = await stack.Db.Backups.DeleteAsync(backup.Id, ct);
                    await reclaimer.ReclaimManyAsync(released ?? new List<Extent>(), ct);
                    Check.Equal("(none)", await f.StateAsync(sharedB.Id, ct), "the file's row is reclaimed with the last reference");
                    Check.False(await stack.Storage.ExistsAsync(sharedB.StorageLocation, ct), "the file is removed with the last reference");
                    await f.Expect("$1\r\n2\r\n", ct, "HGET", "b", "f");
                    await f.CheckCountersAsync(0, ct);
                }
                finally
                {
                    f.Dispose();
                }
            }));

            cases.Add(DbTest.StackCase(_Suite, "StructuredCompactionBlocking", "Structured values: compaction feeds only current series; blocking pops keep a version", async (stack, ct) =>
            {
                Fixture f = await Fixture.CreateAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                try
                {
                    await f.Expect("+OK\r\n", ct, "TS.CREATE", "src");
                    await f.Expect("+OK\r\n", ct, "TS.CREATE", "dst");
                    await f.Expect("+OK\r\n", ct, "TS.CREATERULE", "src", "dst", "AGGREGATION", "sum", "10");
                    int before = (await f.VersionsAsync("src", ct)).Count;
                    await f.Expect(":1\r\n", ct, "TS.ADD", "src", "1", "5");
                    await f.Expect(":2\r\n", ct, "TS.ADD", "src", "2", "5");
                    Check.Equal(before + 2, (await f.VersionsAsync("src", ct)).Count, "each TS.ADD keeps a version of the source");
                    int dstBefore = (await f.VersionsAsync("dst", ct)).Count;
                    await f.Expect(":12\r\n", ct, "TS.ADD", "src", "12", "1");
                    Check.Equal(dstBefore + 1, (await f.VersionsAsync("dst", ct)).Count, "the closed bucket made one version of the destination");
                    string range = await f.Run(ct, "TS.RANGE", "dst", "-", "+");
                    Check.True(range.StartsWith("*1\r\n", StringComparison.Ordinal), "one compacted sample, fed once: " + range);
                    Check.True(range.Contains("10", StringComparison.Ordinal), "the bucket sum is 10, not doubled by noncurrent copies: " + range);

                    await f.Expect(":3\r\n", ct, "RPUSH", "q", "a", "b", "c");
                    await f.Expect("*2\r\n$1\r\nq\r\n$1\r\na\r\n", ct, "BLPOP", "q", "0");
                    await f.Expect("$1\r\nb\r\n", ct, "BLMOVE", "q", "q2", "LEFT", "RIGHT", "0");
                    Check.Equal(3, (await f.VersionsAsync("q", ct)).Count, "RPUSH, BLPOP, and BLMOVE each made a version");
                    Check.Equal("a,b,c", await f.DescribeAsync((await f.NoncurrentAsync("q", ct))[1], ct), "the list before BLPOP");
                    await f.CheckCountersAsync(-1, ct);
                }
                finally
                {
                    f.Dispose();
                }
            }));

            cases.Add(DbTest.StackCase(_Suite, "StructuredSearch", "Structured values: search indexes only the current version", async (stack, ct) =>
            {
                Fixture f = await Fixture.CreateAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                try
                {
                    await f.Expect("+OK\r\n", ct, "FT.CREATE", "ix", "PREFIX", "1", "doc:", "SCHEMA", "t", "TEXT");
                    await f.Expect(":1\r\n", ct, "HSET", "doc:1", "t", "hello");
                    await f.Expect(":0\r\n", ct, "HSET", "doc:1", "t", "world");
                    Check.Equal(2, (await f.VersionsAsync("doc:1", ct)).Count, "two versions");
                    Check.True((await f.Run(ct, "FT.SEARCH", "ix", "hello")).Contains("+total_results\r\n:0\r\n", StringComparison.Ordinal), "the noncurrent version is not indexed");
                    Check.True((await f.Run(ct, "FT.SEARCH", "ix", "world")).Contains("+total_results\r\n:1\r\n", StringComparison.Ordinal), "the current version is indexed");
                    await f.Expect(":1\r\n", ct, "DEL", "doc:1");
                    Check.True((await f.Run(ct, "FT.SEARCH", "ix", "world")).Contains("+total_results\r\n:0\r\n", StringComparison.Ordinal), "a deleted value leaves the index");
                    Check.Equal(2, (await f.NoncurrentAsync("doc:1", ct)).Count, "both versions are kept");
                }
                finally
                {
                    f.Dispose();
                }
            }));

            cases.Add(DbTest.StackCase(_Suite, "StructuredRetention", "Structured values: retention removes old structured versions with their members", async (stack, ct) =>
            {
                Fixture f = await Fixture.CreateAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                try
                {
                    for (int i = 0; i < 5; i++) await f.Expect(i == 0 ? ":1\r\n" : ":0\r\n", ct, "HSET", "h", "f", "v" + i.ToString(CultureInfo.InvariantCulture));
                    List<Extent> before = await f.NoncurrentAsync("h", ct);
                    Check.Equal(4, before.Count, "four noncurrent versions");
                    await stack.Containers.SetRetentionAsync(f.Name, new ContainerRetentionSettings { NewerNoncurrentVersions = 2 }, ct);
                    VersionRetentionService retention = new VersionRetentionService(stack.Db, stack.Deletes, stack.Settings);
                    Check.Equal(2L, await retention.RunContainerAsync(f.Row.Id, ct), "two versions removed");
                    List<Extent> after = await f.NoncurrentAsync("h", ct);
                    Check.Equal(2, after.Count, "two kept");
                    Check.Equal("f=v3", await f.DescribeAsync(after[0], ct), "the newest noncurrent version");
                    Check.Equal("f=v2", await f.DescribeAsync(after[1], ct), "the next");
                    Check.Equal(3, (await f.VersionsAsync("h", ct)).Count, "current plus two");
                    await f.CheckCountersAsync(2, ct);
                }
                finally
                {
                    f.Dispose();
                }
            }));

            cases.Add(DbTest.StackCase(_Suite, "StructuredAtomic", "Structured values: a failed command keeps no version and leaves the value as it was", async (stack, ct) =>
            {
                Fixture f = await Fixture.CreateAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                try
                {
                    await f.Expect(":2\r\n", ct, "RPUSH", "l", "a", "b");
                    PostgresqlDataTypeEngine engine = (PostgresqlDataTypeEngine)f.Engine;
                    engine.BeforeCommitHook = (conn, token) => throw new InvalidOperationException("injected");
                    try
                    {
                        string reply = await f.Run(ct, "RPUSH", "l", "c");
                        Check.True(reply.StartsWith("-", StringComparison.Ordinal), "the command failed");
                    }
                    catch (InvalidOperationException)
                    {
                    }
                    finally
                    {
                        engine.BeforeCommitHook = null;
                    }
                    Check.Equal(1, (await f.VersionsAsync("l", ct)).Count, "no version kept");
                    Check.Equal(0, (await f.NoncurrentAsync("l", ct)).Count, "no noncurrent row");
                    await f.Expect("*2\r\n$1\r\na\r\n$1\r\nb\r\n", ct, "LRANGE", "l", "0", "-1");
                    await f.CheckCountersAsync(0, ct);
                }
                finally
                {
                    f.Dispose();
                }
            }));
        }

        #endregion

        #region Private-Classes

        /// <summary>
        /// A case's container, engine (with strict version checks), and readers of its versions.
        /// </summary>
        private sealed class Fixture : IDisposable
        {
            internal ServiceStack Stack { get; }

            internal string Name { get; }

            internal Container Row { get; }

            internal IDataTypeEngine Engine { get; }

            internal DataTypeContext Context { get; }

            private Fixture(ServiceStack stack, string name, Container row, IDataTypeEngine engine, DataTypeContext context)
            {
                Stack = stack;
                Name = name;
                Row = row;
                Engine = engine;
                Context = context;
            }

            internal static async Task<Fixture> CreateAsync(ServiceStack stack, ContainerVersioningStateEnum state, CancellationToken ct)
            {
                string name = DbTest.NewContainerName();
                await stack.Containers.CreateAsync(new ContainerCreateRequest { Name = name }, ct).ConfigureAwait(false);
                await stack.Containers.SetVersioningAsync(name, state, ct).ConfigureAwait(false);
                Container row = await ReadRowAsync(stack, name, ct).ConfigureAwait(false);
                List<DataTypeContainer> dbs = new List<DataTypeContainer> { new DataTypeContainer(row.Id, row.Name, 0) };
                DataTypeContext context = new DataTypeContext(dbs[0]);
                context.ReplyProtocol = ReplyProtocolEnum.Resp3;
                context.ContainerResolver = new ListedContainerResolver(dbs, true);
                IDataTypeEngine engine = stack.CreateEngine();
                PostgresqlDataTypeEngine? durable = engine as PostgresqlDataTypeEngine;
                if (durable != null) durable.StrictVersionChecks = true;
                return new Fixture(stack, name, row, engine, context);
            }

            internal Task Expect(string expected, CancellationToken ct, params string[] args)
            {
                return EngineScript.ExpectAsync(Engine, Context, expected, ct, args);
            }

            internal Task<string> Run(CancellationToken ct, params string[] args)
            {
                return EngineScript.ExecuteAsync(Engine, Context, args, ct);
            }

            internal Task<Container> RowAsync(CancellationToken ct)
            {
                return ReadRowAsync(Stack, Name, ct);
            }

            /// <summary>
            /// Every version of exactly this key, newest first.
            /// </summary>
            internal async Task<List<ObjectVersion>> VersionsAsync(string key, CancellationToken ct)
            {
                ObjectVersionEnumerationResult list = await Stack.Db.Extents.EnumerateVersionsAsync(Row.Id, new ObjectVersionEnumerationQuery { Prefix = key }, ct).ConfigureAwait(false);
                List<ObjectVersion> mine = new List<ObjectVersion>();
                foreach (ObjectVersion v in list.Versions) if (v.Key == key) mine.Add(v);
                return mine;
            }

            /// <summary>
            /// The key's noncurrent value rows (not markers), newest first.
            /// </summary>
            internal async Task<List<Extent>> NoncurrentAsync(string key, CancellationToken ct)
            {
                PostgresqlMetadataDatabaseDriver pg = DurableTestHelper.Pg(Stack.Db);
                List<Extent> rows = new List<Extent>();
                await using (NpgsqlCommand cmd = pg.DataSource.CreateCommand(
                    "SELECT " + PostgresqlExtentMethods.Columns + " FROM extents WHERE container_id = @cid AND object_key = @key " +
                    "AND state = 'Noncurrent' AND NOT is_delete_marker ORDER BY version_seq DESC;"))
                {
                    cmd.Parameters.AddWithValue("cid", Row.Id);
                    cmd.Parameters.Add(PostgresqlKeys.Param("key", key));
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(ct).ConfigureAwait(false)) rows.Add(Converters.ReadExtent(reader));
                    }
                }
                return rows;
            }

            /// <summary>
            /// Create a hash at the key (<c>f=1</c>) whose current row has a metadata object and a written snapshot, so
            /// a copy taken next shares that snapshot's file (M7). Nothing in the engine sets the metadata object of a
            /// structured value (restore and rehydrate do), so the flag is set on the row directly. Returns the
            /// snapshot row.
            /// </summary>
            internal async Task<Extent> SharedSnapshotAsync(string key, CancellationToken ct)
            {
                await Expect(":1\r\n", ct, "HSET", key, "f", "1").ConfigureAwait(false);
                Extent? live = await Stack.Db.Extents.ReadActiveAsync(Row.Id, key, ct).ConfigureAwait(false);
                if (live == null) throw new InvalidOperationException("key " + key + " missing");
                await DurableTestHelper.ScalarAsync(Stack.Db, "UPDATE extents SET has_metadata_object = true WHERE id = @p0 RETURNING 1;", ct, live.Id).ConfigureAwait(false);
                using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(Stack, 0))
                {
                    Check.True(await writer.WriteSnapshotAsync(live.Id, ct).ConfigureAwait(false), key + ": snapshot written");
                }
                Extent? snapshot = await Stack.Db.Backups!.ReadCurrentSnapshotAsync(live.Id, ct).ConfigureAwait(false);
                if (snapshot == null) throw new InvalidOperationException("key " + key + " has no snapshot");
                return snapshot;
            }

            /// <summary>
            /// An extent row's state, or <c>(none)</c> when the row is gone.
            /// </summary>
            internal async Task<string> StateAsync(string extentId, CancellationToken ct)
            {
                object? state = await DurableTestHelper.ScalarAsync(Stack.Db, "SELECT state FROM extents WHERE id = @p0;", ct, extentId).ConfigureAwait(false);
                return state == null || state == DBNull.Value ? "(none)" : Convert.ToString(state, CultureInfo.InvariantCulture) ?? "(none)";
            }

            /// <summary>
            /// A noncurrent version's members, read by its row (the V25 read path), as text.
            /// </summary>
            internal async Task<string> DescribeAsync(Extent extent, CancellationToken ct)
            {
                PostgresqlMetadataDatabaseDriver pg = DurableTestHelper.Pg(Stack.Db);
                ValueEnvelope? value;
                await using (NpgsqlConnection connection = await pg.DataSource.OpenConnectionAsync(ct).ConfigureAwait(false))
                await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false))
                {
                    value = await pg.Structured.ReadValueAsync(connection, tx, extent, ct).ConfigureAwait(false);
                    await tx.RollbackAsync(ct).ConfigureAwait(false);
                }
                if (value == null) return "(none)";
                List<string> parts = new List<string>();
                bool sort = true;
                switch (value)
                {
                    case HashEnvelope h:
                        foreach (HashFieldEntry e in h.Fields) parts.Add(Text(e.Field) + "=" + Text(e.Value));
                        break;
                    case ListEnvelope l:
                        foreach (byte[] e in l.Elements) parts.Add(Text(e));
                        sort = false;
                        break;
                    case SetEnvelope s:
                        foreach (byte[] m in s.Members) parts.Add(Text(m));
                        break;
                    case SortedSetEnvelope z:
                        foreach (SortedSetEntry e in z.Entries) parts.Add(Text(e.Member) + ":" + e.Score.ToString(CultureInfo.InvariantCulture));
                        sort = false;
                        break;
                    case StreamEnvelope x:
                        parts.Add("entries=" + x.Entries.Count.ToString(CultureInfo.InvariantCulture));
                        break;
                    default:
                        parts.Add("count=" + value.PresentCount().ToString(CultureInfo.InvariantCulture));
                        break;
                }
                if (sort) parts.Sort(StringComparer.Ordinal);
                return String.Join(",", parts);
            }

            /// <summary>
            /// The container's noncurrent counters agree with its rows (and, when given, the count is as expected).
            /// </summary>
            internal async Task CheckCountersAsync(long expectedNoncurrent, CancellationToken ct)
            {
                Container row = await RowAsync(ct).ConfigureAwait(false);
                object? count = await DurableTestHelper.ScalarAsync(Stack.Db, "SELECT count(*) FROM extents WHERE container_id = @p0 AND state = 'Noncurrent' AND NOT is_delete_marker;", ct, Row.Id).ConfigureAwait(false);
                object? bytes = await DurableTestHelper.ScalarAsync(Stack.Db, "SELECT COALESCE(sum(size_bytes), 0)::bigint FROM extents WHERE container_id = @p0 AND state = 'Noncurrent' AND NOT is_delete_marker;", ct, Row.Id).ConfigureAwait(false);
                object? markers = await DurableTestHelper.ScalarAsync(Stack.Db, "SELECT count(*) FROM extents WHERE container_id = @p0 AND state = 'DeleteMarker';", ct, Row.Id).ConfigureAwait(false);
                Check.Equal(Convert.ToInt64(count, CultureInfo.InvariantCulture), row.NoncurrentVersionCount, "noncurrent count matches the rows");
                Check.Equal(Convert.ToInt64(bytes, CultureInfo.InvariantCulture), row.NoncurrentBytes, "noncurrent bytes match the rows");
                Check.Equal(Convert.ToInt64(markers, CultureInfo.InvariantCulture), row.DeleteMarkerCount, "marker count matches the rows");
                if (expectedNoncurrent >= 0) Check.Equal(expectedNoncurrent, row.NoncurrentVersionCount, "noncurrent versions");
            }

            /// <inheritdoc />
            public void Dispose()
            {
                IDisposable? disposable = Engine as IDisposable;
                disposable?.Dispose();
            }

            private static async Task<Container> ReadRowAsync(ServiceStack stack, string name, CancellationToken ct)
            {
                Container? row = await stack.Db.Containers.ReadByNameAsync(name, ct).ConfigureAwait(false);
                if (row == null) throw new InvalidOperationException("container " + name + " missing");
                return row;
            }

            private static string Text(byte[] bytes)
            {
                return Encoding.UTF8.GetString(bytes);
            }
        }

        #endregion
    }
}
