namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using Test.Shared.Suites.EngineContract;
    using Touchstone.Core;

    /// <summary>
    /// Object versioning (S3_VERSIONING_PLAN.md Model, V1 to V5 and V11) through the service layer and the key engine:
    /// version history, version reads, enumeration, delete markers, permanent deletes with promotion, suspended
    /// null-version semantics, counters, every delete path (D2), structured values (D1), retention, backups, and
    /// concurrent writers. Runs on the Durable target and, retargeted, on the Memory target.
    /// </summary>
    public static class VersioningSuite
    {
        /// <summary>
        /// Cases that do not apply to the Memory target, with the reason.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> MemorySkips = new Dictionary<string, string>
        {
            { "BackupRoundTrip", "Backups are a Durable-mode feature" },
            { "RehydrateVersions", "Rehydration is a Durable-mode feature" }
        };

        /// <summary>
        /// Build the versioning suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        /// <param name="target">Target the suite is built for (Memory-only cases are skipped on Durable).</param>
        public static TestSuiteDescriptor Build(TestTargetEnum target = TestTargetEnum.Durable)
        {
            return new TestSuiteDescriptor(
                suiteId: "Versioning",
                displayName: "Object versioning",
                cases: new List<TestCaseDescriptor>
                {
                    DbTest.StackCase("Versioning", "EnabledOverwrite", "Enabled: overwrites keep every version, readable by version ID", async (stack, ct) =>
                    {
                        string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                        ObjectWriteResponse v1 = await WriteAsync(stack, container, "k", "one", ct);
                        ObjectWriteResponse v2 = await WriteAsync(stack, container, "k", "two!", ct);
                        ObjectWriteResponse v3 = await WriteAsync(stack, container, "k", "three", ct);
                        Check.True(VersionIdGenerator.IsValid(v1.VersionId), "v1 has a generated version ID");
                        Check.True(VersionIdGenerator.IsValid(v2.VersionId), "v2 has a generated version ID");
                        Check.True(v1.VersionId != v2.VersionId && v2.VersionId != v3.VersionId, "version IDs differ");
                        Check.True(v2.Replaced, "the overwrite replaced the current version");

                        Check.Equal("three", await ReadCurrentAsync(stack, container, "k", ct), "current is the latest write");
                        Check.Equal("one", await ReadVersionAsync(stack, container, "k", v1.VersionId, ct), "v1 readable");
                        Check.Equal("two!", await ReadVersionAsync(stack, container, "k", v2.VersionId, ct), "v2 readable");
                        Check.Equal("three", await ReadVersionAsync(stack, container, "k", v3.VersionId, ct), "v3 readable");

                        ObjectMetadata? m1 = await stack.Reads.ReadVersionMetadataAsync(container, "k", v1.VersionId, ct);
                        Check.NotNull(m1, "v1 metadata");
                        Check.False(m1!.IsLatest, "v1 is not latest");
                        ObjectMetadata? m3 = await stack.Reads.ReadVersionMetadataAsync(container, "k", v3.VersionId, ct);
                        Check.True(m3!.IsLatest, "v3 is latest");
                        Check.True((await stack.Reads.ReadVersionMetadataAsync(container, "k", VersionIdGenerator.Generate(), ct)) == null, "unknown version ID");

                        Container row = await RowAsync(stack, container, ct);
                        Check.Equal(1L, row.ObjectCount, "one current object");
                        Check.Equal(5L, row.TotalBytes, "current bytes");
                        Check.Equal(2L, row.NoncurrentVersionCount, "two noncurrent versions");
                        Check.Equal(7L, row.NoncurrentBytes, "noncurrent bytes");
                        Check.Equal(0L, row.DeleteMarkerCount, "no markers");

                        StatisticsResponse stats = await stack.Statistics.GetAsync(ct);
                        ContainerStatistics? entry = null;
                        foreach (ContainerStatistics c in stats.Containers) if (c.Name == container) entry = c;
                        Check.NotNull(entry, "stats entry");
                        Check.Equal(2L, entry!.NoncurrentVersionCount, "stats noncurrent count");
                        Check.Equal(7L, entry.NoncurrentBytes, "stats noncurrent bytes");
                        Check.Equal(0L, entry.DeleteMarkerCount, "stats markers");
                    }),

                    DbTest.StackCase("Versioning", "Enumeration", "Version listing: key byte order, newest first, paging, prefix, delimiter", async (stack, ct) =>
                    {
                        string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                        string id = (await RowAsync(stack, container, ct)).Id;
                        List<string> expected = new List<string>();
                        string[] keys = new string[] { "a", "b/1", "b/2", "c" };
                        foreach (string key in keys)
                        {
                            List<string> ids = new List<string>();
                            for (int i = 0; i < 3; i++) ids.Add((await WriteAsync(stack, container, key, key + i, ct)).VersionId);
                            ids.Reverse();
                            foreach (string v in ids) expected.Add(key + "@" + v);
                        }
                        await stack.Deletes.DeleteWithResultAsync(container, "c", ct);

                        ObjectVersionEnumerationResult all = await stack.Db.Extents.EnumerateVersionsAsync(id, new ObjectVersionEnumerationQuery(), ct);
                        Check.Equal(13, all.Versions.Count, "12 versions and a marker");
                        Check.False(all.IsTruncated, "one page");
                        Check.Equal("a", all.Versions[0].Key, "first key");
                        Check.True(all.Versions[0].IsLatest, "first version of a is latest");
                        Check.False(all.Versions[1].IsLatest, "second version of a is not latest");
                        Check.True(all.Versions[9].IsDeleteMarker && all.Versions[9].Key == "c", "c's newest is the marker");
                        Check.True(all.Versions[9].IsLatest, "the marker is latest");
                        Check.False(all.Versions[10].IsLatest, "c's object version is no longer latest");
                        for (int i = 1; i < all.Versions.Count; i++)
                        {
                            ObjectVersion prev = all.Versions[i - 1];
                            ObjectVersion cur = all.Versions[i];
                            if (prev.Key == cur.Key) Check.True(prev.VersionSequence > cur.VersionSequence, "newest first within a key");
                            else Check.True(String.CompareOrdinal(prev.Key, cur.Key) < 0, "keys ascending");
                        }

                        // Paging with markers walks the same sequence.
                        List<string> paged = new List<string>();
                        ObjectVersionEnumerationQuery q = new ObjectVersionEnumerationQuery { MaxResults = 2 };
                        int pages = 0;
                        while (true)
                        {
                            ObjectVersionEnumerationResult page = await stack.Db.Extents.EnumerateVersionsAsync(id, q, ct);
                            pages++;
                            Check.True(page.Versions.Count <= 2, "page size");
                            foreach (ObjectVersion v in page.Versions) paged.Add(v.Key + "@" + v.VersionId);
                            if (!page.IsTruncated) break;
                            q = new ObjectVersionEnumerationQuery { MaxResults = 2, KeyMarker = page.NextKeyMarker, VersionIdMarker = page.NextVersionIdMarker };
                            Check.True(pages < 20, "paging terminates");
                        }
                        Check.Equal(13, paged.Count, "every version paged");
                        for (int i = 0; i < 12; i++)
                        {
                            if (i < 9) Check.Equal(expected[i], paged[i], "paged order " + i);
                        }

                        ObjectVersionEnumerationResult delimited = await stack.Db.Extents.EnumerateVersionsAsync(id, new ObjectVersionEnumerationQuery { Delimiter = "/" }, ct);
                        Check.Equal(1, delimited.CommonPrefixes.Count, "one common prefix");
                        Check.Equal("b/", delimited.CommonPrefixes[0], "common prefix b/");
                        Check.Equal(7, delimited.Versions.Count, "a and c versions");

                        ObjectVersionEnumerationResult prefixed = await stack.Db.Extents.EnumerateVersionsAsync(id, new ObjectVersionEnumerationQuery { Prefix = "b/" }, ct);
                        Check.Equal(6, prefixed.Versions.Count, "b/ versions");

                        ObjectVersionEnumerationResult afterKey = await stack.Db.Extents.EnumerateVersionsAsync(id, new ObjectVersionEnumerationQuery { KeyMarker = "b/2", VersionIdMarker = "zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz" }, ct);
                        Check.Equal("c", afterKey.Versions[0].Key, "an unknown version ID marker starts after the whole key");
                    }),

                    DbTest.StackCase("Versioning", "DeleteMarker", "A delete without a version ID leaves a delete marker", async (stack, ct) =>
                    {
                        string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                        ObjectWriteResponse v1 = await WriteAsync(stack, container, "k", "one", ct);
                        ObjectDeleteResult deleted = await stack.Deletes.DeleteWithResultAsync(container, "k", ct);
                        Check.True(deleted.Deleted, "deleted");
                        Check.True(deleted.DeleteMarkerCreated, "marker created");
                        Check.True(VersionIdGenerator.IsValid(deleted.DeleteMarkerVersionId), "marker version ID");
                        Check.True((await ReadCurrentAsync(stack, container, "k", ct)) == null, "no current object");
                        Check.False(await stack.Reads.ExistsAsync(container, "k", ct), "does not exist");
                        Check.Equal("one", await ReadVersionAsync(stack, container, "k", v1.VersionId, ct), "old version readable");

                        ObjectMetadata? marker = await stack.Reads.ReadVersionMetadataAsync(container, "k", deleted.DeleteMarkerVersionId!, ct);
                        Check.NotNull(marker, "marker described");
                        Check.True(marker!.IsDeleteMarker, "is a marker");
                        Check.True(marker.IsLatest, "marker is latest");

                        ObjectDeleteResult again = await stack.Deletes.DeleteWithResultAsync(container, "missing", ct);
                        Check.True(again.DeleteMarkerCreated, "S3 creates a marker even for a missing key");

                        Container row = await RowAsync(stack, container, ct);
                        Check.Equal(0L, row.ObjectCount, "no current objects");
                        Check.Equal(1L, row.NoncurrentVersionCount, "one noncurrent");
                        Check.Equal(2L, row.DeleteMarkerCount, "two markers");

                        Check.False(await stack.Deletes.DeleteAsync(container, "k", ct), "plain delete of a deleted key finds nothing");
                        Check.Equal(2L, (await RowAsync(stack, container, ct)).DeleteMarkerCount, "no marker for a plain delete that found nothing");
                    }),

                    DbTest.StackCase("Versioning", "PermanentDelete", "Permanent deletes promote the next newest version; deleting the latest marker undeletes", async (stack, ct) =>
                    {
                        string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                        ObjectWriteResponse v1 = await WriteAsync(stack, container, "k", "one", ct);
                        ObjectWriteResponse v2 = await WriteAsync(stack, container, "k", "two", ct);
                        ObjectWriteResponse v3 = await WriteAsync(stack, container, "k", "three", ct);

                        ObjectDeleteResult middle = await stack.Deletes.DeleteVersionAsync(container, "k", v2.VersionId, ct);
                        Check.True(middle.Deleted, "noncurrent version deleted");
                        Check.True((middle.PromotedVersionId) == null, "no promotion for a noncurrent version");
                        Check.True((await ReadVersionAsync(stack, container, "k", v2.VersionId, ct)) == null, "v2 gone");
                        Check.Equal("three", await ReadCurrentAsync(stack, container, "k", ct), "current unchanged");

                        ObjectDeleteResult latest = await stack.Deletes.DeleteVersionAsync(container, "k", v3.VersionId, ct);
                        Check.Equal(v1.VersionId, latest.PromotedVersionId, "v1 promoted");
                        Check.Equal("one", await ReadCurrentAsync(stack, container, "k", ct), "v1 is current again");
                        Container row = await RowAsync(stack, container, ct);
                        Check.Equal(1L, row.ObjectCount, "one current");
                        Check.Equal(0L, row.NoncurrentVersionCount, "no noncurrent left");

                        ObjectDeleteResult marker = await stack.Deletes.DeleteWithResultAsync(container, "k", ct);
                        Check.True((await ReadCurrentAsync(stack, container, "k", ct)) == null, "deleted");
                        ObjectDeleteResult undelete = await stack.Deletes.DeleteVersionAsync(container, "k", marker.DeleteMarkerVersionId!, ct);
                        Check.True(undelete.IsDeleteMarker, "a marker was removed");
                        Check.Equal(v1.VersionId, undelete.PromotedVersionId, "undelete promotes v1");
                        Check.Equal("one", await ReadCurrentAsync(stack, container, "k", ct), "undeleted");

                        ObjectDeleteResult missing = await stack.Deletes.DeleteVersionAsync(container, "k", VersionIdGenerator.Generate(), ct);
                        Check.False(missing.Deleted, "unknown version deletes nothing");

                        row = await RowAsync(stack, container, ct);
                        Check.Equal(0L, row.DeleteMarkerCount, "no markers");
                        Check.Equal(1L, row.ObjectCount, "one current");
                    }),

                    DbTest.StackCase("Versioning", "MarkerStaysMarker", "Deleting the current version under a marker keeps the key deleted", async (stack, ct) =>
                    {
                        string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                        ObjectWriteResponse v1 = await WriteAsync(stack, container, "k", "one", ct);
                        await stack.Deletes.DeleteWithResultAsync(container, "k", ct);
                        ObjectWriteResponse v2 = await WriteAsync(stack, container, "k", "two", ct);
                        ObjectDeleteResult removed = await stack.Deletes.DeleteVersionAsync(container, "k", v2.VersionId, ct);
                        Check.True((removed.PromotedVersionId) == null, "the newest remaining row is a marker: nothing promoted");
                        Check.True((await ReadCurrentAsync(stack, container, "k", ct)) == null, "key stays deleted");
                        Check.Equal("one", await ReadVersionAsync(stack, container, "k", v1.VersionId, ct), "v1 still there");
                    }),

                    DbTest.StackCase("Versioning", "Suspended", "Suspended: writes and deletes replace the null version; older versions stay", async (stack, ct) =>
                    {
                        string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Unversioned, ct);
                        ObjectWriteResponse pre = await WriteAsync(stack, container, "k", "pre", ct);
                        Check.Equal(Constants.NullVersionId, pre.VersionId, "unversioned writes are the null version");
                        await stack.Containers.SetVersioningAsync(container, ContainerVersioningStateEnum.Enabled, ct);
                        ObjectWriteResponse v1 = await WriteAsync(stack, container, "k", "one", ct);
                        Check.Equal("pre", await ReadVersionAsync(stack, container, "k", Constants.NullVersionId, ct), "the pre-versioning object is the null version");
                        await stack.Containers.SetVersioningAsync(container, ContainerVersioningStateEnum.Suspended, ct);

                        ObjectWriteResponse s1 = await WriteAsync(stack, container, "k", "s1", ct);
                        Check.Equal(Constants.NullVersionId, s1.VersionId, "suspended writes are the null version");
                        Check.Equal("s1", await ReadVersionAsync(stack, container, "k", Constants.NullVersionId, ct), "the null version was replaced");
                        ObjectWriteResponse s2 = await WriteAsync(stack, container, "k", "s2", ct);
                        Check.Equal("s2", await ReadVersionAsync(stack, container, "k", Constants.NullVersionId, ct), "replaced again");
                        Check.Equal("one", await ReadVersionAsync(stack, container, "k", v1.VersionId, ct), "the enabled-era version stays");

                        string id = (await RowAsync(stack, container, ct)).Id;
                        ObjectVersionEnumerationResult list = await stack.Db.Extents.EnumerateVersionsAsync(id, new ObjectVersionEnumerationQuery(), ct);
                        Check.Equal(2, list.Versions.Count, "null and v1");
                        Check.Equal(Constants.NullVersionId, list.Versions[0].VersionId, "null is newest");

                        ObjectDeleteResult deleted = await stack.Deletes.DeleteWithResultAsync(container, "k", ct);
                        Check.Equal(Constants.NullVersionId, deleted.DeleteMarkerVersionId, "a suspended delete leaves a null marker");
                        list = await stack.Db.Extents.EnumerateVersionsAsync(id, new ObjectVersionEnumerationQuery(), ct);
                        Check.Equal(2, list.Versions.Count, "the null marker replaced the null version");
                        Check.True(list.Versions[0].IsDeleteMarker, "marker first");

                        Container row = await RowAsync(stack, container, ct);
                        Check.Equal(0L, row.ObjectCount, "no current");
                        Check.Equal(1L, row.NoncurrentVersionCount, "v1 noncurrent");
                        Check.Equal(3L, row.NoncurrentBytes, "v1 bytes");
                        Check.Equal(1L, row.DeleteMarkerCount, "one marker");

                        ObjectWriteResponse s3 = await WriteAsync(stack, container, "k", "s3", ct);
                        list = await stack.Db.Extents.EnumerateVersionsAsync(id, new ObjectVersionEnumerationQuery(), ct);
                        Check.Equal(2, list.Versions.Count, "the write replaced the null marker");
                        Check.Equal(0L, (await RowAsync(stack, container, ct)).DeleteMarkerCount, "no markers");
                    }),

                    DbTest.StackCase("Versioning", "UnversionedUnchanged", "Unversioned containers keep no history and no markers", async (stack, ct) =>
                    {
                        string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Unversioned, ct);
                        await WriteAsync(stack, container, "k", "one", ct);
                        await WriteAsync(stack, container, "k", "two", ct);
                        ObjectDeleteResult deleted = await stack.Deletes.DeleteWithResultAsync(container, "k", ct);
                        Check.False(deleted.DeleteMarkerCreated, "no marker");
                        Check.Equal(Constants.NullVersionId, deleted.VersionId, "null version removed");
                        Container row = await RowAsync(stack, container, ct);
                        Check.Equal(0L, row.NoncurrentVersionCount, "no noncurrent");
                        Check.Equal(0L, row.DeleteMarkerCount, "no markers");
                        ObjectVersionEnumerationResult list = await stack.Db.Extents.EnumerateVersionsAsync(row.Id, new ObjectVersionEnumerationQuery(), ct);
                        Check.Equal(0, list.Versions.Count, "nothing listed");
                    }),

                    DbTest.StackCase("Versioning", "EngineDeletePaths", "DEL, UNLINK, GETDEL, RENAME, MOVE, FLUSHDB, and FLUSHALL leave markers (D2)", async (stack, ct) =>
                    {
                        string db0 = await NewContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                        string db1 = await NewContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                        Container row0 = await RowAsync(stack, db0, ct);
                        Container row1 = await RowAsync(stack, db1, ct);
                        List<DataTypeContainer> dbs = new List<DataTypeContainer> { new DataTypeContainer(row0.Id, row0.Name, 0), new DataTypeContainer(row1.Id, row1.Name, 1) };
                        DataTypeContext context = Context(dbs, 0);
                        IDataTypeEngine engine = Engine(stack);
                        try
                        {
                            foreach (string k in new string[] { "d", "u", "g", "r", "m", "f1", "f2" }) await Expect(engine, context, "+OK\r\n", ct, "SET", k, "v-" + k);
                            await Expect(engine, context, "+OK\r\n", ct, "SET", "d", "v-d2");
                            await Expect(engine, context, ":1\r\n", ct, "DEL", "d");
                            await Expect(engine, context, ":1\r\n", ct, "UNLINK", "u");
                            await Expect(engine, context, "$3\r\nv-g\r\n", ct, "GETDEL", "g");
                            await Expect(engine, context, "+OK\r\n", ct, "RENAME", "r", "r2");
                            await Expect(engine, context, ":1\r\n", ct, "MOVE", "m", "1");

                            await CheckDeletedAsync(stack, row0.Id, "d", 2, ct);
                            await CheckDeletedAsync(stack, row0.Id, "u", 1, ct);
                            await CheckDeletedAsync(stack, row0.Id, "g", 1, ct);
                            await CheckDeletedAsync(stack, row0.Id, "r", 1, ct);
                            await CheckDeletedAsync(stack, row0.Id, "m", 1, ct);
                            Check.Equal("v-r", await ReadCurrentAsync(stack, db0, "r2", ct), "rename destination is current");
                            Check.Equal("v-m", await ReadCurrentAsync(stack, db1, "m", ct), "move destination is current");

                            // RENAME over an existing destination keeps the destination's old value as a version.
                            await Expect(engine, context, "+OK\r\n", ct, "SET", "x", "new");
                            await Expect(engine, context, "+OK\r\n", ct, "RENAME", "x", "r2");
                            ObjectVersionEnumerationResult r2 = await stack.Db.Extents.EnumerateVersionsAsync(row0.Id, new ObjectVersionEnumerationQuery { Prefix = "r2" }, ct);
                            Check.Equal(2, r2.Versions.Count, "r2 has two versions");
                            Check.Equal("new", await ReadCurrentAsync(stack, db0, "r2", ct), "renamed value is current");

                            // COPY creates a new version at the destination.
                            await Expect(engine, context, ":1\r\n", ct, "COPY", "r2", "f1", "REPLACE");
                            ObjectVersionEnumerationResult f1 = await stack.Db.Extents.EnumerateVersionsAsync(row0.Id, new ObjectVersionEnumerationQuery { Prefix = "f1" }, ct);
                            Check.Equal(2, f1.Versions.Count, "copy kept the old destination value");
                            Check.False(f1.Versions[0].IsDeleteMarker || f1.Versions[1].IsDeleteMarker, "no marker for COPY REPLACE");

                            await Expect(engine, context, "+OK\r\n", ct, "FLUSHDB");
                            await CheckDeletedAsync(stack, row0.Id, "f2", 1, ct);
                            Check.Equal(0L, (await RowAsync(stack, db0, ct)).ObjectCount, "db0 empty");

                            await Expect(engine, context, "+OK\r\n", ct, "FLUSHALL");
                            await CheckDeletedAsync(stack, row1.Id, "m", 1, ct);
                            Check.Equal(0L, (await RowAsync(stack, db1, ct)).ObjectCount, "db1 empty");
                        }
                        finally
                        {
                            DisposeEngine(stack, engine);
                        }
                    }),

                    DbTest.StackCase("Versioning", "RespCurrentOnly", "RESP sees only current objects; in-place string commands and structured overwrites keep versions (V11)", async (stack, ct) =>
                    {
                        string db0 = await NewContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                        Container row0 = await RowAsync(stack, db0, ct);
                        DataTypeContext context = Context(new List<DataTypeContainer> { new DataTypeContainer(row0.Id, row0.Name, 0) }, 0);
                        IDataTypeEngine engine = Engine(stack);
                        try
                        {
                            await Expect(engine, context, "+OK\r\n", ct, "SET", "k", "a");
                            await Expect(engine, context, ":2\r\n", ct, "APPEND", "k", "b");
                            await Expect(engine, context, ":1\r\n", ct, "INCR", "c");
                            await Expect(engine, context, ":2\r\n", ct, "INCR", "c");
                            await Expect(engine, context, "+OK\r\n", ct, "SET", "gone", "x");
                            await Expect(engine, context, ":1\r\n", ct, "DEL", "gone");

                            await Expect(engine, context, "$2\r\nab\r\n", ct, "GET", "k");
                            await Expect(engine, context, "_\r\n", ct, "GET", "gone");
                            await Expect(engine, context, ":0\r\n", ct, "EXISTS", "gone");
                            await Expect(engine, context, ":2\r\n", ct, "DBSIZE");
                            await Expect(engine, context, ":2\r\n", ct, "EXISTS", "k", "c", "gone");

                            ObjectVersionEnumerationResult k = await stack.Db.Extents.EnumerateVersionsAsync(row0.Id, new ObjectVersionEnumerationQuery { Prefix = "k" }, ct);
                            Check.Equal(2, k.Versions.Count, "APPEND made a version");
                            ObjectVersionEnumerationResult c = await stack.Db.Extents.EnumerateVersionsAsync(row0.Id, new ObjectVersionEnumerationQuery { Prefix = "c" }, ct);
                            Check.Equal(2, c.Versions.Count, "each INCR made a version");

                            // A structured value copied over a string keeps the string as a noncurrent version.
                            await Expect(engine, context, ":1\r\n", ct, "HSET", "h", "f", "v");
                            await Expect(engine, context, ":1\r\n", ct, "COPY", "h", "k", "REPLACE");
                            await Expect(engine, context, "+hash\r\n", ct, "TYPE", "k");
                            k = await stack.Db.Extents.EnumerateVersionsAsync(row0.Id, new ObjectVersionEnumerationQuery { Prefix = "k" }, ct);
                            Check.Equal(3, k.Versions.Count, "the hash plus two noncurrent strings");
                            Check.True(k.Versions[0].IsLatest && !k.Versions[1].IsLatest, "the hash is current");
                            await Expect(engine, context, ":3\r\n", ct, "DBSIZE");
                        }
                        finally
                        {
                            DisposeEngine(stack, engine);
                        }
                    }),

                    DbTest.StackCase("Versioning", "StructuredLatestOnly", "Structured values keep only the latest version and leave a marker on delete (D1, D2)", async (stack, ct) =>
                    {
                        string db0 = await NewContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                        Container row0 = await RowAsync(stack, db0, ct);
                        DataTypeContext context = Context(new List<DataTypeContainer> { new DataTypeContainer(row0.Id, row0.Name, 0) }, 0);
                        IDataTypeEngine engine = Engine(stack);
                        try
                        {
                            await Expect(engine, context, ":1\r\n", ct, "HSET", "h", "f", "1");
                            await Expect(engine, context, ":1\r\n", ct, "HSET", "h", "g", "2");
                            ObjectVersionEnumerationResult list = await stack.Db.Extents.EnumerateVersionsAsync(row0.Id, new ObjectVersionEnumerationQuery(), ct);
                            Check.Equal(1, list.Versions.Count, "a structured value has one version");
                            await Expect(engine, context, ":1\r\n", ct, "DEL", "h");
                            list = await stack.Db.Extents.EnumerateVersionsAsync(row0.Id, new ObjectVersionEnumerationQuery(), ct);
                            Check.Equal(1, list.Versions.Count, "only the marker remains");
                            Check.True(list.Versions[0].IsDeleteMarker, "marker");

                            // A string overwritten by a structured value stays as a version.
                            await Expect(engine, context, "+OK\r\n", ct, "SET", "s", "str");
                            await Expect(engine, context, ":1\r\n", ct, "DEL", "s");
                            await Expect(engine, context, ":1\r\n", ct, "RPUSH", "s", "a");
                            await Expect(engine, context, "$1\r\na\r\n", ct, "LPOP", "s");
                        }
                        finally
                        {
                            DisposeEngine(stack, engine);
                        }

                        Container row = await RowAsync(stack, db0, ct);
                        Check.Equal(0L, row.ObjectCount, "nothing current");
                        Check.Equal(1L, row.NoncurrentVersionCount, "the string version");
                        Check.Equal(3L, row.DeleteMarkerCount, "markers for h, s, and the emptied list");
                    }),

                    DbTest.StackCase("Versioning", "TtlSweeper", "TTL expiry leaves a delete marker (D2)", async (stack, ct) =>
                    {
                        string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                        ObjectWriteResponse v1 = await stack.Writes.WriteAsync(container, "t", Payload("ttl"), "text/plain", null, null, null, false, ct, null, ObjectExpiry.FromTtlSeconds(1));
                        await Task.Delay(1500, ct);
                        await stack.Sweeper.RunOnceAsync(ct);
                        Container row = await RowAsync(stack, container, ct);
                        ObjectVersionEnumerationResult list = await stack.Db.Extents.EnumerateVersionsAsync(row.Id, new ObjectVersionEnumerationQuery(), ct);
                        Check.Equal(2, list.Versions.Count, "marker and the expired version");
                        Check.True(list.Versions[0].IsDeleteMarker, "marker is latest");
                        Check.Equal(v1.VersionId, list.Versions[1].VersionId, "the expired version is kept");
                        Check.Equal(0L, row.ObjectCount, "no current");
                        Check.Equal(1L, row.DeleteMarkerCount, "one marker");
                    }),

                    DbTest.StackCase("Versioning", "LazyExpiry", "A write over an expired key leaves a marker before the new version (D2)", async (stack, ct) =>
                    {
                        string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                        await stack.Writes.WriteAsync(container, "t", Payload("ttl"), "text/plain", null, null, null, false, ct, null, ObjectExpiry.FromTtlSeconds(1));
                        await Task.Delay(1500, ct);
                        await WriteAsync(stack, container, "t", "fresh", ct);
                        Container row = await RowAsync(stack, container, ct);
                        ObjectVersionEnumerationResult list = await stack.Db.Extents.EnumerateVersionsAsync(row.Id, new ObjectVersionEnumerationQuery(), ct);
                        Check.Equal(3, list.Versions.Count, "new version, marker, expired version");
                        Check.True(list.Versions[1].IsDeleteMarker, "the marker sits between");
                        Check.Equal("fresh", await ReadCurrentAsync(stack, container, "t", ct), "current");
                    }),

                    DbTest.StackCase("Versioning", "Restore", "RestoreVersionAsync copies a version to a new current version", async (stack, ct) =>
                    {
                        string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                        ObjectWriteResponse v1 = await WriteAsync(stack, container, "k", "one", ct);
                        await WriteAsync(stack, container, "k", "two", ct);
                        string restored = await stack.Writes.RestoreVersionAsync(container, "k", v1.VersionId, ct);
                        Check.True(VersionIdGenerator.IsValid(restored) && restored != v1.VersionId, "new version ID");
                        Check.Equal("one", await ReadCurrentAsync(stack, container, "k", ct), "restored content is current");
                        Check.Equal(2L, (await RowAsync(stack, container, ct)).NoncurrentVersionCount, "two noncurrent");
                    }),

                    DbTest.StackCase("Versioning", "ContainerDelete", "A container with versions is not empty; force removes every version", async (stack, ct) =>
                    {
                        string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                        await WriteAsync(stack, container, "k", "one", ct);
                        await stack.Deletes.DeleteWithResultAsync(container, "k", ct);
                        await Check.ThrowsAsync<PepperX.Core.Exceptions.ContainerNotEmptyException>(() => stack.Containers.DeleteAsync(container, false, ct), "versions keep it non-empty");
                        await stack.Containers.DeleteAsync(container, true, ct);
                        Check.True((await stack.Db.Containers.ReadByNameAsync(container, ct)) == null, "deleted");
                    }),

                    DbTest.StackCase("Versioning", "ConcurrentWriters", "Many parallel writers: no version is lost and the order is total", async (stack, ct) =>
                    {
                        string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                        ConcurrentBag<string> ids = new ConcurrentBag<string>();
                        List<Task> writers = new List<Task>();
                        for (int w = 0; w < 8; w++)
                        {
                            int writer = w;
                            writers.Add(Task.Run(async () =>
                            {
                                for (int i = 0; i < 10; i++) ids.Add((await WriteAsync(stack, container, "hot", writer + ":" + i, ct)).VersionId);
                            }, ct));
                        }
                        await Task.WhenAll(writers);
                        Container row = await RowAsync(stack, container, ct);
                        ObjectVersionEnumerationResult list = await stack.Db.Extents.EnumerateVersionsAsync(row.Id, new ObjectVersionEnumerationQuery(), ct);
                        Check.Equal(80, list.Versions.Count, "every version kept");
                        HashSet<string> distinct = new HashSet<string>(ids);
                        Check.Equal(80, distinct.Count, "distinct version IDs");
                        for (int i = 1; i < list.Versions.Count; i++) Check.True(list.Versions[i - 1].VersionSequence > list.Versions[i].VersionSequence, "strict order");
                        Check.True(list.Versions[0].IsLatest, "newest is latest");
                        Check.Equal(1L, row.ObjectCount, "one current");
                        Check.Equal(79L, row.NoncurrentVersionCount, "79 noncurrent");
                    }),
                    DbTest.StackCase("Versioning", "MetadataKeepsVersion", "Metadata updates keep the version ID; a noncurrent version's tags change in place", async (stack, ct) =>
                    {
                        string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                        ObjectWriteResponse v1 = await WriteAsync(stack, container, "k", "one", ct);
                        ObjectWriteResponse v2 = await WriteAsync(stack, container, "k", "two", ct);
                        ObjectWriteResponse updated = await stack.Writes.UpdateMetadataAsync(container, "k", new UpdateMetadataRequest { Tags = new Dictionary<string, string> { { "t", "current" } } }, ct);
                        Check.Equal(v2.VersionId, updated.VersionId, "the current version keeps its ID");
                        Container row = await RowAsync(stack, container, ct);
                        Check.Equal(1L, row.NoncurrentVersionCount, "no new version");
                        Check.Equal(1L, row.ObjectCount, "one current");
                        Check.Equal("two", await ReadCurrentAsync(stack, container, "k", ct), "payload kept");
                        ObjectMetadata? current = await stack.Reads.ReadVersionMetadataAsync(container, "k", v2.VersionId, ct);
                        Check.Equal("current", current!.Tags["t"], "current tags updated");

                        ObjectWriteResponse old = await stack.Writes.UpdateMetadataAsync(container, "k", new UpdateMetadataRequest { Tags = new Dictionary<string, string> { { "t", "old" } } }, v1.VersionId, ct);
                        Check.Equal(v1.VersionId, old.VersionId, "the noncurrent version keeps its ID");
                        ObjectMetadata? m1 = await stack.Reads.ReadVersionMetadataAsync(container, "k", v1.VersionId, ct);
                        Check.Equal("old", m1!.Tags["t"], "noncurrent tags updated");
                        Check.False(m1.IsLatest, "still noncurrent");
                        Check.Equal("one", await ReadVersionAsync(stack, container, "k", v1.VersionId, ct), "noncurrent payload kept");
                        Check.Equal(1L, (await RowAsync(stack, container, ct)).NoncurrentVersionCount, "still one noncurrent version");

                        ObjectDeleteResult marker = await stack.Deletes.DeleteWithResultAsync(container, "k", ct);
                        await Check.ThrowsAsync<ObjectNotFoundException>(() => stack.Writes.UpdateMetadataAsync(container, "k", new UpdateMetadataRequest { Tags = new Dictionary<string, string>() }, marker.DeleteMarkerVersionId, ct), "a delete marker has no tags");
                    }),
                    DbTest.StackCase("Versioning", "Notifications", "Keyspace events: del for a marker, set on promotion, nothing for a noncurrent delete", async (stack, ct) =>
                    {
                        string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                        ObjectWriteResponse v1 = await WriteAsync(stack, container, "k", "one", ct);
                        ObjectWriteResponse v2 = await WriteAsync(stack, container, "k", "two", ct);
                        ObjectWriteResponse v3 = await WriteAsync(stack, container, "k", "three", ct);
                        using (ObjectEventSubscription sub = stack.Events.Subscribe(new ObjectEventFilter()))
                        {
                            ObjectDeleteResult marker = await stack.Deletes.DeleteWithResultAsync(container, "k", ct);
                            List<ObjectEvent> afterMarker = Drain(sub);
                            Check.Equal(1, afterMarker.Count, "one event for the marker");
                            Check.True(afterMarker[0].EventType == ObjectEventTypeEnum.Deleted, "del for the marker");

                            await stack.Deletes.DeleteVersionAsync(container, "k", v1.VersionId, ct);
                            Check.Equal(0, Drain(sub).Count, "no event for a noncurrent delete");

                            await stack.Deletes.DeleteVersionAsync(container, "k", marker.DeleteMarkerVersionId!, ct);
                            List<ObjectEvent> promoted = Drain(sub);
                            Check.Equal(1, promoted.Count, "one event on promotion");
                            Check.True(promoted[0].EventType == ObjectEventTypeEnum.Written && promoted[0].Command == "set", "set on promotion");

                            await stack.Deletes.DeleteVersionAsync(container, "k", v3.VersionId, ct);
                            List<ObjectEvent> promotedAgain = Drain(sub);
                            Check.Equal(1, promotedAgain.Count, "one event when the current version is removed and v2 promoted");
                            Check.True(promotedAgain[0].EventType == ObjectEventTypeEnum.Written, "set again");

                            await stack.Deletes.DeleteVersionAsync(container, "k", v2.VersionId, ct);
                            List<ObjectEvent> gone = Drain(sub);
                            Check.Equal(1, gone.Count, "one event when the last version goes");
                            Check.True(gone[0].EventType == ObjectEventTypeEnum.Deleted, "del when nothing is left");
                        }
                    }),
                    DbTest.StackCase("Versioning", "RetentionNewer", "Retention: NewerNoncurrentVersions keeps the newest N noncurrent versions", async (stack, ct) =>
                    {
                        string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                        List<string> ids = new List<string>();
                        for (int i = 0; i < 5; i++) ids.Add((await WriteAsync(stack, container, "k", "v" + i, ct)).VersionId);
                        await WriteAsync(stack, container, "other", "x", ct);
                        await stack.Containers.SetRetentionAsync(container, new ContainerRetentionSettings { NewerNoncurrentVersions = 2 }, ct);
                        VersionRetentionService retention = new VersionRetentionService(stack.Db, stack.Deletes, stack.Settings);
                        Check.Equal(2L, await retention.RunContainerAsync((await RowAsync(stack, container, ct)).Id, ct), "two noncurrent versions removed");
                        Check.Equal(0L, await retention.RunContainerAsync((await RowAsync(stack, container, ct)).Id, ct), "a second pass removes nothing");
                        Check.True(await ReadVersionAsync(stack, container, "k", ids[0], ct) == null, "v0 removed");
                        Check.True(await ReadVersionAsync(stack, container, "k", ids[1], ct) == null, "v1 removed");
                        Check.Equal("v2", await ReadVersionAsync(stack, container, "k", ids[2], ct), "v2 kept");
                        Check.Equal("v3", await ReadVersionAsync(stack, container, "k", ids[3], ct), "v3 kept");
                        Check.Equal("v4", await ReadCurrentAsync(stack, container, "k", ct), "current kept");
                        Container row = await RowAsync(stack, container, ct);
                        Check.Equal(2L, row.NoncurrentVersionCount, "two noncurrent left");
                        Check.Equal(4L, row.NoncurrentBytes, "noncurrent bytes");
                        Check.Equal(2L, row.ObjectCount, "current objects untouched");
                    }),
                    DbTest.StackCase("Versioning", "RetentionDays", "Retention: expiration days from noncurrent time; both rules must agree", async (stack, ct) =>
                    {
                        string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                        List<string> ids = new List<string>();
                        for (int i = 0; i < 4; i++) ids.Add((await WriteAsync(stack, container, "k", "v" + i, ct)).VersionId);
                        DateTime now = DateTime.UtcNow;
                        DateTime clock = now;
                        VersionRetentionService retention = new VersionRetentionService(stack.Db, stack.Deletes, stack.Settings, null, () => clock);

                        await stack.Containers.SetRetentionAsync(container, new ContainerRetentionSettings { NoncurrentVersionExpirationDays = 1, NewerNoncurrentVersions = 1 }, ct);
                        Check.Equal(0L, await retention.RunContainerAsync((await RowAsync(stack, container, ct)).Id, ct), "nothing is a day old yet");
                        clock = now.AddDays(2);
                        Check.Equal(2L, await retention.RunContainerAsync((await RowAsync(stack, container, ct)).Id, ct), "old and beyond the newest one: two removed");
                        Check.Equal("v2", await ReadVersionAsync(stack, container, "k", ids[2], ct), "newest noncurrent kept");

                        await stack.Containers.SetRetentionAsync(container, new ContainerRetentionSettings { NoncurrentVersionExpirationDays = 3 }, ct);
                        Check.Equal(0L, await retention.RunContainerAsync((await RowAsync(stack, container, ct)).Id, ct), "not three days old");
                        clock = now.AddDays(4);
                        Check.Equal(1L, await retention.RunContainerAsync((await RowAsync(stack, container, ct)).Id, ct), "days alone remove the last noncurrent version");
                        Container row = await RowAsync(stack, container, ct);
                        Check.Equal(0L, row.NoncurrentVersionCount, "no noncurrent left");
                        Check.Equal("v3", await ReadCurrentAsync(stack, container, "k", ct), "current kept");
                    }),
                    DbTest.StackCase("Versioning", "RetentionMarkers", "Retention: ExpiredObjectDeleteMarkerCleanup removes markers that are the only version", async (stack, ct) =>
                    {
                        string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                        ObjectWriteResponse a = await WriteAsync(stack, container, "a", "one", ct);
                        await stack.Deletes.DeleteWithResultAsync(container, "a", ct);
                        await WriteAsync(stack, container, "b", "one", ct);
                        await stack.Deletes.DeleteWithResultAsync(container, "b", ct);
                        await stack.Deletes.DeleteWithResultAsync(container, "never", ct);
                        await stack.Deletes.DeleteVersionAsync(container, "a", a.VersionId, ct);
                        Check.Equal(3L, (await RowAsync(stack, container, ct)).DeleteMarkerCount, "three markers");

                        await stack.Containers.SetRetentionAsync(container, new ContainerRetentionSettings { ExpiredObjectDeleteMarkerCleanup = true }, ct);
                        VersionRetentionService retention = new VersionRetentionService(stack.Db, stack.Deletes, stack.Settings);
                        Check.Equal(2L, await retention.RunContainerAsync((await RowAsync(stack, container, ct)).Id, ct), "the markers of a and never go");
                        Container row = await RowAsync(stack, container, ct);
                        Check.Equal(1L, row.DeleteMarkerCount, "b keeps its marker (it has a noncurrent version)");
                        Check.Equal(1L, row.NoncurrentVersionCount, "b's version kept");
                        ObjectVersionEnumerationResult list = await stack.Db.Extents.EnumerateVersionsAsync(row.Id, new ObjectVersionEnumerationQuery(), ct);
                        Check.Equal(2, list.Versions.Count, "only b's marker and version remain");
                    }),
                    DbTest.StackCase("Versioning", "RetentionPass", "Retention: concurrent passes (leader-elected in Durable mode) apply every container's settings once", async (stack, ct) =>
                    {
                        string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                        for (int i = 0; i < 4; i++) await WriteAsync(stack, container, "k", "v" + i, ct);
                        await stack.Containers.SetRetentionAsync(container, new ContainerRetentionSettings { NewerNoncurrentVersions = 1 }, ct);
                        VersionRetentionService first = new VersionRetentionService(stack.Db, stack.Deletes, stack.Settings);
                        VersionRetentionService second = new VersionRetentionService(stack.Db, stack.Deletes, stack.Settings);
                        await Task.WhenAll(first.RunOnceAsync(ct), second.RunOnceAsync(ct));
                        await first.RunOnceAsync(ct);
                        Container row = await RowAsync(stack, container, ct);
                        Check.Equal(1L, row.NoncurrentVersionCount, "one noncurrent version kept");
                        Check.Equal("v3", await ReadCurrentAsync(stack, container, "k", ct), "current kept");
                    }),
                    DurableOnly(target, "BackupRoundTrip", "Backups: IncludeVersions captures and restores version chains, markers, versioning state, and retention", async (stack, ct) =>
                    {
                        BackupService backups = new BackupService(stack.Db, stack.Storage, stack.Settings, stack.Containers, stack.Deletes, stack.Cache, null, stack.Events, stack.NodeId);
                        string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                        await stack.Containers.SetRetentionAsync(container, new ContainerRetentionSettings { NewerNoncurrentVersions = 5 }, ct);
                        ObjectWriteResponse v1 = await WriteAsync(stack, container, "k", "one", ct);
                        ObjectWriteResponse v2 = await WriteAsync(stack, container, "k", "two", ct);
                        await stack.Deletes.DeleteWithResultAsync(container, "k", ct);
                        ObjectWriteResponse v3 = await WriteAsync(stack, container, "k", "three", ct);
                        ObjectWriteResponse g1 = await WriteAsync(stack, container, "gone", "g", ct);
                        await stack.Deletes.DeleteWithResultAsync(container, "gone", ct);

                        Backup all = await backups.CreateAsync(new BackupCreateRequest { Container = container, IncludeVersions = true }, ct);
                        Backup current = await backups.CreateAsync(new BackupCreateRequest { Container = container }, ct);
                        Check.Equal(6L, all.ObjectCount, "every version and marker captured");
                        Check.Equal(1L, current.ObjectCount, "only the current object by default");

                        await stack.Containers.DeleteAsync(container, true, ct);
                        BackupRestoreResult restored = await backups.RestoreAsync(all.Id, null, ct);
                        Check.Equal(0, restored.Failed, "nothing failed");
                        Container row = await RowAsync(stack, container, ct);
                        Check.True(row.VersioningState == ContainerVersioningStateEnum.Enabled, "versioning state restored");
                        Check.Equal(5, row.NewerNoncurrentVersions ?? 0, "retention restored");
                        Check.Equal("three", await ReadCurrentAsync(stack, container, "k", ct), "current version");
                        Check.Equal("one", await ReadVersionAsync(stack, container, "k", v1.VersionId, ct), "v1 keeps its version ID");
                        Check.Equal("two", await ReadVersionAsync(stack, container, "k", v2.VersionId, ct), "v2 keeps its version ID");
                        Check.Equal("three", await ReadVersionAsync(stack, container, "k", v3.VersionId, ct), "v3 keeps its version ID");
                        Check.True(await ReadCurrentAsync(stack, container, "gone", ct) == null, "gone stays deleted");
                        Check.Equal("g", await ReadVersionAsync(stack, container, "gone", g1.VersionId, ct), "gone's version kept");
                        ObjectVersionEnumerationResult list = await stack.Db.Extents.EnumerateVersionsAsync(row.Id, new ObjectVersionEnumerationQuery { Prefix = "k" }, ct);
                        Check.Equal(4, list.Versions.Count, "k: three versions and a marker");
                        Check.Equal(v3.VersionId, list.Versions[0].VersionId, "newest first");
                        Check.True(list.Versions[1].IsDeleteMarker, "then the marker");
                        Check.Equal(v2.VersionId, list.Versions[2].VersionId, "then v2");
                        Check.Equal(v1.VersionId, list.Versions[3].VersionId, "then v1");
                        Check.Equal(3L, row.NoncurrentVersionCount, "noncurrent counter");
                        Check.Equal(2L, row.DeleteMarkerCount, "marker counter");

                        string target = DbTest.NewContainerName();
                        BackupRestoreResult plain = await backups.RestoreAsync(current.Id, new BackupRestoreRequest { TargetContainer = target }, ct);
                        Check.Equal(1L, plain.ObjectsRestored, "one object");
                        Check.Equal("three", await ReadCurrentAsync(stack, target, "k", ct), "current version restored");
                        Check.Equal(0L, (await RowAsync(stack, target, ct)).NoncurrentVersionCount, "no history in an unversioned target");
                    }),
                    DurableOnly(target, "RehydrateVersions", "Rehydrate rebuilds noncurrent versions from extent files, in order", async (stack, ct) =>
                    {
                        string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                        ObjectWriteResponse v1 = await WriteAsync(stack, container, "k", "one", ct);
                        await Task.Delay(20, ct);
                        ObjectWriteResponse v2 = await WriteAsync(stack, container, "k", "two", ct);
                        await Task.Delay(20, ct);
                        ObjectWriteResponse v3 = await WriteAsync(stack, container, "k", "three", ct);
                        Container row = await RowAsync(stack, container, ct);

                        // Lose the noncurrent rows (and their counters), keep the current one.
                        await DurableTestHelper.ExecAsync(stack.Db, "DELETE FROM extents WHERE container_id = @p0 AND state = 'Noncurrent';", ct, row.Id);
                        await DurableTestHelper.ExecAsync(stack.Db, "UPDATE containers SET noncurrent_version_count = 0, noncurrent_bytes = 0 WHERE id = @p0;", ct, row.Id);
                        RehydrationReport report = await stack.Rehydration.RehydrateAsync(RehydrationModeEnum.Repair, ct);
                        Check.True(report.Success, "rehydration succeeded");
                        Check.Equal("three", await ReadCurrentAsync(stack, container, "k", ct), "current kept");
                        Check.Equal("one", await ReadVersionAsync(stack, container, "k", v1.VersionId, ct), "v1 rebuilt with its version ID");
                        Check.Equal("two", await ReadVersionAsync(stack, container, "k", v2.VersionId, ct), "v2 rebuilt with its version ID");
                        ObjectVersionEnumerationResult list = await stack.Db.Extents.EnumerateVersionsAsync(row.Id, new ObjectVersionEnumerationQuery(), ct);
                        Check.Equal(3, list.Versions.Count, "three versions");
                        Check.Equal(v3.VersionId, list.Versions[0].VersionId, "current newest");
                        Check.Equal(v2.VersionId, list.Versions[1].VersionId, "then v2");
                        Check.Equal(v1.VersionId, list.Versions[2].VersionId, "then v1");
                        row = await RowAsync(stack, container, ct);
                        Check.Equal(2L, row.NoncurrentVersionCount, "noncurrent counter rebuilt");
                        Check.Equal(1L, row.ObjectCount, "one current object");

                        // Lose every row of the key: the newest file becomes current again.
                        await DurableTestHelper.ExecAsync(stack.Db, "DELETE FROM extents WHERE container_id = @p0;", ct, row.Id);
                        await DurableTestHelper.ExecAsync(stack.Db, "UPDATE containers SET noncurrent_version_count = 0, noncurrent_bytes = 0 WHERE id = @p0;", ct, row.Id);
                        await stack.Rehydration.RehydrateAsync(RehydrationModeEnum.Repair, ct);
                        Check.Equal("three", await ReadCurrentAsync(stack, container, "k", ct), "newest file is current");
                        Check.Equal("one", await ReadVersionAsync(stack, container, "k", v1.VersionId, ct), "v1 rebuilt again");
                        row = await RowAsync(stack, container, ct);
                        Check.Equal(2L, row.NoncurrentVersionCount, "two noncurrent");
                        Check.Equal(1L, row.ObjectCount, "one current");
                    }),
                    MemoryOnly(target, "EvictionOrder", "Memory: noncurrent versions are evicted oldest first, before current keys", async (stack, ct) =>
                    {
                        MemoryStore store = stack.MemoryStore!;
                        string container = await NewContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct);
                        long before = store.Accountant.UsedBytes;
                        List<string> versions = new List<string>();
                        for (int i = 0; i < 6; i++)
                        {
                            ObjectWriteResponse w = await WriteAsync(stack, container, "a", Big(i), ct);
                            versions.Add(w.VersionId);
                        }
                        await WriteAsync(stack, container, "b", Big(9), ct);
                        Container row = await RowAsync(stack, container, ct);
                        Check.Equal(5L, row.NoncurrentVersionCount, "five noncurrent versions");
                        Check.True(store.Accountant.UsedBytes - before >= 7L * _BigBytes, "accounting includes noncurrent versions");

                        // noeviction: nothing is evicted, growth is refused.
                        store.ApplySettings(new MemoryStorageSettings { MaxMemoryBytes = 16L * 1024 * 1024, EvictionPolicy = "noeviction" });
                        Check.Equal(0, store.Evictor.EvictToLimit(), "noeviction evicts nothing");
                        Check.Equal(5L, (await RowAsync(stack, container, ct)).NoncurrentVersionCount, "versions kept under noeviction");

                        store.ApplySettings(new MemoryStorageSettings { MaxMemoryBytes = 16L * 1024 * 1024, EvictionPolicy = "allkeys-lru" });
                        await store.Evictor.BackgroundTask.WaitAsync(TimeSpan.FromSeconds(30), ct);
                        store.Evictor.EvictToLimit();
                        Check.True(store.Accountant.UsedBytes <= 16L * 1024 * 1024, "back under the limit");
                        row = await RowAsync(stack, container, ct);
                        long evicted = store.Statistics.EvictedKeys;
                        long kept = row.NoncurrentVersionCount;
                        store.ApplySettings(new MemoryStorageSettings { MaxMemoryBytes = 512L * 1024 * 1024, EvictionPolicy = "noeviction" });

                        // Seven 4 MiB values over a 16 MiB limit: the four oldest noncurrent versions go, no current key.
                        Check.Equal(4L, evicted, "four evictions");
                        Check.Equal(1L, kept, "the newest noncurrent version is kept");
                        Check.Equal(2L, row.ObjectCount, "current keys untouched");
                        Check.True(await ReadCurrentAsync(stack, container, "a", ct) == Big(5), "current a kept");
                        Check.True(await ReadCurrentAsync(stack, container, "b", ct) == Big(9), "current b kept");
                        for (int i = 0; i < 5; i++)
                        {
                            bool expected = i >= 5 - kept;
                            string? text = await ReadVersionAsync(stack, container, "a", versions[i], ct);
                            Check.Equal(expected, text != null, "version " + i + (expected ? " kept (newest kept)" : " evicted (oldest first)"));
                        }
                    })
                });
        }

        private static List<ObjectEvent> Drain(ObjectEventSubscription sub)
        {
            List<ObjectEvent> events = new List<ObjectEvent>();
            ObjectEvent? e;
            while (sub.Reader.TryRead(out e)) events.Add(e);
            return events;
        }

        private const long _BigBytes = 4L * 1024 * 1024;

        private static string Big(int n)
        {
            return n.ToString() + new string('x', (int)_BigBytes - 1);
        }

        private static TestCaseDescriptor DurableOnly(TestTargetEnum target, string caseId, string name, Func<ServiceStack, CancellationToken, Task> body)
        {
            if (target == TestTargetEnum.Memory || !PostgresTestFixture.IsAvailable())
                return new TestCaseDescriptor("Versioning", caseId, name, _ => Task.CompletedTask, skipReason: "Durable mode only (backups and rehydration)");
            return new TestCaseDescriptor("Versioning", caseId, name, ct => DurableTestHelper.WithFreshStackAsync((stack, root) => body(stack, ct), ct));
        }

        private static TestCaseDescriptor MemoryOnly(TestTargetEnum target, string caseId, string name, Func<ServiceStack, CancellationToken, Task> body)
        {
            if (target == TestTargetEnum.Memory) return DbTest.StackCase("Versioning", caseId, name, body);
            return new TestCaseDescriptor("Versioning", caseId, name, _ => Task.CompletedTask, skipReason: "Memory-mode eviction");
        }

        private static async Task<string> NewContainerAsync(ServiceStack stack, ContainerVersioningStateEnum state, CancellationToken ct)
        {
            string name = DbTest.NewContainerName();
            await stack.Containers.CreateAsync(new ContainerCreateRequest { Name = name }, ct).ConfigureAwait(false);
            if (state != ContainerVersioningStateEnum.Unversioned) await stack.Containers.SetVersioningAsync(name, state, ct).ConfigureAwait(false);
            return name;
        }

        private static async Task<Container> RowAsync(ServiceStack stack, string name, CancellationToken ct)
        {
            Container? row = await stack.Db.Containers.ReadByNameAsync(name, ct).ConfigureAwait(false);
            if (row == null) throw new InvalidOperationException("container " + name + " missing");
            return row;
        }

        private static MemoryStream Payload(string text)
        {
            return new MemoryStream(Encoding.UTF8.GetBytes(text));
        }

        private static Task<ObjectWriteResponse> WriteAsync(ServiceStack stack, string container, string key, string text, CancellationToken ct)
        {
            return stack.Writes.WriteAsync(container, key, Payload(text), "text/plain", null, null, null, false, ct);
        }

        private static async Task<string?> ReadCurrentAsync(ServiceStack stack, string container, string key, CancellationToken ct)
        {
            await using (ObjectReadHandle? handle = await stack.Reads.ReadAsync(container, key, null, null, ct).ConfigureAwait(false))
            {
                if (handle == null) return null;
                return await ReadTextAsync(handle, ct).ConfigureAwait(false);
            }
        }

        private static async Task<string?> ReadVersionAsync(ServiceStack stack, string container, string key, string versionId, CancellationToken ct)
        {
            await using (ObjectReadHandle? handle = await stack.Reads.ReadVersionAsync(container, key, versionId, null, null, ct).ConfigureAwait(false))
            {
                if (handle == null) return null;
                return await ReadTextAsync(handle, ct).ConfigureAwait(false);
            }
        }

        private static async Task<string> ReadTextAsync(ObjectReadHandle handle, CancellationToken ct)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                await handle.Payload.CopyToAsync(ms, ct).ConfigureAwait(false);
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        private static async Task CheckDeletedAsync(ServiceStack stack, string containerId, string key, int objectVersions, CancellationToken ct)
        {
            ObjectVersionEnumerationResult list = await stack.Db.Extents.EnumerateVersionsAsync(containerId, new ObjectVersionEnumerationQuery { Prefix = key, Delimiter = null }, ct).ConfigureAwait(false);
            List<ObjectVersion> mine = new List<ObjectVersion>();
            foreach (ObjectVersion v in list.Versions) if (v.Key == key) mine.Add(v);
            Check.True(mine.Count >= 1 && mine[0].IsDeleteMarker && mine[0].IsLatest, key + ": the latest version is a delete marker");
            int objects = 0;
            foreach (ObjectVersion v in mine) if (!v.IsDeleteMarker) objects++;
            Check.Equal(objectVersions, objects, key + ": object versions kept");
        }

        private static DataTypeContext Context(List<DataTypeContainer> dbs, int index)
        {
            DataTypeContext context = new DataTypeContext(dbs[index]);
            context.ReplyProtocol = ReplyProtocolEnum.Resp2;
            context.ContainerResolver = new ListedContainerResolver(dbs, true);
            return context;
        }

        private static IDataTypeEngine Engine(ServiceStack stack)
        {
            if (stack.Target == TestTargetEnum.Memory) return stack.DataTypes!;
            return stack.CreateEngine();
        }

        private static void DisposeEngine(ServiceStack stack, IDataTypeEngine engine)
        {
            if (stack.Target == TestTargetEnum.Memory) return;
            IDisposable? disposable = engine as IDisposable;
            disposable?.Dispose();
        }

        private static Task Expect(IDataTypeEngine engine, DataTypeContext context, string expected, CancellationToken ct, params string[] args)
        {
            return EngineScript.ExpectAsync(engine, context, expected, ct, args);
        }
    }
}
