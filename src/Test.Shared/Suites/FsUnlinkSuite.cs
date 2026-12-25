namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.KeySpace;
    using PepperX.Core.DataTypes.Strings;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// FILE_PROTOCOLS_PLAN.md FP3.11 (decision F26): unlink while open. Removing the last name of an object a client holds
    /// open removes the name at once on every protocol and records a deferred delete keyed by object ID; reads and writes
    /// through the handle keep working; the content is freed at the last close or when the holding controller's lease
    /// lapses. Runs on the Durable target and, retargeted, on Memory.
    /// </summary>
    public static class FsUnlinkSuite
    {
        #region Public-Members

        /// <summary>
        /// Suite identifier.
        /// </summary>
        public const string SuiteId = "FsUnlink";

        /// <summary>
        /// Cases that need two controllers on one database or read the database itself, skipped in Memory mode.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> MemorySkips = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "TwoNodes", "Memory mode has one controller per store" },
            { "HardLinkLastName", "Memory mode keeps one name per object, so it refuses hard links" }
        };

        #endregion

        #region Private-Members

        private const string _Label = "unlink-label";
        private const int _ReadAll = 1024;
        private const int _Page = 100;
        private static readonly TimeSpan _PastLease = TimeSpan.FromSeconds(1);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: SuiteId,
                displayName: "Unlink while open: deferred deletes keyed by object ID (FP3.11)",
                cases: new List<TestCaseDescriptor>
                {
                    DbTest.StackCase(SuiteId, "ReadWriteThroughHandle", "A removed open file vanishes from every name lookup at once; reads and writes through the handle keep working", async (stack, ct) =>
                    {
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                        await stack.Writes.WriteAsync(c, "d/f", new MemoryStream(Bytes("hello")), null, new List<string> { _Label }, null, null, false, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "d/other", "stays", ct).ConfigureAwait(false);
                        long oid = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "d/f", ct).ConfigureAwait(false);

                        FsOpenHandle handle = await stack.Handles.OpenAsync(oid, ct).ConfigureAwait(false);
                        Check.True(await stack.Handles.IsOpenAsync(cid, oid, ct).ConfigureAwait(false), "open");
                        await stack.Namespace.RemoveAsync(c, "d/f", ct).ConfigureAwait(false);

                        await NameGoneAsync(stack, c, "d/f", ct).ConfigureAwait(false);
                        Check.Equal("stays", await UnifiedStorageSuite.ReadAllAsync(stack, c, "d/other", ct).ConfigureAwait(false), "a sibling is untouched");
                        IReadOnlyList<FsDeferredDelete> pending = await stack.Handles.ListDeferredAsync(cid, 10, ct).ConfigureAwait(false);
                        Check.Equal(1, pending.Count, "one deferred delete");
                        Check.Equal(oid, pending[0].ObjectId, "keyed by object ID");
                        Check.Equal("d/f", pending[0].Key, "with the name it had");

                        Check.Equal("hello", Text((await stack.FileData.ReadAsync(oid, 0, _ReadAll, ct).ConfigureAwait(false)).Data), "read through the handle");
                        await stack.FileData.WriteAsync(oid, 5, Bytes(" world"), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                        Check.Equal("hello world", Text((await stack.FileData.ReadAsync(oid, 0, _ReadAll, ct).ConfigureAwait(false)).Data), "a write through the handle reads back");
                        Check.Equal(11L, await stack.FileData.GetSizeAsync(oid, ct).ConfigureAwait(false), "size follows the write");
                        await NameGoneAsync(stack, c, "d/f", ct).ConfigureAwait(false);

                        Check.True(await stack.Handles.CloseAsync(handle, ct).ConfigureAwait(false), "the last close frees the object");
                        Check.Equal(0, (await stack.Handles.ListDeferredAsync(cid, 10, ct).ConfigureAwait(false)).Count, "nothing pending");
                        await Check.ThrowsAsync<ObjectNotFoundException>(() => stack.FileData.ReadAsync(oid, 0, 1, ct), "the object ID reads nothing once freed");
                        Check.False(await stack.Handles.CloseAsync(handle, ct).ConfigureAwait(false), "a second close is harmless");
                    }),

                    DbTest.StackCase(SuiteId, "NameRecreated", "The name can be created again at once, as a new object independent of the open one", async (stack, ct) =>
                    {
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "f", "old", ct).ConfigureAwait(false);
                        long oid = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "f", ct).ConfigureAwait(false);
                        FsOpenHandle handle = await stack.Handles.OpenAsync(oid, ct).ConfigureAwait(false);

                        // An S3 or REST delete takes the same path as the namespace remove.
                        Check.True(await stack.Deletes.DeleteAsync(c, "f", ct).ConfigureAwait(false), "deleted");
                        await NameGoneAsync(stack, c, "f", ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "f", "new", ct).ConfigureAwait(false);
                        long recreated = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "f", ct).ConfigureAwait(false);
                        Check.True(recreated != oid, "a new object ID");

                        await stack.FileData.WriteAsync(oid, 0, Bytes("OLD!"), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                        Check.Equal("new", await UnifiedStorageSuite.ReadAllAsync(stack, c, "f", ct).ConfigureAwait(false), "a write through the old handle leaves the new file alone");
                        await UnifiedStorageSuite.WriteAsync(stack, c, "f", "newer", ct).ConfigureAwait(false);
                        Check.Equal("OLD!", Text((await stack.FileData.ReadAsync(oid, 0, _ReadAll, ct).ConfigureAwait(false)).Data), "and the new file's overwrite leaves the old one alone");

                        Check.True(await stack.Handles.CloseAsync(handle, ct).ConfigureAwait(false), "freed at close");
                        Check.Equal("newer", await UnifiedStorageSuite.ReadAllAsync(stack, c, "f", ct).ConfigureAwait(false), "the new file survives the old one's release");
                        await stack.Namespace.RemoveAsync(c, "f", ct).ConfigureAwait(false);
                        Check.True(await stack.Reads.ReadMetadataAsync(c, "f", ct).ConfigureAwait(false) == null, "a remove with nothing open is immediate");
                        Check.Equal(0, (await stack.Handles.ListDeferredAsync(cid, 10, ct).ConfigureAwait(false)).Count, "and defers nothing");
                    }),

                    DbTest.StackCase(SuiteId, "LastCloseReclaims", "With two handles the first close keeps the content; the last close reclaims its extents", async (stack, ct) =>
                    {
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteRangeAsync(stack, c, "p", 0, "one", null, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteRangeAsync(stack, c, "p", 3, "two", null, ct).ConfigureAwait(false);
                        long oid = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "p", ct).ConfigureAwait(false);
                        FsOpenHandle first = await stack.Handles.OpenAsync(oid, ct).ConfigureAwait(false);
                        FsOpenHandle second = await stack.Handles.OpenAsync(oid, ct).ConfigureAwait(false);
                        await stack.Namespace.RemoveAsync(c, "p", ct).ConfigureAwait(false);

                        Check.False(await stack.Handles.CloseAsync(first, ct).ConfigureAwait(false), "the first close frees nothing");
                        Check.Equal("onetwo", Text((await stack.FileData.ReadAsync(oid, 0, _ReadAll, ct).ConfigureAwait(false)).Data), "the second handle still reads");
                        await stack.Handles.ReapAsync(ct).ConfigureAwait(false);
                        Check.Equal(1, (await stack.Handles.ListDeferredAsync(cid, 10, ct).ConfigureAwait(false)).Count, "a reaper pass leaves a held object");
                        Check.True(await stack.Handles.CloseAsync(second, ct).ConfigureAwait(false), "the last close frees it");

                        if (stack.Target == TestTargetEnum.Durable)
                        {
                            Check.True(await TestWait.UntilAsync(async () =>
                            {
                                await stack.Janitor.RunOnceAsync(ct).ConfigureAwait(false);
                                return await CountAsync(stack, "SELECT count(*) FROM extents WHERE container_id = @p0;", ct, cid).ConfigureAwait(false) == 0;
                            }, ct).ConfigureAwait(false), "the object's extents and its data extents are reclaimed");
                            Check.Equal(0L, await CountAsync(stack, "SELECT count(*) FROM fs_deferred_deletes WHERE container_id = @p0;", ct, cid).ConfigureAwait(false), "no deferred row");
                            Check.Equal(0L, await CountAsync(stack, "SELECT count(*) FROM fs_opens WHERE container_id = @p0;", ct, cid).ConfigureAwait(false), "no open row");
                        }
                        else
                        {
                            FsDeferredDeleteStatistics stats = await stack.Handles.GetStatisticsAsync(ct).ConfigureAwait(false);
                            Check.Equal(0L, stats.Pending, "nothing pending");
                            Check.Equal(0L, stats.Handles, "no handles");
                        }
                    }),

                    DbTest.StackCase(SuiteId, "LeaseLapseFrees", "When the controller holding the handle loses its lease, the object is freed", async (stack, ct) =>
                    {
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "f", "held", ct).ConfigureAwait(false);
                        long oid = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "f", ct).ConfigureAwait(false);

                        // A controller of its own whose clock the case moves: no other service renews its lease.
                        ManualTimeProvider clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
                        using (FsHandleService lapsing = new FsHandleService(stack.Db, stack.Deletes, stack.Settings, "lapse-" + Guid.NewGuid().ToString("N"), null, clock))
                        {
                            await lapsing.OpenAsync(oid, ct).ConfigureAwait(false);
                            await stack.Namespace.RemoveAsync(c, "f", ct).ConfigureAwait(false);
                            await NameGoneAsync(stack, c, "f", ct).ConfigureAwait(false);
                            Check.False(await lapsing.ReapObjectAsync(cid, oid, ct).ConfigureAwait(false), "held while the lease lasts");
                            Check.True(await lapsing.IsOpenAsync(cid, oid, ct).ConfigureAwait(false), "open");

                            clock.Advance(lapsing.Lease + _PastLease);
                            Check.False(await lapsing.IsOpenAsync(cid, oid, ct).ConfigureAwait(false), "a handle of a lapsed lease does not hold");
                            Check.True(await lapsing.ReapObjectAsync(cid, oid, ct).ConfigureAwait(false), "freed once the lease lapsed");
                            Check.Equal(0, (await stack.Handles.ListDeferredAsync(cid, 10, ct).ConfigureAwait(false)).Count, "nothing pending");
                            await Check.ThrowsAsync<ObjectNotFoundException>(() => stack.FileData.ReadAsync(oid, 0, 1, ct), "the object is gone");
                        }
                    }),

                    DurableNodePair.Case(SuiteId, "TwoNodes", "Node A holds the open, node B unlinks: the name goes at once and A's handle keeps the content until A closes", async (pair, ct) =>
                    {
                        string c = pair.Container.Name;
                        string cid = pair.Container.Id;
                        await UnifiedStorageSuite.WriteAsync(pair.Stack1, c, "shared", "node data", ct).ConfigureAwait(false);
                        long oid = await UnifiedStorageSuite.ObjectIdAsync(pair.Stack1, cid, "shared", ct).ConfigureAwait(false);

                        FsOpenHandle handle = await pair.Stack1.Handles.OpenAsync(oid, ct).ConfigureAwait(false);
                        Check.True(await pair.Stack2.Handles.IsOpenAsync(cid, oid, ct).ConfigureAwait(false), "node B sees node A's open");
                        await pair.Stack2.Namespace.RemoveAsync(c, "shared", ct).ConfigureAwait(false);
                        await NameGoneAsync(pair.Stack1, c, "shared", ct).ConfigureAwait(false);
                        await NameGoneAsync(pair.Stack2, c, "shared", ct).ConfigureAwait(false);

                        await pair.Stack2.Handles.ReapAsync(ct).ConfigureAwait(false);
                        Check.Equal(1, (await pair.Stack2.Handles.ListDeferredAsync(cid, 10, ct).ConfigureAwait(false)).Count, "node B's reaper leaves node A's held object");
                        await pair.Stack1.FileData.WriteAsync(oid, 0, Bytes("NODE"), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                        Check.Equal("NODE data", Text((await pair.Stack1.FileData.ReadAsync(oid, 0, _ReadAll, ct).ConfigureAwait(false)).Data), "node A reads and writes through its handle");
                        await UnifiedStorageSuite.WriteAsync(pair.Stack2, c, "shared", "recreated on B", ct).ConfigureAwait(false);
                        Check.Equal("recreated on B", await UnifiedStorageSuite.ReadAllAsync(pair.Stack1, c, "shared", ct).ConfigureAwait(false), "node B re-creates the name");

                        Check.True(await pair.Stack1.Handles.CloseAsync(handle, ct).ConfigureAwait(false), "node A's close frees it");
                        Check.Equal(0, (await pair.Stack2.Handles.ListDeferredAsync(cid, 10, ct).ConfigureAwait(false)).Count, "nothing pending");
                        Check.Equal("recreated on B", await UnifiedStorageSuite.ReadAllAsync(pair.Stack2, c, "shared", ct).ConfigureAwait(false), "the new file stays");
                    }),

                    DbTest.StackCase(SuiteId, "RenameOverOpenTarget", "A rename over an open file defers the replaced object; its handle keeps the old content", async (stack, ct) =>
                    {
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "target", "old target", ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "source", "new content", ct).ConfigureAwait(false);
                        long target = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "target", ct).ConfigureAwait(false);
                        long source = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "source", ct).ConfigureAwait(false);
                        FsOpenHandle handle = await stack.Handles.OpenAsync(target, ct).ConfigureAwait(false);

                        await stack.Namespace.RenameAsync(c, "source", "target", true, ct).ConfigureAwait(false);
                        Check.Equal("new content", await UnifiedStorageSuite.ReadAllAsync(stack, c, "target", ct).ConfigureAwait(false), "the name has the renamed file");
                        Check.Equal(source, await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "target", ct).ConfigureAwait(false), "with the renamed file's object ID");
                        Check.True(await stack.Reads.ReadMetadataAsync(c, "source", ct).ConfigureAwait(false) == null, "the source name is gone");
                        IReadOnlyList<FsDeferredDelete> pending = await stack.Handles.ListDeferredAsync(cid, 10, ct).ConfigureAwait(false);
                        Check.Equal(1, pending.Count, "the replaced object is deferred");
                        Check.Equal(target, pending[0].ObjectId, "the replaced object");
                        Check.Equal("old target", Text((await stack.FileData.ReadAsync(target, 0, _ReadAll, ct).ConfigureAwait(false)).Data), "its handle reads the old content");

                        Check.True(await stack.Handles.CloseAsync(handle, ct).ConfigureAwait(false), "freed at close");
                        Check.Equal("new content", await UnifiedStorageSuite.ReadAllAsync(stack, c, "target", ct).ConfigureAwait(false), "the renamed file stays");
                    }),

                    DbTest.StackCase(SuiteId, "HardLinkLastName", "Removing one of two names of an open file defers nothing; removing the last name does", async (stack, ct) =>
                    {
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "a", "linked", ct).ConfigureAwait(false);
                        await stack.Namespace.LinkAsync(c, "a", "b", ct).ConfigureAwait(false);
                        long oid = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "a", ct).ConfigureAwait(false);
                        FsOpenHandle handle = await stack.Handles.OpenAsync(oid, ct).ConfigureAwait(false);

                        await stack.Namespace.RemoveAsync(c, "a", ct).ConfigureAwait(false);
                        Check.True(await stack.Namespace.LookupAsync(c, "a", ct).ConfigureAwait(false) == null, "the removed name is gone");
                        Check.True(await stack.Namespace.LookupAsync(c, "b", ct).ConfigureAwait(false) != null, "the other name stays");
                        Check.Equal(0, (await stack.Handles.ListDeferredAsync(cid, 10, ct).ConfigureAwait(false)).Count, "nothing deferred while a name remains");

                        await stack.Namespace.RemoveAsync(c, "b", ct).ConfigureAwait(false);
                        Check.True(await stack.Namespace.LookupAsync(c, "b", ct).ConfigureAwait(false) == null, "the last name is gone");
                        Check.Equal(1, (await stack.Handles.ListDeferredAsync(cid, 10, ct).ConfigureAwait(false)).Count, "the last name's removal defers");
                        Check.Equal("linked", Text((await stack.FileData.ReadAsync(oid, 0, _ReadAll, ct).ConfigureAwait(false)).Data), "the handle reads");
                        Check.True(await stack.Handles.CloseAsync(handle, ct).ConfigureAwait(false), "freed at close");
                    }),

                    DbTest.StackCase(SuiteId, "DeferIfOpen", "pepperx_fs_defer_if_open removes the names of an open object and records it; a closed object is left alone", async (stack, ct) =>
                    {
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "open", "o", ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "closed", "c", ct).ConfigureAwait(false);
                        long open = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "open", ct).ConfigureAwait(false);
                        long closed = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "closed", ct).ConfigureAwait(false);
                        FsOpenHandle handle = await stack.Handles.OpenAsync(open, ct).ConfigureAwait(false);

                        if (stack.Target == TestTargetEnum.Durable)
                        {
                            const string sql = "SELECT pepperx_fs_defer_if_open(@p0::varchar, @p1::bigint);";
                            Check.Equal(false, await DurableTestHelper.ScalarAsync(stack.Db, sql, ct, cid, closed).ConfigureAwait(false), "a closed object: false");
                            Check.Equal(1L, await CountAsync(stack, "SELECT count(*) FROM entries WHERE container_id = @p0 AND object_id = @p1;", ct, cid, closed).ConfigureAwait(false), "its name stays");
                            Check.Equal(true, await DurableTestHelper.ScalarAsync(stack.Db, sql, ct, cid, open).ConfigureAwait(false), "an open object: true");
                            Check.Equal(0L, await CountAsync(stack, "SELECT count(*) FROM entries WHERE container_id = @p0 AND object_id = @p1;", ct, cid, open).ConfigureAwait(false), "its name is gone");
                            Check.Equal(1L, await CountAsync(stack, "SELECT count(*) FROM fs_deferred_deletes WHERE container_id = @p0 AND object_id = @p1;", ct, cid, open).ConfigureAwait(false), "recorded");
                            Check.Equal(true, await DurableTestHelper.ScalarAsync(stack.Db, sql, ct, cid, open).ConfigureAwait(false), "an object already unlinked: true");
                        }
                        else
                        {
                            Check.False(await stack.Db.DeferredDeletes!.DeferIfOpenAsync(cid, closed, ct).ConfigureAwait(false), "a closed object: false");
                            Check.True(await stack.Db.DeferredDeletes!.DeferIfOpenAsync(cid, open, ct).ConfigureAwait(false), "an open object: true");
                        }
                        Check.Equal("c", await UnifiedStorageSuite.ReadAllAsync(stack, c, "closed", ct).ConfigureAwait(false), "the closed object reads by name");
                        await NameGoneAsync(stack, c, "open", ct).ConfigureAwait(false);
                        Check.Equal("o", Text((await stack.FileData.ReadAsync(open, 0, _ReadAll, ct).ConfigureAwait(false)).Data), "the open object reads by ID");
                        Check.True(await stack.Handles.CloseAsync(handle, ct).ConfigureAwait(false), "freed at close");
                    }),

                    DbTest.StackCase(SuiteId, "VersionedNotDeferred", "In a versioned container a delete is the ordinary versioned delete: history keeps the content and nothing is deferred", async (stack, ct) =>
                    {
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                        await stack.Containers.SetVersioningAsync(c, ContainerVersioningStateEnum.Enabled, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "v", "kept in history", ct).ConfigureAwait(false);
                        long oid = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "v", ct).ConfigureAwait(false);
                        FsOpenHandle handle = await stack.Handles.OpenAsync(oid, ct).ConfigureAwait(false);

                        Check.True(await stack.Deletes.DeleteAsync(c, "v", ct).ConfigureAwait(false), "deleted");
                        Check.True(await stack.Reads.ReadMetadataAsync(c, "v", ct).ConfigureAwait(false) == null, "the name is gone");
                        Check.Equal(0, (await stack.Handles.ListDeferredAsync(cid, 10, ct).ConfigureAwait(false)).Count, "nothing deferred");
                        await Check.ThrowsAsync<ObjectNotFoundException>(() => stack.FileData.ReadAsync(oid, 0, 1, ct), "the handle's object ID no longer reads");
                        Check.False(await stack.Handles.CloseAsync(handle, ct).ConfigureAwait(false), "closing frees nothing");
                    }),

                    DbTest.StackCase(SuiteId, "ContainerDeleteFrees", "Deleting the container frees its unlinked objects even while handles remain", async (stack, ct) =>
                    {
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "f", "doomed", ct).ConfigureAwait(false);
                        long oid = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "f", ct).ConfigureAwait(false);
                        FsOpenHandle handle = await stack.Handles.OpenAsync(oid, ct).ConfigureAwait(false);
                        await stack.Namespace.RemoveAsync(c, "f", ct).ConfigureAwait(false);
                        Check.Equal(1, (await stack.Handles.ListDeferredAsync(cid, 10, ct).ConfigureAwait(false)).Count, "deferred");

                        await stack.Containers.DeleteAsync(c, true, ct).ConfigureAwait(false);
                        Check.Equal(0, (await stack.Handles.ListDeferredAsync(cid, 10, ct).ConfigureAwait(false)).Count, "freed with the container");
                        await Check.ThrowsAsync<ObjectNotFoundException>(() => stack.FileData.ReadAsync(oid, 0, 1, ct), "the object is gone");
                        Check.False(await stack.Handles.CloseAsync(handle, ct).ConfigureAwait(false), "a later close is harmless");
                        if (stack.Target == TestTargetEnum.Durable)
                        {
                            Check.Equal(0L, await CountAsync(stack, "SELECT count(*) FROM fs_opens WHERE container_id = @p0;", ct, cid).ConfigureAwait(false), "no open row");
                        }
                    })
                });
        }

        #endregion

        #region Private-Methods

        // The name answers nothing on any path: by key, the namespace, listings, label search, and RESP.
        private static async Task NameGoneAsync(ServiceStack stack, string container, string key, CancellationToken ct)
        {
            Check.True(await stack.Reads.ReadMetadataAsync(container, key, ct).ConfigureAwait(false) == null, "no metadata by key: " + key);
            Check.True(await stack.Namespace.LookupAsync(container, key, ct).ConfigureAwait(false) == null, "no namespace entry: " + key);

            int slash = key.LastIndexOf('/');
            string folder = slash < 0 ? String.Empty : key.Substring(0, slash);
            string leaf = slash < 0 ? key : key.Substring(slash + 1);
            if (folder.Length == 0 || await stack.Namespace.LookupAsync(container, folder, ct).ConfigureAwait(false) != null)
            {
                EnumerationResult<FsEntry> dir = await stack.Namespace.ReadDirectoryAsync(container, folder, null, _Page, ct).ConfigureAwait(false);
                foreach (FsEntry entry in dir.Objects) Check.True(entry.Name != leaf, "not in its folder: " + key);
            }

            EnumerationResult<ObjectMetadata> listed = await stack.Search.EnumerateContainerAsync(container, new EnumerationQuery { MaxResults = _Page, Ordering = EnumerationOrderEnum.KeyAscending }, ct).ConfigureAwait(false);
            foreach (ObjectMetadata m in listed.Objects) Check.True(m.Key != key, "not listed: " + key);
            EnumerationResult<ObjectMetadata> labeled = await stack.Search.EnumerateContainerAsync(container, new EnumerationQuery { MaxResults = _Page, Labels = new List<string> { _Label } }, ct).ConfigureAwait(false);
            foreach (ObjectMetadata m in labeled.Objects) Check.True(m.Key != key, "not found by label: " + key);

            IDataTypeEngine engine = stack.DataTypes ?? stack.CreateEngine();
            Container row = (await stack.Db.Containers.ReadByNameAsync(container, ct).ConfigureAwait(false))!;
            DataTypeContext context = new DataTypeContext(new DataTypeContainer(row.Id, row.Name, row.RespDatabaseIndex));
            CountResult exists = await engine.KeyExistsAsync(context, new KeysRequest { Keys = new List<string> { key } }, ct).ConfigureAwait(false);
            Check.Equal(0L, exists.Count, "RESP EXISTS: " + key);
            StringValueResult got = await engine.StringGetAsync(context, new KeyRequest { Key = key }, ct).ConfigureAwait(false);
            Check.True(got.Value == null, "RESP GET: " + key);
            ulong cursor = 0;
            do
            {
                KeyScanResult page = await engine.KeyScanAsync(context, new KeyScanRequest { Cursor = cursor, Count = _Page }, ct).ConfigureAwait(false);
                foreach (string k in page.Keys) Check.True(k != key, "not in SCAN: " + key);
                cursor = page.NextCursor;
            }
            while (cursor != 0);
            KeyRandomResult random = await engine.KeyRandomAsync(context, new EmptyRequest(), ct).ConfigureAwait(false);
            Check.True(random.Key != key, "not from RANDOMKEY: " + key);
        }

        private static async Task<long> CountAsync(ServiceStack stack, string sql, CancellationToken ct, params object[] args)
        {
            object? value = await DurableTestHelper.ScalarAsync(stack.Db, sql, ct, args).ConfigureAwait(false);
            return Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);
        }

        private static byte[] Bytes(string text)
        {
            return Encoding.UTF8.GetBytes(text);
        }

        private static string Text(byte[] data)
        {
            return Encoding.UTF8.GetString(data);
        }

        #endregion
    }
}
