namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.KeySpace;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
    using PepperX.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// T-MFILE: what a Memory-mode node does with files (archive/FILE_PROTOCOLS_PLAN.md FP19.2): the accounted size follows the content held,
    /// eviction leaves files in use alone, and names, folders, and content hold together under concurrent use.
    /// </summary>
    public static class MemoryFileSuite
    {
        #region Public-Members

        /// <summary>
        /// Suite identifier.
        /// </summary>
        public const string SuiteId = "MemoryFiles";

        #endregion

        #region Private-Members

        private const int _KiB = 1024;
        private const int _MiB = 1024 * 1024;

        // The stated margin (docs/MEMORY_MODE.md, "Files"): what a file may count beyond the content held for it.
        private const long _PerName = 1024;
        private const long _PerPiece = 160;
        private const long _PerSegment = 24;
        private const double _HeapMargin = 0.1;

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
                displayName: "Files in Memory mode: accounting, eviction, and concurrent use (FP19.2)",
                cases: new List<TestCaseDescriptor>
                {
                    Case("T-MFILE-01", "The accounted size follows the content held through every file operation, and returns to where it started", AccountingAsync),
                    Case("T-MFILE-02", "The accounted size of files matches the memory the process uses for them", HeapAsync),
                    Case("T-MFILE-03", "Buffered writes, file state, and implicit folders count, and stop counting", BuffersAndStateAsync),
                    Case("T-MFILE-04", "Eviction leaves an open, locked, or partly written file and every folder alone, and takes the rest", EvictionAsync),
                    Case("T-MFILE-05", "Evicting one name of a hard-linked file leaves the object under the others, with the right link count", EvictLinkAsync),
                    Case("T-MFILE-06", "A write that does not fit is refused before it is taken, and buffered writes stay", RefusedWriteAsync),
                    Case("T-MFILE-07", "A name being overwritten is seen by every lookup, listing, and link count", OverwriteRaceAsync),
                    Case("T-MFILE-08", "Mixed file operations at once leave names, content, and the accounts whole", StressAsync),
                    Case("T-MFILE-09", "On a full node a RENAME onto a key uses the room it frees, and one that needs more is refused and leaves both keys (hard-linked, versioned)", RefusedRenameAsync),
                    Case("T-MFILE-10", "A delete that waits while its file gets another name takes only the name, and nothing stays charged", DeleteLinkRaceAsync),
                    Case("T-MFILE-11", "A rename to a longer or shorter path charges what the path takes, and nothing stays charged", RenameLengthAsync)
                });
        }

        #endregion

        #region Private-Methods

        private static async Task AccountingAsync(CancellationToken ct)
        {
            using (ServiceStack stack = await ServiceStack.CreateMemoryAsync(null, null, ct).ConfigureAwait(false))
            {
                MemoryStore store = stack.MemoryStore!;
                long empty = store.Accountant.UsedBytes;
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                long start = store.Accountant.UsedBytes;
                Random random = new Random(19);

                // Create: inline, one payload, and one written over an object protocol.
                long small = (await stack.Namespace.CreateAsync(c, "small", new FsCreateRequest(), ct).ConfigureAwait(false)).ObjectId;
                await stack.FileData.WriteAsync(small, 0, Data(random, 900), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                await stack.Namespace.CreateAsync(c, "dir", new FsCreateRequest { Kind = FsEntryKindEnum.Directory }, ct).ConfigureAwait(false);
                await stack.Writes.WriteAsync(c, "dir/object", new MemoryStream(Data(random, 3 * _MiB)), null, null, null, null, false, ct).ConfigureAwait(false);
                long obj = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "dir/object", ct).ConfigureAwait(false);
                await FollowsAsync(stack, cid, "create", ct).ConfigureAwait(false);

                // Sparse: three small islands in a gigabyte of nothing.
                long sparse = (await stack.Namespace.CreateAsync(c, "sparse", new FsCreateRequest(), ct).ConfigureAwait(false)).ObjectId;
                long before = store.Accountant.UsedBytes;
                await stack.FileData.WriteAsync(sparse, 0, Data(random, 10 * _KiB), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                await stack.FileData.WriteAsync(sparse, 500L * _MiB, Data(random, 10 * _KiB), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                await stack.FileData.WriteAsync(sparse, 1000L * _MiB, Data(random, 10 * _KiB), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                Check.True(store.Accountant.UsedBytes - before < 64 * _KiB, "a sparse file counts what it holds: " + (store.Accountant.UsedBytes - before));
                await FollowsAsync(stack, cid, "a sparse write", ct).ConfigureAwait(false);

                // Random writes into the object: its first payload stays whole in memory for as long as one byte of it is used.
                for (int i = 0; i < 200; i++)
                {
                    await stack.FileData.WriteAsync(obj, random.Next(4 * _MiB), Data(random, 1 + random.Next(40 * _KiB)), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                    if (i % 20 == 0) await FollowsAsync(stack, cid, "random write " + i, ct).ConfigureAwait(false);
                }

                // Truncate, up and down, and punch a hole.
                await stack.FileData.SetSizeAsync(obj, 100 * _KiB, ct).ConfigureAwait(false);
                await FollowsAsync(stack, cid, "truncate", ct).ConfigureAwait(false);
                await stack.FileData.SetSizeAsync(obj, 50L * _MiB, ct).ConfigureAwait(false);
                await stack.FileData.DeallocateAsync(obj, 0, 50 * _KiB, ct).ConfigureAwait(false);
                await FollowsAsync(stack, cid, "extend and deallocate", ct).ConfigureAwait(false);

                // Rename of a folder, an implicit one under it included: the bytes change with the length of the names and nothing else.
                for (int i = 0; i < 20; i++) await UnifiedStorageSuite.WriteAsync(stack, c, "dir/sub/f" + i, new string('x', 5000), ct).ConfigureAwait(false);
                long folder = (await stack.Namespace.LookupAsync(c, "dir/sub", ct).ConfigureAwait(false))!.ObjectId;
                before = store.Accountant.UsedBytes;
                await stack.Namespace.RenameAsync(c, "dir", "die", false, ct).ConfigureAwait(false);
                Check.Equal(before, store.Accountant.UsedBytes, "a rename to a name as long");
                Check.Equal(folder, (await stack.Namespace.LookupAsync(c, "die/sub", ct).ConfigureAwait(false))!.ObjectId, "the implicit folder moved with it");
                await stack.Namespace.RenameAsync(c, "die", "dir", false, ct).ConfigureAwait(false);

                // A hard link costs a name, not the content; an overwrite through one name frees the old content once.
                before = store.Accountant.UsedBytes;
                await stack.Namespace.LinkAsync(c, "dir/sub/f0", "linked", ct).ConfigureAwait(false);
                Check.True(store.Accountant.UsedBytes - before < _PerName, "a link counts a name: " + (store.Accountant.UsedBytes - before));
                await stack.Namespace.LinkAsync(c, "dir/object", "linked-object", ct).ConfigureAwait(false);
                await FollowsAsync(stack, cid, "hard links", ct).ConfigureAwait(false);
                await UnifiedStorageSuite.WriteAsync(stack, c, "linked", new string('y', 70000), ct).ConfigureAwait(false);
                await stack.FileData.WriteAsync(obj, 0, Data(random, 200 * _KiB), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                await FollowsAsync(stack, cid, "writes through linked names", ct).ConfigureAwait(false);
                await stack.Namespace.RemoveAsync(c, "linked", ct).ConfigureAwait(false);
                await FollowsAsync(stack, cid, "a link removed", ct).ConfigureAwait(false);

                // RESP renames and copies of a file in pieces.
                DataTypeContext context = new DataTypeContext(new DataTypeContainer(cid, c, null));
                await stack.DataTypes!.KeyRenameAsync(context, new KeyRenameRequest { Source = "sparse", Destination = "sparse2" }, ct).ConfigureAwait(false);
                await FollowsAsync(stack, cid, "a RESP rename", ct).ConfigureAwait(false);

                // Unlink while open: the content counts until the last close, writes after the unlink included.
                FsOpenHandle handle = await stack.Handles.OpenAsync(obj, ct).ConfigureAwait(false);
                await stack.Namespace.RemoveAsync(c, "linked-object", ct).ConfigureAwait(false);
                before = store.Accountant.UsedBytes;
                await stack.Namespace.RemoveAsync(c, "dir/object", ct).ConfigureAwait(false);
                Check.True(store.Accountant.UsedBytes > before - _PerName, "the removed open file still counts");
                await FollowsAsync(stack, cid, "unlink while open", ct, obj).ConfigureAwait(false);
                await stack.FileData.WriteAsync(obj, 10L * _MiB, Data(random, _MiB), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                Check.True(store.Accountant.UsedBytes >= before + _MiB - _PerName, "so does what is written to it then");
                await FollowsAsync(stack, cid, "a write to an unlinked file", ct, obj).ConfigureAwait(false);
                await stack.Handles.CloseAsync(handle, ct).ConfigureAwait(false);
                await FollowsAsync(stack, cid, "the last close", ct).ConfigureAwait(false);

                // Expiry.
                await stack.Writes.WriteAsync(c, "short", new MemoryStream(Data(random, _MiB)), null, null, null, null, false, ct, expiry: ObjectExpiry.At(DateTime.UtcNow.AddMilliseconds(50))).ConfigureAwait(false);
                await Task.Delay(80, ct).ConfigureAwait(false);
                Check.True(await stack.Namespace.LookupAsync(c, "short", ct).ConfigureAwait(false) == null, "expired");
                await stack.Reads.ReadMetadataAsync(c, "short", ct).ConfigureAwait(false);
                await FollowsAsync(stack, cid, "expiry", ct).ConfigureAwait(false);

                // Remove everything: back to the start, to the byte.
                foreach (string key in await stack.Db.Namespace!.KeysUnderAsync(cid, String.Empty, null, Int32.MaxValue, ct).ConfigureAwait(false))
                    await stack.Deletes.DeleteAsync(c, key, ct).ConfigureAwait(false);
                await SettleAsync(store, start, "every key deleted", ct).ConfigureAwait(false);

                // Container delete with files, links, pieces, implicit folders, and an open unlinked file in it.
                for (int i = 0; i < 10; i++) await UnifiedStorageSuite.WriteAsync(stack, c, "a/b/f" + i, new string('z', 9000 * (i + 1)), ct).ConfigureAwait(false);
                await stack.Namespace.LookupAsync(c, "a/b", ct).ConfigureAwait(false);
                await stack.Namespace.LinkAsync(c, "a/b/f9", "l", ct).ConfigureAwait(false);
                long pieces = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "a/b/f9", ct).ConfigureAwait(false);
                await stack.FileData.WriteAsync(pieces, 200 * _KiB, Data(random, 100 * _KiB), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                long gone = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "a/b/f8", ct).ConfigureAwait(false);
                await stack.Handles.OpenAsync(gone, ct).ConfigureAwait(false);
                await stack.Namespace.RemoveAsync(c, "a/b/f8", ct).ConfigureAwait(false);
                await FollowsAsync(stack, cid, "before the container delete", ct, gone).ConfigureAwait(false);
                await stack.Containers.DeleteAsync(c, true, ct).ConfigureAwait(false);
                await SettleAsync(store, empty, "the container deleted", ct).ConfigureAwait(false);
            }
        }

        // The accounts against the garbage collector's view, for files large enough that the rest of the process does not matter.
        private static async Task HeapAsync(CancellationToken ct)
        {
            using (ServiceStack stack = await ServiceStack.CreateMemoryAsync(MemoryTestHelper.NewStore(512L * _MiB, "noeviction"), null, ct).ConfigureAwait(false))
            {
                MemoryStore store = stack.MemoryStore!;
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                Random random = new Random(20);
                long heap = Heap();
                long used = store.Accountant.UsedBytes;
                for (int i = 0; i < 12; i++) await stack.Writes.WriteAsync(c, "f" + i, new MemoryStream(Data(random, 8 * _MiB)), null, null, null, null, false, ct).ConfigureAwait(false);
                await NearAsync(stack, heap, used, "whole files", ct).ConfigureAwait(false);

                // Keep one small piece of each payload, and overwrite the middle of the files.
                for (int i = 0; i < 12; i++)
                {
                    long id = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "f" + i, ct).ConfigureAwait(false);
                    await stack.FileData.WriteAsync(id, 64 * _KiB, Data(random, 4 * _MiB), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                    await stack.Namespace.LinkAsync(c, "f" + i, "l" + i, ct).ConfigureAwait(false);
                }
                await NearAsync(stack, heap, used, "files in pieces, with links", ct).ConfigureAwait(false);
                for (int i = 0; i < 12; i++)
                {
                    await stack.Namespace.RemoveAsync(c, "f" + i, ct).ConfigureAwait(false);
                    if (i % 2 == 0) await stack.Namespace.RemoveAsync(c, "l" + i, ct).ConfigureAwait(false);
                }
                await NearAsync(stack, heap, used, "half of them removed", ct).ConfigureAwait(false);
            }
        }

        private static async Task BuffersAndStateAsync(CancellationToken ct)
        {
            using (ServiceStack stack = await ServiceStack.CreateMemoryAsync(null, null, ct).ConfigureAwait(false))
            {
                MemoryStore store = stack.MemoryStore!;
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                long id = (await stack.Namespace.CreateAsync(c, "f", new FsCreateRequest(), ct).ConfigureAwait(false)).ObjectId;
                long before = store.Accountant.UsedBytes;
                byte[] data = Data(new Random(3), 300 * _KiB);
                await stack.FileData.WriteAsync(id, 0, data, FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);
                Check.Equal(before + data.Length, store.Accountant.UsedBytes, "buffered bytes count");
                await stack.FileData.WriteAsync(id, 100, data, FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);
                Check.Equal(before + data.Length + 100, store.Accountant.UsedBytes, "overlapping ones once");
                stack.FileData.DropBuffered();
                Check.Equal(before, store.Accountant.UsedBytes, "dropped ones no more");
                await stack.FileData.WriteAsync(id, 0, data, FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);
                await stack.FileData.CommitAsync(id, ct).ConfigureAwait(false);
                await FollowsAsync(stack, cid, "committed ones as content", ct).ConfigureAwait(false);

                // A folder a file client looks at costs a record until it goes.
                await UnifiedStorageSuite.WriteAsync(stack, c, "p/q/r", "x", ct).ConfigureAwait(false);
                before = store.Accountant.UsedBytes;
                await stack.Namespace.LookupAsync(c, "p/q", ct).ConfigureAwait(false);
                long record = store.Accountant.UsedBytes - before;
                Check.True(record > 0 && record < _PerName, "an implicit folder's record counts: " + record);
                await stack.Namespace.LookupAsync(c, "p/q", ct).ConfigureAwait(false);
                Check.Equal(record, store.Accountant.UsedBytes - before, "once");
                await stack.Deletes.DeleteAsync(c, "p/q/r", ct).ConfigureAwait(false);
                await FollowsAsync(stack, cid, "the folder went with its last key", ct).ConfigureAwait(false);

                before = store.Accountant.UsedBytes;
                store.FileUses.CountState(10);
                Check.Equal(before + 10 * MemoryFileUses.StateItemBytes, store.Accountant.UsedBytes, "opens and locks count");
                store.FileUses.CountState(0);
                Check.Equal(before, store.Accountant.UsedBytes, "until they are closed");
            }
        }

        private static async Task EvictionAsync(CancellationToken ct)
        {
            using (ServiceStack stack = await ServiceStack.CreateMemoryAsync(MemoryTestHelper.NewStore(16L * _MiB, "allkeys-lru"), null, ct).ConfigureAwait(false))
            {
                MemoryStore store = stack.MemoryStore!;
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                await stack.Namespace.CreateAsync(c, "folder", new FsCreateRequest { Kind = FsEntryKindEnum.Directory, Mode = "0700" }, ct).ConfigureAwait(false);
                foreach (string name in new string[] { "open", "locked", "dirty", "idle" }) await UnifiedStorageSuite.WriteAsync(stack, c, name, new string(name[0], 100000), ct).ConfigureAwait(false);
                long open = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "open", ct).ConfigureAwait(false);
                long locked = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "locked", ct).ConfigureAwait(false);
                long dirty = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "dirty", ct).ConfigureAwait(false);
                FsOpenHandle handle = await stack.Handles.OpenAsync(open, ct).ConfigureAwait(false);
                Func<string, long, bool> isLocked = (container, objectId) => container == cid && objectId == locked;
                store.FileUses.Add(null, isLocked);
                await stack.FileData.WriteAsync(dirty, 0, Encoding.ASCII.GetBytes("DIRTY"), FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);

                await FillAsync(stack, c, "fill", ct).ConfigureAwait(false);
                Check.True(store.Accountant.UsedBytes <= store.MaxMemoryBytes, "under the limit");
                Check.True(await stack.Namespace.LookupAsync(c, "idle", ct).ConfigureAwait(false) == null, "a file nobody uses was evicted");
                Check.Equal(100000, (await UnifiedStorageSuite.ReadAllAsync(stack, c, "open", ct).ConfigureAwait(false)).Length, "the open file is there");
                Check.Equal(100000, (await UnifiedStorageSuite.ReadAllAsync(stack, c, "locked", ct).ConfigureAwait(false)).Length, "the locked file is there");
                FsEntry? folder = await stack.Namespace.LookupAsync(c, "folder", ct).ConfigureAwait(false);
                Check.True(folder != null, "the folder is there");
                await stack.FileData.CommitAsync(dirty, ct).ConfigureAwait(false);
                Check.True((await UnifiedStorageSuite.ReadAllAsync(stack, c, "dirty", ct).ConfigureAwait(false)).StartsWith("DIRTYd", StringComparison.Ordinal), "the partly written file kept its content and took the write");

                await stack.Handles.CloseAsync(handle, ct).ConfigureAwait(false);
                store.FileUses.Remove(isLocked);
                await FillAsync(stack, c, "more", ct).ConfigureAwait(false);
                foreach (string name in new string[] { "open", "locked", "dirty" })
                    Check.True(await stack.Namespace.LookupAsync(c, name, ct).ConfigureAwait(false) == null, name + " can be evicted once nobody uses it");
                await FollowsAsync(stack, cid, "eviction", ct).ConfigureAwait(false);

                // Everything in use: a write is refused, and nothing in use is lost.
                List<FsOpenHandle> handles = new List<FsOpenHandle>();
                foreach (string key in await stack.Db.Namespace!.KeysUnderAsync(cid, String.Empty, null, Int32.MaxValue, ct).ConfigureAwait(false))
                {
                    if (!key.EndsWith('/')) handles.Add(await stack.Handles.OpenAsync(await UnifiedStorageSuite.ObjectIdAsync(stack, cid, key, ct).ConfigureAwait(false), ct).ConfigureAwait(false));
                }
                int count = store.GetContainer(cid)!.SnapshotEntries().Count;
                await Check.ThrowsAsync<InsufficientStorageException>(() => stack.Writes.WriteAsync(c, "too-much", new MemoryStream(new byte[8 * _MiB]), null, null, null, null, false, ct), "no room can be made").ConfigureAwait(false);
                Check.Equal(count, store.GetContainer(cid)!.SnapshotEntries().Count, "nothing was evicted for it");
            }
        }

        private static async Task EvictLinkAsync(CancellationToken ct)
        {
            using (ServiceStack stack = await ServiceStack.CreateMemoryAsync(MemoryTestHelper.NewStore(16L * _MiB, "allkeys-lru"), null, ct).ConfigureAwait(false))
            {
                MemoryStore store = stack.MemoryStore!;
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                await UnifiedStorageSuite.WriteAsync(stack, c, "a", new string('a', 50000), ct).ConfigureAwait(false);
                await stack.Namespace.LinkAsync(c, "a", "b", ct).ConfigureAwait(false);
                await stack.Namespace.LinkAsync(c, "a", "c", ct).ConfigureAwait(false);
                long id = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "a", ct).ConfigureAwait(false);
                MemoryContainer container = store.GetContainer(cid)!;
                foreach (string name in new string[] { "a", "b" })
                {
                    Check.True(store.RemoveEntry(container, store.GetEntryIncludingExpired(container, name)!, MemoryRemovalReasonEnum.Evicted, true, true), name + " evicted");
                    await FollowsAsync(stack, cid, name + " evicted", ct).ConfigureAwait(false);
                    Extent? left = await stack.Db.Extents.ReadCurrentByObjectIdAsync(id, ct).ConfigureAwait(false);
                    Check.True(left != null, "the object is found by its ID after " + name + " went");
                    Check.Equal(name == "a" ? 2L : 1L, left!.Posix?.LinkCount ?? 1L, "its link count");
                }
                Check.Equal(50000, (await UnifiedStorageSuite.ReadAllAsync(stack, c, "c", ct).ConfigureAwait(false)).Length, "the content is there under the last name");
            }
        }

        private static async Task RefusedWriteAsync(CancellationToken ct)
        {
            using (ServiceStack stack = await ServiceStack.CreateMemoryAsync(MemoryTestHelper.NewStore(16L * _MiB, "noeviction"), null, ct).ConfigureAwait(false))
            {
                MemoryStore store = stack.MemoryStore!;
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                long id = (await stack.Namespace.CreateAsync(c, "f", new FsCreateRequest(), ct).ConfigureAwait(false)).ObjectId;
                Random random = new Random(5);
                byte[] kept = Data(random, 10 * _MiB);
                await stack.FileData.WriteAsync(id, 0, kept, FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);
                long before = store.Accountant.UsedBytes;
                await Check.ThrowsAsync<InsufficientStorageException>(() => stack.FileData.WriteAsync(id, 10L * _MiB, Data(random, 8 * _MiB), FileWriteStabilityEnum.Unstable, ct), "past the limit").ConfigureAwait(false);
                Check.Equal(before, store.Accountant.UsedBytes, "a refused write counts nothing");
                await stack.FileData.CommitAsync(id, ct).ConfigureAwait(false);
                Check.True((await stack.FileData.ReadAsync(id, 0, kept.Length, ct).ConfigureAwait(false)).Data.AsSpan().SequenceEqual(kept), "the buffered write commits, though content and buffer together would not fit");
            }
        }

        private static async Task RefusedRenameAsync(CancellationToken ct)
        {
            foreach (string kind in new string[] { "plain", "linked", "versioned" })
            {
                using (ServiceStack stack = await ServiceStack.CreateMemoryAsync(MemoryTestHelper.NewStore(16L * _MiB, "noeviction"), null, ct).ConfigureAwait(false))
                {
                    MemoryStore store = stack.MemoryStore!;
                    string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                    string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                    if (kind == "versioned") await stack.Containers.SetVersioningAsync(c, ContainerVersioningStateEnum.Enabled, ct).ConfigureAwait(false);
                    // What a move needs memory for: the longer name, and for one more name of an object also its tags.
                    string target = "target-" + new string('t', 200);
                    Dictionary<string, string> tags = new Dictionary<string, string> { ["note"] = new string('n', 4000) };
                    await stack.Writes.WriteAsync(c, "s", new MemoryStream(Encoding.ASCII.GetBytes("source")), null, null, tags, null, false, ct).ConfigureAwait(false);
                    await UnifiedStorageSuite.WriteAsync(stack, c, target, "destination", ct).ConfigureAwait(false);
                    if (kind == "linked") await stack.Namespace.LinkAsync(c, "s", "s2", ct).ConfigureAwait(false);
                    DataTypeContext context = new DataTypeContext(new DataTypeContainer(cid, c, null));
                    KeyRenameRequest rename = new KeyRenameRequest { Source = "s", Destination = target };

                    long filler = store.MaxMemoryBytes - store.Accountant.UsedBytes;
                    store.Accountant.Charge(filler);
                    long before = store.Accountant.UsedBytes;
                    if (kind == "plain")
                    {
                        await stack.DataTypes!.KeyRenameAsync(context, rename, ct).ConfigureAwait(false);
                        Check.True(store.Accountant.UsedBytes < before, "the replaced value made the room, and more");
                        store.Accountant.Release(filler);
                        Check.Equal("source", await UnifiedStorageSuite.ReadAllAsync(stack, c, target, ct).ConfigureAwait(false), "it moved on a full node");
                        continue;
                    }

                    await Check.ThrowsAsync<InsufficientStorageException>(() => stack.DataTypes!.KeyRenameAsync(context, rename, ct), kind + ": no room for the new name").ConfigureAwait(false);
                    Check.Equal(before, store.Accountant.UsedBytes, kind + ": a refused rename counts nothing");
                    Check.Equal("destination", await UnifiedStorageSuite.ReadAllAsync(stack, c, target, ct).ConfigureAwait(false), kind + ": the destination kept its value");
                    Check.Equal("source", await UnifiedStorageSuite.ReadAllAsync(stack, c, "s", ct).ConfigureAwait(false), kind + ": the source is still there");

                    store.Accountant.Release(filler);
                    await stack.DataTypes!.KeyRenameAsync(context, rename, ct).ConfigureAwait(false);
                    Check.Equal("source", await UnifiedStorageSuite.ReadAllAsync(stack, c, target, ct).ConfigureAwait(false), kind + ": it moves once there is room");
                    Check.True(await stack.Namespace.LookupAsync(c, "s", ct).ConfigureAwait(false) == null, kind + ": the old name is gone");
                    if (kind != "linked") continue;

                    // Two names of one object: the one renamed goes, the other keeps the content.
                    await stack.DataTypes!.KeyRenameAsync(context, new KeyRenameRequest { Source = "s2", Destination = target }, ct).ConfigureAwait(false);
                    Check.Equal("source", await UnifiedStorageSuite.ReadAllAsync(stack, c, target, ct).ConfigureAwait(false), "the last name has the content");
                    Check.Equal(1L, store.GetEntryIncludingExpired(store.GetContainer(cid)!, target)!.Metadata.Posix?.LinkCount ?? 1L, "and is the only one");
                }
            }
        }

        private static async Task OverwriteRaceAsync(CancellationToken ct)
        {
            using (ServiceStack stack = await ServiceStack.CreateMemoryAsync(null, null, ct).ConfigureAwait(false))
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                await UnifiedStorageSuite.WriteAsync(stack, c, "d/f", "0", ct).ConfigureAwait(false);
                await stack.Namespace.LinkAsync(c, "d/f", "d/g", ct).ConfigureAwait(false);
                long id = (await stack.Namespace.LookupAsync(c, "d/f", ct).ConfigureAwait(false))!.ObjectId;
                using (CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    Task writer = Task.Run(async () =>
                    {
                        for (int i = 0; !stop.IsCancellationRequested; i++)
                        {
                            if (i % 2 == 0) await UnifiedStorageSuite.WriteAsync(stack, c, i % 4 == 0 ? "d/f" : "d/g", "value " + i, ct).ConfigureAwait(false);
                            else await stack.FileData.WriteAsync(id, i % 100, Encoding.ASCII.GetBytes("x"), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                        }
                    }, ct);
                    List<Task> readers = new List<Task>();
                    for (int r = 0; r < 4; r++)
                    {
                        readers.Add(Task.Run(async () =>
                        {
                            for (int i = 0; i < 4000; i++)
                            {
                                Check.Equal(id, (await stack.Namespace.LookupAsync(c, "d/f", ct).ConfigureAwait(false))?.ObjectId ?? 0, "the name is there");
                                Check.True(await stack.Db.Namespace!.PathOfAsync(cid, id, ct).ConfigureAwait(false) != null, "so is the object's place");
                                Check.Equal(2, (await stack.Namespace.ReadDirectoryAsync(c, "d", null, 10, ct).ConfigureAwait(false)).Objects.Count, "both names are listed");
                                Check.Equal(2, (await stack.Db.Namespace!.KeysUnderAsync(cid, "d/", null, 10, ct).ConfigureAwait(false)).Count, "and both keys");
                            }
                        }, ct));
                    }
                    await Task.WhenAll(readers).ConfigureAwait(false);
                    stop.Cancel();
                    await writer.ConfigureAwait(false);
                }
                Extent left = (await stack.Db.Extents.ReadCurrentByObjectIdAsync(id, ct).ConfigureAwait(false))!;
                Check.Equal(2L, left.Posix?.LinkCount ?? 1L, "the link count survived");
                await FollowsAsync(stack, cid, "the race", ct).ConfigureAwait(false);
            }
        }

        private static async Task StressAsync(CancellationToken ct)
        {
            using (ServiceStack stack = await ServiceStack.CreateMemoryAsync(null, null, ct).ConfigureAwait(false))
            {
                MemoryStore store = stack.MemoryStore!;
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                long start = store.Accountant.UsedBytes;
                List<Task> workers = new List<Task>();
                for (int w = 0; w < 8; w++)
                {
                    int seed = w;
                    workers.Add(Task.Run(async () =>
                    {
                        Random random = new Random(seed);
                        for (int i = 0; i < 1500; i++)
                        {
                            try
                            {
                                await StepAsync(stack, c, cid, random, ct).ConfigureAwait(false);
                            }
                            catch (Exception ex) when (ex is PepperXException || ex is ObjectNotFoundException)
                            {
                                // Another worker moved or removed the name first.
                            }
                        }
                    }, ct));
                }
                await Task.WhenAll(workers).ConfigureAwait(false);
                await stack.FileData.FlushAllAsync(ct).ConfigureAwait(false);
                stack.FileData.DropBuffered();
                await stack.Handles.ReapAsync(ct).ConfigureAwait(false);
                await FollowsAsync(stack, cid, "the mixed load", ct).ConfigureAwait(false);

                // Every name leads to its object, and every object to a name.
                MemoryContainer container = store.GetContainer(cid)!;
                foreach (MemoryEntry entry in container.SnapshotEntries())
                {
                    Check.True(await stack.Db.Namespace!.PathOfAsync(cid, entry.Metadata.ObjectId, ct).ConfigureAwait(false) != null, "object " + entry.Metadata.ObjectId + " (" + entry.Key + ") has a place");
                    await UnifiedStorageSuite.ReadAllAsync(stack, c, entry.Key, ct).ConfigureAwait(false);
                }
                foreach (string key in await stack.Db.Namespace!.KeysUnderAsync(cid, String.Empty, null, Int32.MaxValue, ct).ConfigureAwait(false))
                    await stack.Deletes.DeleteAsync(c, key, ct).ConfigureAwait(false);
                await SettleAsync(store, start, "everything deleted", ct).ConfigureAwait(false);
            }
        }

        private static async Task StepAsync(ServiceStack stack, string c, string cid, Random random, CancellationToken ct)
        {
            string folder = FolderName(random);
            string path = folder + "/" + FileName(random);
            string other = FolderName(random) + "/" + FileName(random);
            FsEntry? entry = await stack.Namespace.LookupAsync(c, path, ct).ConfigureAwait(false);
            long id = entry != null && entry.Kind == FsEntryKindEnum.File ? entry.ObjectId : 0;
            switch (random.Next(14))
            {
                case 0:
                case 1:
                    await stack.Writes.WriteAsync(c, path, new MemoryStream(Data(random, random.Next(80 * _KiB))), null, null, null, null, false, ct).ConfigureAwait(false);
                    break;
                case 2:
                case 3:
                case 4:
                    if (id > 0) await stack.FileData.WriteAsync(id, random.Next(200 * _KiB), Data(random, 1 + random.Next(20 * _KiB)), random.Next(2) == 0 ? FileWriteStabilityEnum.Unstable : FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                    else await stack.Namespace.CreateAsync(c, path, new FsCreateRequest(), ct).ConfigureAwait(false);
                    break;
                case 5:
                    if (id > 0) await stack.FileData.SetSizeAsync(id, random.Next(300 * _KiB), ct).ConfigureAwait(false);
                    break;
                case 6:
                    await stack.Namespace.RenameAsync(c, path, other, random.Next(2) == 0, ct).ConfigureAwait(false);
                    break;
                case 7:
                    await stack.Namespace.RenameAsync(c, folder, FolderName(random), false, ct).ConfigureAwait(false);
                    break;
                case 8:
                    await stack.Namespace.LinkAsync(c, path, other, ct).ConfigureAwait(false);
                    break;
                case 9:
                    await stack.Namespace.RemoveAsync(c, path, ct).ConfigureAwait(false);
                    break;
                case 10:
                    await stack.Deletes.DeleteAsync(c, path, ct).ConfigureAwait(false);
                    break;
                case 11:
                    if (id == 0) break;
                    FsOpenHandle handle = await stack.Handles.OpenAsync(id, ct).ConfigureAwait(false);
                    try
                    {
                        await stack.Namespace.RemoveAsync(c, path, ct).ConfigureAwait(false);
                        await stack.FileData.WriteAsync(id, 0, Data(random, 5000), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        await stack.Handles.CloseAsync(handle, ct).ConfigureAwait(false);
                    }
                    break;
                case 12:
                    await stack.DataTypes!.KeyRenameAsync(new DataTypeContext(new DataTypeContainer(cid, c, null)), new KeyRenameRequest { Source = path, Destination = other }, ct).ConfigureAwait(false);
                    break;
                default:
                    foreach (FsEntry listed in (await stack.Namespace.ReadDirectoryAsync(c, folder, null, 100, ct).ConfigureAwait(false)).Objects)
                        Check.True(listed.ObjectId > 0, "every listed name has an object ID");
                    break;
            }
        }

        // Names of different lengths, so a rename changes the bytes a key takes.
        private static string FolderName(Random random)
        {
            int n = random.Next(3);
            return "d" + n + new string('d', n * 7);
        }

        private static string FileName(Random random)
        {
            int n = random.Next(6);
            return "f" + n + new string('f', n * 5);
        }

        private static async Task DeleteLinkRaceAsync(CancellationToken ct)
        {
            using (ServiceStack stack = await ServiceStack.CreateMemoryAsync(null, null, ct).ConfigureAwait(false))
            {
                MemoryStore store = stack.MemoryStore!;
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                MemoryContainer container = store.GetContainer(cid)!;
                long start = store.Accountant.UsedBytes;
                string text = new string('a', 50000);
                foreach (bool open in new bool[] { false, true })
                {
                    string when = open ? "held open" : "closed";
                    await UnifiedStorageSuite.WriteAsync(stack, c, "a", text, ct).ConfigureAwait(false);
                    long id = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "a", ct).ConfigureAwait(false);
                    FsOpenHandle? handle = open ? await stack.Handles.OpenAsync(id, ct).ConfigureAwait(false) : null;

                    // The delete looks for other names, finds none, and waits for the container; meanwhile the file gets one.
                    Task<ExtentCurrentDeleteResult> delete;
                    await container.Gate.EnterWriteAsync(ct).ConfigureAwait(false);
                    try
                    {
                        delete = stack.Db.Extents.DeleteCurrentAsync(cid, "a", true, false, ct);
                        Check.False(delete.IsCompleted, when + ": the delete waits");
                        store.AddName(container, store.GetEntryForWrite(container, "a")!, "b");
                    }
                    finally
                    {
                        container.Gate.ExitWrite();
                    }
                    ExtentCurrentDeleteResult result = await delete.ConfigureAwait(false);
                    Check.True(result.Found, when + ": the name was deleted");
                    Check.False(result.Deferred, when + ": the object still has a name, so its delete is not deferred");
                    Check.Equal(0, result.Reclaimed.Count, when + ": nor is anything reclaimed");
                    Check.True(await stack.Namespace.LookupAsync(c, "a", ct).ConfigureAwait(false) == null, when + ": the name is gone");
                    Check.True(store.Unlinked.GetRow(id) == null, when + ": the object is not unlinked");
                    Extent left = (await stack.Db.Extents.ReadCurrentByObjectIdAsync(id, ct).ConfigureAwait(false))!;
                    Check.Equal("b", left.Key, when + ": the object is found under its other name");
                    Check.Equal(1L, left.Posix?.LinkCount ?? 1L, when + ": its link count");
                    Check.Equal(text, await UnifiedStorageSuite.ReadAllAsync(stack, c, "b", ct).ConfigureAwait(false), when + ": its content");
                    await FollowsAsync(stack, cid, "the race, " + when, ct).ConfigureAwait(false);

                    await stack.Deletes.DeleteAsync(c, "b", ct).ConfigureAwait(false);
                    if (handle != null) Check.True(await stack.Handles.CloseAsync(handle, ct).ConfigureAwait(false), "the last close frees the object");
                    await SettleAsync(store, start, "the other name is deleted, " + when, ct).ConfigureAwait(false);
                }
            }
        }

        private static async Task RenameLengthAsync(CancellationToken ct)
        {
            foreach (bool versioned in new bool[] { false, true })
            {
                using (ServiceStack stack = await ServiceStack.CreateMemoryAsync(null, null, ct).ConfigureAwait(false))
                {
                    MemoryStore store = stack.MemoryStore!;
                    string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                    string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                    if (versioned) await stack.Containers.SetVersioningAsync(c, ContainerVersioningStateEnum.Enabled, ct).ConfigureAwait(false);
                    string kind = versioned ? " (versioned)" : String.Empty;
                    string longer = new string('l', 200);
                    await stack.Namespace.CreateAsync(c, "d", new FsCreateRequest { Kind = FsEntryKindEnum.Directory }, ct).ConfigureAwait(false);
                    for (int i = 0; i < 3; i++)
                    {
                        await UnifiedStorageSuite.WriteAsync(stack, c, "d/" + i, "content", ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "d/" + i, "changed", ct).ConfigureAwait(false);
                    }
                    long before = await SettledAsync(store, "written" + kind, ct).ConfigureAwait(false);

                    await stack.Namespace.RenameAsync(c, "d/0", "d/" + longer, false, ct).ConfigureAwait(false);
                    long names = versioned ? 2 : 1;
                    Check.Equal(before + 2 * 199 * names, await SettledAsync(store, "a file renamed" + kind, ct).ConfigureAwait(false), "a longer name takes more" + kind);
                    await stack.Namespace.RenameAsync(c, "d/" + longer, "d/0", false, ct).ConfigureAwait(false);
                    Check.Equal(before, await SettledAsync(store, "a file renamed back" + kind, ct).ConfigureAwait(false), "and gives it back" + kind);

                    await stack.Namespace.RenameAsync(c, "d", longer, false, ct).ConfigureAwait(false);
                    Check.Equal(before + 2 * 199 * (1 + 3 * names), await SettledAsync(store, "a folder renamed" + kind, ct).ConfigureAwait(false), "every key under a longer folder takes more" + kind);
                    await stack.Namespace.RenameAsync(c, longer, "d", false, ct).ConfigureAwait(false);
                    Check.Equal(before, await SettledAsync(store, "a folder renamed back" + kind, ct).ConfigureAwait(false), "and gives it back" + kind);
                }
            }
        }

        // The used bytes once what was replaced is reclaimed: only entries are charged then.
        private static async Task<long> SettledAsync(MemoryStore store, string when, CancellationToken ct)
        {
            await TestWait.UntilAsync(() => Task.FromResult(store.Accountant.StagedBytes == 0 && store.Accountant.UsedBytes == store.Accountant.EntryBytes), ct, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            Check.Equal(store.Accountant.EntryBytes, store.Accountant.UsedBytes, "used bytes are the entries' once " + when + Inventory(store));
            return store.Accountant.UsedBytes;
        }

        private static async Task FillAsync(ServiceStack stack, string container, string prefix, CancellationToken ct)
        {
            // Enough rounds that a key eviction may take is taken, however the sampling falls.
            for (int i = 0; i < 2000; i++) await UnifiedStorageSuite.WriteAsync(stack, container, prefix + i, new string('f', 100000), ct).ConfigureAwait(false);
        }

        // The accounted bytes lie between the content held and that content plus the stated margin, and the parts add up.
        private static async Task FollowsAsync(ServiceStack stack, string containerId, string when, CancellationToken ct, params long[] unlinked)
        {
            MemoryStore store = stack.MemoryStore!;
            // Reads that hold a replaced payload let it go a moment after they answer, and what a write replaced is reclaimed in the
            // background, which moves its bytes from the staged ones to an entry that shares them. So the counts are compared in one
            // reading taken while nothing moves, not one after the other.
            (long Low, long High) range = (0, 0);
            long used = 0;
            long entries = 0;
            long staged = 0;
            long recount = 0;
            bool follows = await TestWait.UntilAsync(() =>
            {
                used = store.Accountant.UsedBytes;
                entries = store.Accountant.EntryBytes;
                staged = store.Accountant.StagedBytes;
                recount = MemoryTestHelper.RecountEntryBytes(store);
                range = Held(store, containerId, unlinked);
                return Task.FromResult(used >= range.Low && used <= range.High && used == entries + staged && entries == recount);
            }, ct, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            string found = used + " accounted, " + range.Low + " held, at most " + range.High + "; entries " + entries + ", their own counts " + recount + ", staged " + staged;
            Check.True(follows, "after " + when + ": " + found + Inventory(store));
        }

        private static (long Low, long High) Held(MemoryStore store, string containerId, long[] unlinked)
        {
            HashSet<MemoryPayload> payloads = new HashSet<MemoryPayload>(ReferenceEqualityComparer.Instance);
            List<MemoryEntry> entries = new List<MemoryEntry>(store.GetContainer(containerId)!.SnapshotEntries());
            foreach (long id in unlinked) entries.Add(store.Unlinked.GetEntryByRowId(store.Unlinked.GetRow(id)!.Id)!);
            long content = 0;
            long overhead = _PerName * 4;
            foreach (MemoryEntry entry in entries)
            {
                overhead += _PerName;
                content += entry.Metadata.InlineContent?.Length ?? 0;
                MemoryStringValue value = (MemoryStringValue)entry.Value;
                if (entry.Metadata.StoredPieces != null)
                {
                    overhead += _PerPiece * entry.Metadata.StoredPieces.Count;
                    foreach (ContentPiece piece in entry.Metadata.StoredPieces)
                    {
                        if (piece.MemorySource != null) payloads.Add(piece.MemorySource);
                    }
                }
                else if (entry.Metadata.ContentForm != ContentFormEnum.Inline && value.Payload != null)
                {
                    payloads.Add(value.Payload);
                }
            }
            foreach (MemoryPayload payload in payloads)
            {
                content += payload.Length;
                overhead += _PerSegment * (1 + payload.Length / (64 * _KiB));
            }
            return (content, content + overhead);
        }

        // Everything the store still holds that counts, for a failure's message.
        private static string Inventory(MemoryStore store)
        {
            StringBuilder text = new StringBuilder(" [entries " + store.Accountant.EntryBytes + ", staged " + store.Accountant.StagedBytes);
            foreach (MemoryPayloadRecord record in store.SnapshotPayloadRecords())
            {
                if (!record.Owned) text.Append("; record " + record.Location + " " + record.AccountedBytes + " natives " + record.Payload.Natives + " sharers " + (record.Payload.Sharers?.Count ?? 0));
            }
            foreach (FsDeferredDelete item in store.Unlinked.List(null, Int32.MaxValue)) text.Append("; unlinked " + item.ObjectId + " " + item.Key + " " + item.SizeBytes);
            foreach (Extent tomb in store.ListTombstones(Int32.MaxValue)) text.Append("; tombstone " + tomb.Id + " object " + tomb.ObjectId + " " + tomb.Key + " " + tomb.SizeBytes + " " + tomb.ContentForm);
            return text.Append("; handles " + store.Unlinked.HandleCount + "]").ToString();
        }

        private static async Task SettleAsync(MemoryStore store, long expected, string when, CancellationToken ct)
        {
            await TestWait.UntilAsync(() => Task.FromResult(store.Accountant.UsedBytes == expected), ct, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            Check.Equal(expected, store.Accountant.UsedBytes, "used bytes once " + when + Inventory(store));
        }

        private static async Task NearAsync(ServiceStack stack, long heapBefore, long usedBefore, string when, CancellationToken ct)
        {
            // Reads and removals let go of payloads a moment after they answer.
            double used = 0;
            double heap = 0;
            bool near = await TestWait.UntilAsync(() =>
            {
                heap = Heap() - heapBefore;
                used = stack.MemoryStore!.Accountant.UsedBytes - usedBefore;
                return Task.FromResult(Math.Abs(used - heap) <= Math.Max(used, heap) * _HeapMargin);
            }, ct, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            Check.True(near, when + ": " + (long)used + " accounted, " + (long)heap + " on the heap");
        }

        // Live bytes after a full collection. GC.GetTotalMemory is no use here: it reports 64 KiB arrays at twice their size.
        private static long Heap()
        {
            for (int i = 0; i < 2; i++)
            {
                GC.Collect(2, GCCollectionMode.Forced, true, true);
                GC.WaitForPendingFinalizers();
            }
            long live = 0;
            foreach (GCGenerationInfo generation in GC.GetGCMemoryInfo(GCKind.FullBlocking).GenerationInfo) live += generation.SizeAfterBytes - generation.FragmentationAfterBytes;
            return live;
        }

        private static byte[] Data(Random random, int length)
        {
            byte[] data = new byte[length];
            random.NextBytes(data);
            return data;
        }

        private static TestCaseDescriptor Case(string caseId, string displayName, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(SuiteId, caseId, caseId + " " + displayName, body);
        }

        #endregion
    }
}
