namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.DataTypes.TimeSeries;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;
    using PepperX.Core.Memory;
    using PepperX.Core.Memory.Engine;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using Test.Shared.Suites.EngineContract;
    using Touchstone.Core;

    /// <summary>
    /// Structured value history in Memory mode (S3_VERSIONING_PLAN.md D10, V24): one noncurrent version per command that
    /// changes a structured value in a versioned container, held as a clone on a <see cref="MemoryVersion"/>; no version
    /// for no-op commands and bookkeeping (field and member TTL, key TTL, consumer groups); one version per command
    /// inside <c>MULTI</c>; replace and delete paths keep the value; promotion makes a version live and mutable again;
    /// suspended containers; emptied values; eviction of noncurrent versions first; OOM under <c>noeviction</c>;
    /// retention; and exact accounting. Values are checked through the version's clone directly.
    /// </summary>
    public static class VersioningStructuredMemorySuite
    {
        #region Private-Members

        private const string _Suite = "VersioningStructuredMemory";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _Suite,
                displayName: "Memory: structured value versions (V24)",
                cases: new List<TestCaseDescriptor>
                {
                    Case("PerCommandCollections", "Hashes, lists, sets, sorted sets, and geo: one version per changing command, holding the value before it", async (stack, row, ctx, ct) =>
                    {
                        await RunAsync(stack, ctx, ct, "HSET", "h", "f", "1");
                        await ChangeAsync(stack, row, ctx, "h", ct, "HSET", "h", "g", "2");
                        await ChangeAsync(stack, row, ctx, "h", ct, "HSET", "h", "f", "1");
                        await ChangeAsync(stack, row, ctx, "h", ct, "HINCRBY", "h", "n", "5");
                        await ChangeAsync(stack, row, ctx, "h", ct, "HDEL", "h", "g");
                        await ChangeAsync(stack, row, ctx, "h", ct, "HSETNX", "h", "z", "1");

                        await RunAsync(stack, ctx, ct, "RPUSH", "l", "a", "b", "c");
                        await ChangeAsync(stack, row, ctx, "l", ct, "LPUSH", "l", "z");
                        await ChangeAsync(stack, row, ctx, "l", ct, "LSET", "l", "0", "y");
                        await ChangeAsync(stack, row, ctx, "l", ct, "LINSERT", "l", "BEFORE", "a", "q");
                        await ChangeAsync(stack, row, ctx, "l", ct, "LREM", "l", "1", "q");
                        await ChangeAsync(stack, row, ctx, "l", ct, "LTRIM", "l", "0", "2");
                        await ChangeAsync(stack, row, ctx, "l", ct, "LPOP", "l");
                        await ChangeAsync(stack, row, ctx, "l", ct, "RPOP", "l");

                        await RunAsync(stack, ctx, ct, "SADD", "s", "a", "b");
                        await ChangeAsync(stack, row, ctx, "s", ct, "SADD", "s", "c");
                        await ChangeAsync(stack, row, ctx, "s", ct, "SREM", "s", "a");
                        await ChangeAsync(stack, row, ctx, "s", ct, "SPOP", "s");

                        await RunAsync(stack, ctx, ct, "ZADD", "z", "1", "a", "2", "b");
                        await ChangeAsync(stack, row, ctx, "z", ct, "ZADD", "z", "3", "c");
                        await ChangeAsync(stack, row, ctx, "z", ct, "ZINCRBY", "z", "1", "a");
                        await ChangeAsync(stack, row, ctx, "z", ct, "ZREM", "z", "b");
                        await ChangeAsync(stack, row, ctx, "z", ct, "ZPOPMIN", "z");

                        await RunAsync(stack, ctx, ct, "GEOADD", "g", "13.361389", "38.115556", "p");
                        await ChangeAsync(stack, row, ctx, "g", ct, "GEOADD", "g", "15.087269", "37.502669", "q");

                        // Two keys in one command: each changed key gets its own version.
                        await RunAsync(stack, ctx, ct, "RPUSH", "dst", "x");
                        int src = NoncurrentCount(stack, row, "l");
                        int dst = NoncurrentCount(stack, row, "dst");
                        await RunAsync(stack, ctx, ct, "LMOVE", "l", "dst", "LEFT", "RIGHT");
                        Check.Equal(src + 1, NoncurrentCount(stack, row, "l"), "LMOVE: one version of the source");
                        Check.Equal(dst + 1, NoncurrentCount(stack, row, "dst"), "LMOVE: one version of the destination");
                        CheckAccounting(stack);
                    }),

                    Case("PerCommandOther", "Streams, JSON, sketches, time series, and vector sets: one version per changing command", async (stack, row, ctx, ct) =>
                    {
                        await RunAsync(stack, ctx, ct, "XADD", "x", "1-1", "f", "v");
                        await ChangeAsync(stack, row, ctx, "x", ct, "XADD", "x", "2-1", "f", "v");
                        await ChangeAsync(stack, row, ctx, "x", ct, "XDEL", "x", "1-1");
                        await ChangeAsync(stack, row, ctx, "x", ct, "XSETID", "x", "5-0");
                        await ChangeAsync(stack, row, ctx, "x", ct, "XTRIM", "x", "MAXLEN", "0");

                        await RunAsync(stack, ctx, ct, "JSON.SET", "j", "$", "{\"a\":1}");
                        await ChangeAsync(stack, row, ctx, "j", ct, "JSON.SET", "j", "$.b", "2");
                        await ChangeAsync(stack, row, ctx, "j", ct, "JSON.NUMINCRBY", "j", "$.a", "1");
                        await ChangeAsync(stack, row, ctx, "j", ct, "JSON.DEL", "j", "$.b");
                        await ChangeAsync(stack, row, ctx, "j", ct, "JSON.MERGE", "j", "$", "{\"c\":3}");

                        await RunAsync(stack, ctx, ct, "BF.ADD", "bf", "a");
                        await ChangeAsync(stack, row, ctx, "bf", ct, "BF.ADD", "bf", "b");
                        await RunAsync(stack, ctx, ct, "CF.ADD", "cf", "a");
                        await ChangeAsync(stack, row, ctx, "cf", ct, "CF.ADD", "cf", "b");
                        await RunAsync(stack, ctx, ct, "CMS.INITBYDIM", "cms", "10", "5");
                        await ChangeAsync(stack, row, ctx, "cms", ct, "CMS.INCRBY", "cms", "a", "1");
                        await RunAsync(stack, ctx, ct, "TOPK.RESERVE", "tk", "3");
                        await ChangeAsync(stack, row, ctx, "tk", ct, "TOPK.ADD", "tk", "a");
                        await RunAsync(stack, ctx, ct, "TDIGEST.CREATE", "td");
                        await ChangeAsync(stack, row, ctx, "td", ct, "TDIGEST.ADD", "td", "1");

                        await RunAsync(stack, ctx, ct, "TS.CREATE", "ts");
                        await ChangeAsync(stack, row, ctx, "ts", ct, "TS.ADD", "ts", "1", "1");
                        await ChangeAsync(stack, row, ctx, "ts", ct, "TS.ADD", "ts", "2", "2");
                        await ChangeAsync(stack, row, ctx, "ts", ct, "TS.ALTER", "ts", "LABELS", "a", "b");
                        await ChangeAsync(stack, row, ctx, "ts", ct, "TS.DEL", "ts", "1", "1");

                        await RunAsync(stack, ctx, ct, "VADD", "v", "VALUES", "2", "1", "0", "a");
                        await ChangeAsync(stack, row, ctx, "v", ct, "VADD", "v", "VALUES", "2", "0", "1", "b");
                        await ChangeAsync(stack, row, ctx, "v", ct, "VSETATTR", "v", "a", "{\"x\":1}");
                        await ChangeAsync(stack, row, ctx, "v", ct, "VREM", "v", "b");
                        CheckAccounting(stack);
                    }),

                    Case("TimeSeriesRules", "A time series version keeps its compaction rules; a compaction destination gets its own versions", async (stack, row, ctx, ct) =>
                    {
                        await RunAsync(stack, ctx, ct, "TS.CREATE", "src");
                        await RunAsync(stack, ctx, ct, "TS.CREATE", "dst");
                        await RunAsync(stack, ctx, ct, "TS.CREATERULE", "src", "dst", "AGGREGATION", "avg", "10");
                        await ChangeAsync(stack, row, ctx, "src", ct, "TS.ADD", "src", "1", "1");
                        MemoryVersion newest = NewestNoncurrent(stack, row, "src");
                        MemoryTimeSeriesValue? series = newest.Entry!.Value as MemoryTimeSeriesValue;
                        Check.True(series != null && series.Meta != null && series.Meta.Rules.Count == 1, "the version keeps the rule");
                        int before = NoncurrentCount(stack, row, "dst");
                        await RunAsync(stack, ctx, ct, "TS.ADD", "src", "25", "2");
                        Check.True(NoncurrentCount(stack, row, "dst") > before, "the compaction write versions the destination");
                        CheckAccounting(stack);
                    }),

                    Case("NoOp", "No version when nothing changes; no pre-image is left behind", async (stack, row, ctx, ct) =>
                    {
                        await RunAsync(stack, ctx, ct, "HSET", "h", "f", "1");
                        await RunAsync(stack, ctx, ct, "SADD", "s", "a");
                        await RunAsync(stack, ctx, ct, "ZADD", "z", "1", "a");
                        await RunAsync(stack, ctx, ct, "RPUSH", "l", "a");
                        await RunAsync(stack, ctx, ct, "XADD", "x", "1-1", "f", "v");
                        await RunAsync(stack, ctx, ct, "TS.CREATE", "ts");
                        await RunAsync(stack, ctx, ct, "VADD", "v", "VALUES", "2", "1", "0", "a");
                        await RunAsync(stack, ctx, ct, "JSON.SET", "j", "$", "{\"a\":1}");
                        long used = stack.MemoryStore!.Accountant.UsedBytes;

                        await NoChangeAsync(stack, row, ctx, "s", ct, "SADD", "s", "a");
                        await NoChangeAsync(stack, row, ctx, "s", ct, "SREM", "s", "missing");
                        await NoChangeAsync(stack, row, ctx, "h", ct, "HDEL", "h", "missing");
                        await NoChangeAsync(stack, row, ctx, "z", ct, "ZADD", "z", "1", "a");
                        await NoChangeAsync(stack, row, ctx, "z", ct, "ZREM", "z", "missing");
                        await NoChangeAsync(stack, row, ctx, "z", ct, "ZADD", "z", "XX", "5", "missing");
                        await NoChangeAsync(stack, row, ctx, "l", ct, "LREM", "l", "0", "missing");
                        await NoChangeAsync(stack, row, ctx, "l", ct, "LINSERT", "l", "BEFORE", "missing", "x");
                        await NoChangeAsync(stack, row, ctx, "x", ct, "XDEL", "x", "9-9");
                        await NoChangeAsync(stack, row, ctx, "x", ct, "XTRIM", "x", "MAXLEN", "10");
                        await NoChangeAsync(stack, row, ctx, "ts", ct, "TS.GET", "ts");
                        await NoChangeAsync(stack, row, ctx, "v", ct, "VREM", "v", "missing");
                        await NoChangeAsync(stack, row, ctx, "j", ct, "JSON.DEL", "j", "$.missing");
                        await NoChangeAsync(stack, row, ctx, "h", ct, "HGETALL", "h");
                        Check.Equal(used, stack.MemoryStore!.Accountant.UsedBytes, "no bytes held by no-op commands");
                        CheckAccounting(stack);
                    }),

                    Case("Bookkeeping", "Field and member TTL, key TTL, and consumer groups change the current version in place", async (stack, row, ctx, ct) =>
                    {
                        await RunAsync(stack, ctx, ct, "HSET", "h", "f", "1", "g", "2");
                        await NoChangeAsync(stack, row, ctx, "h", ct, "HEXPIRE", "h", "100", "FIELDS", "1", "f");
                        await NoChangeAsync(stack, row, ctx, "h", ct, "HPERSIST", "h", "FIELDS", "1", "f");
                        await NoChangeAsync(stack, row, ctx, "h", ct, "EXPIRE", "h", "100");
                        await NoChangeAsync(stack, row, ctx, "h", ct, "PERSIST", "h");

                        await RunAsync(stack, ctx, ct, "XADD", "x", "1-1", "f", "v");
                        await NoChangeAsync(stack, row, ctx, "x", ct, "XGROUP", "CREATE", "x", "grp", "0");
                        await NoChangeAsync(stack, row, ctx, "x", ct, "XREADGROUP", "GROUP", "grp", "c1", "STREAMS", "x", ">");
                        await NoChangeAsync(stack, row, ctx, "x", ct, "XACK", "x", "grp", "1-1");
                        await NoChangeAsync(stack, row, ctx, "x", ct, "XGROUP", "CREATECONSUMER", "x", "grp", "c2");
                        await NoChangeAsync(stack, row, ctx, "x", ct, "XGROUP", "DESTROY", "x", "grp");

                        // A version holds the whole value: the consumer group made before a content change is in it.
                        await RunAsync(stack, ctx, ct, "XGROUP", "CREATE", "x", "g2", "0");
                        await ChangeAsync(stack, row, ctx, "x", ct, "XADD", "x", "2-1", "f", "v");
                        MemoryStreamValue? kept = NewestNoncurrent(stack, row, "x").Entry!.Value as MemoryStreamValue;
                        Check.True(kept != null && kept.Groups.Count == 1, "the version keeps the consumer group");
                        CheckAccounting(stack);
                    }),

                    Case("Multi", "MULTI/EXEC: one version per command; a failed command and a WATCH abort make none", async (stack, row, ctx, ct) =>
                    {
                        IDataTypeEngine engine = stack.DataTypes!;
                        IDataTypeTransactionEngine tx = (IDataTypeTransactionEngine)engine;
                        await RunAsync(stack, ctx, ct, "HSET", "h", "a", "1");
                        DataTypeTransactionRequest request = new DataTypeTransactionRequest();
                        request.Entries.Add(new DataTypeTransactionEntry(ctx, DataTypeCommandParser.Parse("HSET", "h", "b", "2")));
                        request.Entries.Add(new DataTypeTransactionEntry(ctx, DataTypeCommandParser.Parse("LPUSH", "h", "x")));
                        request.Entries.Add(new DataTypeTransactionEntry(ctx, DataTypeCommandParser.Parse("HSET", "h", "c", "3")));
                        request.Entries.Add(new DataTypeTransactionEntry(ctx, DataTypeCommandParser.Parse("SADD", "s", "m")));
                        DataTypeTransactionResult result = await tx.TransactionExecuteAsync(ctx, request, ct);
                        Check.True(result.Executed, "executed");
                        List<MemoryVersion> chain = Noncurrent(stack, row, "h");
                        Check.Equal(2, chain.Count, "two changing commands on h: two versions (the WRONGTYPE command makes none)");
                        Check.Equal("{a=1}", HashText(chain[0].Entry!.Value), "the value before the first HSET");
                        Check.Equal("{a=1,b=2}", HashText(chain[1].Entry!.Value), "the value before the second HSET");
                        Check.Equal(0, NoncurrentCount(stack, row, "s"), "a key created in EXEC has no version");

                        KeyVersionResult stale = await engine.ValueVersionAsync(ctx, new KeyRequest { Key = "h" }, ct);
                        await RunAsync(stack, ctx, ct, "HSET", "h", "d", "4");
                        int count = NoncurrentCount(stack, row, "h");
                        DataTypeTransactionRequest watched = new DataTypeTransactionRequest();
                        watched.Watches.Add(new DataTypeWatch(ctx.Container, "h", stale));
                        watched.Entries.Add(new DataTypeTransactionEntry(ctx, DataTypeCommandParser.Parse("HSET", "h", "e", "5")));
                        DataTypeTransactionResult aborted = await tx.TransactionExecuteAsync(ctx, watched, ct);
                        Check.False(aborted.Executed, "WATCH aborts");
                        Check.Equal(count, NoncurrentCount(stack, row, "h"), "an aborted EXEC makes no version");
                        CheckAccounting(stack);
                    }),

                    Case("ReplaceDelete", "DEL, overwrite by another type, COPY REPLACE, RENAME, MOVE, FLUSHDB, and expiry keep the value", async (stack, row, ctx, ct) =>
                    {
                        Container second = await NewContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                        DataTypeContext both = Context(new List<DataTypeContainer> { new DataTypeContainer(row.Id, row.Name, 0), new DataTypeContainer(second.Id, second.Name, 1) }, 0);

                        await RunAsync(stack, both, ct, "HSET", "d", "f", "1");
                        await RunAsync(stack, both, ct, "DEL", "d");
                        CheckDeleted(stack, row, "d", "{f=1}");

                        await RunAsync(stack, both, ct, "SADD", "o", "m");
                        await RunAsync(stack, both, ct, "SET", "o", "text");
                        MemoryVersion overwritten = NewestNoncurrent(stack, row, "o");
                        Check.Equal(ValueTypeEnum.Set, overwritten.Entry!.ValueType, "the set overwritten by a string is kept");

                        await RunAsync(stack, both, ct, "HSET", "cp", "a", "1");
                        await RunAsync(stack, both, ct, "HSET", "cpsrc", "b", "2");
                        await RunAsync(stack, both, ct, "COPY", "cpsrc", "cp", "REPLACE");
                        Check.Equal("{a=1}", HashText(NewestNoncurrent(stack, row, "cp").Entry!.Value), "COPY REPLACE keeps the replaced hash");

                        await RunAsync(stack, both, ct, "BF.ADD", "rn", "a");
                        await RunAsync(stack, both, ct, "RENAME", "rn", "rn2");
                        Check.Equal(ValueTypeEnum.BloomFilter, NewestNoncurrent(stack, row, "rn").Entry!.ValueType, "RENAME keeps the source value (a sketch)");
                        Check.True(LatestIsMarker(stack, row, "rn"), "RENAME leaves a marker on the source");
                        string exists = await RunAsync(stack, both, ct, "BF.EXISTS", "rn2", "a");
                        Check.True(exists == ":1\r\n" || exists == "#t\r\n", "the destination has the value: " + exists);

                        await RunAsync(stack, both, ct, "VADD", "mv", "VALUES", "2", "1", "0", "a");
                        await RunAsync(stack, both, ct, "MOVE", "mv", "1");
                        Check.Equal(ValueTypeEnum.VectorSet, NewestNoncurrent(stack, row, "mv").Entry!.ValueType, "MOVE keeps the source value (a vector set)");
                        Check.True(LatestIsMarker(stack, row, "mv"), "MOVE leaves a marker on the source");

                        await RunAsync(stack, both, ct, "ZADD", "ex", "1", "a");
                        await RunAsync(stack, both, ct, "PEXPIRE", "ex", "50");
                        await Task.Delay(120, ct);
                        Check.Equal(":0\r\n", await RunAsync(stack, both, ct, "EXISTS", "ex"), "expired");
                        Check.Equal(ValueTypeEnum.SortedSet, NewestNoncurrent(stack, row, "ex").Entry!.ValueType, "expiry keeps the value");
                        Check.True(LatestIsMarker(stack, row, "ex"), "expiry leaves a marker");

                        DataTypeContext secondCtx = Context(new List<DataTypeContainer> { new DataTypeContainer(second.Id, second.Name, 0) }, 0);
                        await RunAsync(stack, secondCtx, ct, "RPUSH", "fl", "a", "b");
                        await RunAsync(stack, secondCtx, ct, "FLUSHDB");
                        CheckDeletedList(stack, second, "fl");
                        CheckAccounting(stack);
                    }),

                    Case("Emptied", "A command that empties a collection keeps the value before it and adds a marker", async (stack, row, ctx, ct) =>
                    {
                        await RunAsync(stack, ctx, ct, "RPUSH", "e", "a");
                        await RunAsync(stack, ctx, ct, "LPOP", "e");
                        Check.Equal(":0\r\n", await RunAsync(stack, ctx, ct, "EXISTS", "e"), "gone");
                        List<MemoryVersion> chain = stack.MemoryStore!.GetContainer(row.Id)!.SnapshotVersions("e");
                        Check.Equal(2, chain.Count, "the list before LPOP and a marker");
                        Check.True(!chain[0].IsDeleteMarker && chain[0].Entry!.Value.MemberCount == 1, "the version holds [a]");
                        Check.True(chain[1].IsDeleteMarker, "the marker is newest");

                        await RunAsync(stack, ctx, ct, "HSET", "h", "f", "1");
                        await RunAsync(stack, ctx, ct, "HDEL", "h", "f");
                        CheckDeleted(stack, row, "h", "{f=1}");
                        CheckAccounting(stack);
                    }),

                    Case("Promotion", "Deleting the current version promotes the previous one, live and mutable with its field expiries", async (stack, row, ctx, ct) =>
                    {
                        await RunAsync(stack, ctx, ct, "HSET", "h", "a", "1");
                        await RunAsync(stack, ctx, ct, "HPEXPIRE", "h", "200", "FIELDS", "1", "a");
                        await RunAsync(stack, ctx, ct, "HSET", "h", "b", "2");
                        string current = Live(stack, row, "h")!.Metadata.VersionId;
                        string previous = NewestNoncurrent(stack, row, "h").Metadata.VersionId;
                        ObjectDeleteResult deleted = await stack.Deletes.DeleteVersionAsync(row.Name, "h", current, ct);
                        Check.Equal(previous, deleted.PromotedVersionId, "the previous version is promoted");
                        MemoryEntry? promoted = Live(stack, row, "h");
                        Check.True(promoted != null && promoted.Metadata.VersionId == previous, "promoted is live");
                        Check.Equal("{a=1}", HashText(promoted!.Value), "promoted value");
                        Check.Equal(0, NoncurrentCount(stack, row, "h"), "no noncurrent left");

                        await ChangeAsync(stack, row, ctx, "h", ct, "HSET", "h", "c", "3");
                        Check.Equal(":1\r\n", await RunAsync(stack, ctx, ct, "HEXISTS", "h", "c"), "mutable after promotion");
                        await Task.Delay(300, ct);
                        Check.Equal(":0\r\n", await RunAsync(stack, ctx, ct, "HEXISTS", "h", "a"), "the field expiry still applies");
                        CheckAccounting(stack);
                    }),

                    Case("Suspended", "Suspended: a real version is kept once, the null version changes in place", async (stack, row, ctx, ct) =>
                    {
                        await RunAsync(stack, ctx, ct, "HSET", "h", "a", "1");
                        string real = Live(stack, row, "h")!.Metadata.VersionId;
                        await stack.Containers.SetVersioningAsync(row.Name, ContainerVersioningStateEnum.Suspended, ct);
                        await RunAsync(stack, ctx, ct, "HSET", "h", "b", "2");
                        Check.Equal(1, NoncurrentCount(stack, row, "h"), "the real version is kept");
                        Check.Equal(real, NewestNoncurrent(stack, row, "h").Metadata.VersionId, "under its version ID");
                        Check.True(VersionIdGenerator.IsNullVersion(Live(stack, row, "h")!.Metadata.VersionId), "the current version is null");
                        await NoChangeAsync(stack, row, ctx, "h", ct, "HSET", "h", "c", "3");
                        await RunAsync(stack, ctx, ct, "DEL", "h");
                        List<MemoryVersion> chain = stack.MemoryStore!.GetContainer(row.Id)!.SnapshotVersions("h");
                        Check.Equal(2, chain.Count, "the real version and a null marker");
                        Check.True(chain[1].IsDeleteMarker && VersionIdGenerator.IsNullVersion(chain[1].Metadata.VersionId), "null marker replaces the null version");
                        CheckAccounting(stack);
                    }),

                    Case("Unversioned", "Unversioned containers keep no structured versions and hold no pre-image", async (stack, row, ctx, ct) =>
                    {
                        Container plain = await NewContainerAsync(stack, ContainerVersioningStateEnum.Unversioned, ct);
                        DataTypeContext plainCtx = Context(new List<DataTypeContainer> { new DataTypeContainer(plain.Id, plain.Name, 0) }, 0);
                        await RunAsync(stack, plainCtx, ct, "HSET", "h", "a", "1");
                        await RunAsync(stack, plainCtx, ct, "HSET", "h", "b", "2");
                        await RunAsync(stack, plainCtx, ct, "DEL", "h");
                        Check.Equal(0, stack.MemoryStore!.GetContainer(plain.Id)!.SnapshotVersions("h").Count, "no versions");
                        CheckAccounting(stack);
                    }),

                    Case("Eviction", "Eviction removes noncurrent clones oldest first, before current keys", async (stack, row, ctx, ct) =>
                    {
                        MemoryStore store = stack.MemoryStore!;
                        // Seven 4 MiB clones and two 4 MiB current keys; a limit 4.5 clones below usage (the limit is at least
                        // 16 MiB) evicts the five oldest clones and nothing current.
                        long four = 4L * 1024 * 1024;
                        string big = new string('x', (int)four);
                        await RunAsync(stack, ctx, ct, "HSET", "h", "big", big);
                        await RunAsync(stack, ctx, ct, "HSET", "other", "big", big);
                        List<string> ids = new List<string>();
                        for (int i = 0; i < 7; i++)
                        {
                            ids.Add(Live(stack, row, "h")!.Metadata.VersionId);
                            await RunAsync(stack, ctx, ct, "HSET", "h", "n", i.ToString());
                        }
                        Check.Equal(7, NoncurrentCount(stack, row, "h"), "seven clones");
                        long used = store.Accountant.UsedBytes;
                        try
                        {
                            store.ApplySettings(new MemoryStorageSettings { MaxMemoryBytes = used - (9 * four / 2), EvictionPolicy = "allkeys-lru" });
                            await store.Evictor.BackgroundTask.WaitAsync(TimeSpan.FromSeconds(30), ct);
                            store.Evictor.EvictToLimit();
                        }
                        finally
                        {
                            store.ApplySettings(new MemoryStorageSettings { MaxMemoryBytes = 512L * 1024 * 1024, EvictionPolicy = "noeviction" });
                        }

                        List<MemoryVersion> kept = Noncurrent(stack, row, "h");
                        Check.Equal(2, kept.Count, "the five oldest clones are evicted");
                        Check.Equal(ids[5], kept[0].Metadata.VersionId, "the newer clones are kept");
                        Check.Equal(ids[6], kept[1].Metadata.VersionId, "the newest clone is kept");
                        Check.True(Live(stack, row, "h") != null && Live(stack, row, "other") != null, "current keys untouched");
                        CheckAccounting(stack);
                    }),

                    Case("NoEvictionOom", "noeviction: a change whose clone does not fit is refused with OOM and changes nothing", async (stack, row, ctx, ct) =>
                    {
                        MemoryStore store = stack.MemoryStore!;
                        // Usage above the 16 MiB floor of the limit, then a limit just above usage: a 4 MiB clone cannot fit.
                        string big = new string('x', 4 * 1024 * 1024);
                        await RunAsync(stack, ctx, ct, "HSET", "h", "big", big);
                        await RunAsync(stack, ctx, ct, "HSET", "pad", "a", big, "b", big, "c", big);
                        string id = Live(stack, row, "h")!.Metadata.VersionId;
                        long used = store.Accountant.UsedBytes;
                        string reply;
                        try
                        {
                            store.ApplySettings(new MemoryStorageSettings { MaxMemoryBytes = used + 64 * 1024, EvictionPolicy = "noeviction" });
                            reply = await RunAsync(stack, ctx, ct, "HSET", "h", "small", "1");
                        }
                        finally
                        {
                            store.ApplySettings(new MemoryStorageSettings { MaxMemoryBytes = 512L * 1024 * 1024, EvictionPolicy = "noeviction" });
                        }

                        Check.True(reply.IndexOf("OOM", StringComparison.Ordinal) >= 0, "OOM: " + reply);
                        Check.Equal(0, NoncurrentCount(stack, row, "h"), "no version");
                        Check.Equal(id, Live(stack, row, "h")!.Metadata.VersionId, "the current version is unchanged");
                        Check.Equal(":0\r\n", await RunAsync(stack, ctx, ct, "HEXISTS", "h", "small"), "the value is unchanged");
                        Check.Equal(used, store.Accountant.UsedBytes, "nothing charged");
                        CheckAccounting(stack);
                    }),

                    Case("Retention", "Retention: NewerNoncurrentVersions removes older clones and releases their bytes", async (stack, row, ctx, ct) =>
                    {
                        MemoryStore store = stack.MemoryStore!;
                        await RunAsync(stack, ctx, ct, "HSET", "h", "a", "0");
                        for (int i = 1; i < 5; i++) await RunAsync(stack, ctx, ct, "HSET", "h", "a", i.ToString());
                        Check.Equal(4, NoncurrentCount(stack, row, "h"), "four versions");
                        string newest = NewestNoncurrent(stack, row, "h").Metadata.VersionId;
                        long used = store.Accountant.UsedBytes;
                        await stack.Containers.SetRetentionAsync(row.Name, new ContainerRetentionSettings { NewerNoncurrentVersions = 1 }, ct);
                        VersionRetentionService retention = new VersionRetentionService(stack.Db, stack.Deletes, stack.Settings);
                        Check.Equal(3L, await retention.RunContainerAsync(row.Id, ct), "three removed");
                        Check.Equal(1, NoncurrentCount(stack, row, "h"), "one kept");
                        Check.Equal(newest, NewestNoncurrent(stack, row, "h").Metadata.VersionId, "the newest is kept");
                        Check.True(store.Accountant.UsedBytes < used, "bytes released");
                        Check.Equal("{a=4}", HashText(Live(stack, row, "h")!.Value), "current untouched");
                        CheckAccounting(stack);
                    }),

                    Case("Accounting", "Clones count in used memory and the container counters; the listing shows them", async (stack, row, ctx, ct) =>
                    {
                        MemoryStore store = stack.MemoryStore!;
                        await RunAsync(stack, ctx, ct, "HSET", "h", "a", new string('y', 4096));
                        long before = store.Accountant.UsedBytes;
                        await RunAsync(stack, ctx, ct, "HSET", "h", "b", "1");
                        Check.True(store.Accountant.UsedBytes - before >= 4096, "the clone is charged");
                        Container counters = (await stack.Db.Containers.ReadByIdAsync(row.Id, ct))!;
                        Check.Equal(1L, counters.NoncurrentVersionCount, "one noncurrent version");
                        Check.True(counters.NoncurrentBytes >= 4096, "noncurrent bytes");
                        ObjectVersionEnumerationResult list = await stack.Db.Extents.EnumerateVersionsAsync(row.Id, new ObjectVersionEnumerationQuery { Prefix = "h" }, ct);
                        Check.Equal(2, list.Versions.Count, "current and one noncurrent");
                        Check.True(list.Versions[0].IsLatest && !list.Versions[1].IsLatest, "order");
                        Check.Equal(ValueTypeEnum.Hash, list.Versions[1].ValueType, "the noncurrent version is a hash");
                        CheckAccounting(stack);
                    })
                });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string caseId, string name, Func<ServiceStack, Container, DataTypeContext, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(_Suite, caseId, name, async ct =>
            {
                bool strict = MemoryStore.StrictVersionChecks;
                MemoryStore.StrictVersionChecks = true;
                try
                {
                    using (ServiceStack stack = await ServiceStack.CreateMemoryAsync(null, null, ct).ConfigureAwait(false))
                    {
                        Container row = await NewContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct).ConfigureAwait(false);
                        DataTypeContext ctx = Context(new List<DataTypeContainer> { new DataTypeContainer(row.Id, row.Name, 0) }, 0);
                        await body(stack, row, ctx, ct).ConfigureAwait(false);
                    }
                }
                finally
                {
                    MemoryStore.StrictVersionChecks = strict;
                }
            });
        }

        private static async Task<Container> NewContainerAsync(ServiceStack stack, ContainerVersioningStateEnum state, CancellationToken ct)
        {
            string name = DbTest.NewContainerName();
            await stack.Containers.CreateAsync(new ContainerCreateRequest { Name = name }, ct).ConfigureAwait(false);
            if (state != ContainerVersioningStateEnum.Unversioned) await stack.Containers.SetVersioningAsync(name, state, ct).ConfigureAwait(false);
            Container? row = await stack.Db.Containers.ReadByNameAsync(name, ct).ConfigureAwait(false);
            if (row == null) throw new InvalidOperationException("container " + name + " missing");
            return row;
        }

        private static DataTypeContext Context(List<DataTypeContainer> dbs, int index)
        {
            DataTypeContext context = new DataTypeContext(dbs[index]);
            context.ReplyProtocol = ReplyProtocolEnum.Resp3;
            context.ContainerResolver = new ListedContainerResolver(dbs, true);
            return context;
        }

        private static async Task<string> RunAsync(ServiceStack stack, DataTypeContext ctx, CancellationToken ct, params string[] args)
        {
            try
            {
                return await EngineScript.ExecuteAsync(stack.DataTypes!, ctx, args, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (!(e is OperationCanceledException))
            {
                return "-EXCEPTION " + e.GetType().Name + ": " + e.Message + "\r\n";
            }
        }

        private static MemoryEntry? Live(ServiceStack stack, Container row, string key)
        {
            MemoryContainer? container = stack.MemoryStore!.GetContainer(row.Id);
            MemoryEntry entry;
            if (container == null || !container.TryGetEntry(key, out entry) || entry.Removed) return null;
            return entry;
        }

        private static List<MemoryVersion> Noncurrent(ServiceStack stack, Container row, string key)
        {
            List<MemoryVersion> result = new List<MemoryVersion>();
            foreach (MemoryVersion version in stack.MemoryStore!.GetContainer(row.Id)!.SnapshotVersions(key))
            {
                if (!version.IsDeleteMarker) result.Add(version);
            }
            return result;
        }

        private static int NoncurrentCount(ServiceStack stack, Container row, string key)
        {
            return Noncurrent(stack, row, key).Count;
        }

        private static MemoryVersion NewestNoncurrent(ServiceStack stack, Container row, string key)
        {
            List<MemoryVersion> versions = Noncurrent(stack, row, key);
            if (versions.Count == 0) throw new InvalidOperationException("no noncurrent version of " + key);
            return versions[versions.Count - 1];
        }

        private static bool LatestIsMarker(ServiceStack stack, Container row, string key)
        {
            List<MemoryVersion> chain = stack.MemoryStore!.GetContainer(row.Id)!.SnapshotVersions(key);
            return Live(stack, row, key) == null && chain.Count > 0 && chain[chain.Count - 1].IsDeleteMarker;
        }

        private static string Snapshot(MemoryValue value)
        {
            ValueEnvelope? envelope = MemoryValueOperations.ToEnvelope(value);
            if (envelope == null) return "(none)";
            return Encoding.UTF8.GetString(ValueEnvelopeWriter.Write(envelope));
        }

        private static string HashText(MemoryValue value)
        {
            MemoryHashValue? hash = value as MemoryHashValue;
            if (hash == null) return "(not a hash)";
            List<string> pairs = new List<string>();
            foreach (KeyValuePair<ByteKey, byte[]> pair in hash.Fields) pairs.Add(Encoding.UTF8.GetString(pair.Key.Bytes) + "=" + Encoding.UTF8.GetString(pair.Value));
            pairs.Sort(StringComparer.Ordinal);
            return "{" + String.Join(",", pairs) + "}";
        }

        private static async Task ChangeAsync(ServiceStack stack, Container row, DataTypeContext ctx, string key, CancellationToken ct, params string[] args)
        {
            string label = String.Join(" ", args);
            MemoryEntry? live = Live(stack, row, key);
            if (live == null) throw new InvalidOperationException(label + ": the key must exist");
            string before = Snapshot(live.Value);
            string versionId = live.Metadata.VersionId;
            long sequence = live.Metadata.VersionSequence;
            int count = NoncurrentCount(stack, row, key);

            string reply = await RunAsync(stack, ctx, ct, args).ConfigureAwait(false);
            Check.False(reply.StartsWith("-", StringComparison.Ordinal), label + ": " + reply);
            Check.Equal(count + 1, NoncurrentCount(stack, row, key), label + ": one new version");
            MemoryVersion newest = NewestNoncurrent(stack, row, key);
            Check.Equal(versionId, newest.Metadata.VersionId, label + ": the version keeps the prior version ID");
            Check.Equal(sequence, newest.Metadata.VersionSequence, label + ": and its sequence");
            Check.Equal(ExtentStateEnum.Noncurrent, newest.Metadata.State, label + ": noncurrent");
            Check.True(newest.Metadata.NoncurrentSinceUtc.HasValue, label + ": noncurrent since");
            Check.Equal(before, Snapshot(newest.Entry!.Value), label + ": the version holds the value before the command");
            Check.False(ReferenceEquals(newest.Entry.Value, live.Value), label + ": the version is a clone");
            MemoryEntry? after = Live(stack, row, key);
            if (after != null)
            {
                Check.True(VersionIdGenerator.IsValid(after.Metadata.VersionId) && after.Metadata.VersionId != versionId, label + ": the current value has a new version ID");
                Check.True(after.Metadata.VersionSequence > sequence, label + ": and a newer sequence");
                Check.True(after.PreImage == null, label + ": no pre-image left");
            }
        }

        private static async Task NoChangeAsync(ServiceStack stack, Container row, DataTypeContext ctx, string key, CancellationToken ct, params string[] args)
        {
            string label = String.Join(" ", args);
            MemoryEntry? live = Live(stack, row, key);
            string? versionId = live?.Metadata.VersionId;
            int count = NoncurrentCount(stack, row, key);
            string reply = await RunAsync(stack, ctx, ct, args).ConfigureAwait(false);
            Check.False(reply.StartsWith("-EXCEPTION", StringComparison.Ordinal), label + ": " + reply);
            Check.Equal(count, NoncurrentCount(stack, row, key), label + ": no version");
            MemoryEntry? after = Live(stack, row, key);
            Check.Equal(versionId, after?.Metadata.VersionId, label + ": the version ID is unchanged");
            Check.True(after == null || after.PreImage == null, label + ": no pre-image left");
        }

        private static void CheckDeleted(ServiceStack stack, Container row, string key, string hashText)
        {
            Check.True(LatestIsMarker(stack, row, key), key + ": a marker is the latest version");
            Check.Equal(hashText, HashText(NewestNoncurrent(stack, row, key).Entry!.Value), key + ": the deleted value is kept");
        }

        private static void CheckDeletedList(ServiceStack stack, Container row, string key)
        {
            Check.True(LatestIsMarker(stack, row, key), key + ": a marker is the latest version");
            Check.Equal(ValueTypeEnum.List, NewestNoncurrent(stack, row, key).Entry!.ValueType, key + ": the flushed list is kept");
        }

        private static void CheckAccounting(ServiceStack stack)
        {
            // Entry bytes are exactly the live entries plus the noncurrent clones and retired values; no pre-image is
            // left charged after a command.
            MemoryStore store = stack.MemoryStore!;
            long recount = 0;
            foreach (MemoryContainer container in store.GetContainers())
            {
                foreach (MemoryEntry entry in container.SnapshotEntries())
                {
                    recount += entry.AccountedBytes;
                    Check.True(entry.PreImage == null, entry.Key + ": no pre-image left charged");
                }

                foreach (MemoryVersion version in container.SnapshotAllVersions())
                {
                    if (version.Entry != null) recount += version.Entry.AccountedBytes;
                }
            }

            Check.Equal(recount, store.Accountant.EntryBytes, "entry bytes include live values and noncurrent versions exactly");
        }

        #endregion
    }
}
