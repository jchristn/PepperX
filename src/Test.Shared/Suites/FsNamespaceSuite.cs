namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.Runtime;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using Touchstone.Core;

    /// <summary>
    /// The namespace by reference (archive/FILE_PROTOCOLS_PLAN.md FP3): the entry tree that names objects, keys that must be paths
    /// (F15), case-insensitive containers (F14), and the 0.7.0 key renames (F20). Cases that read the entry tree itself run
    /// in Durable mode only; the rest run in both modes.
    /// </summary>
    public static class FsNamespaceSuite
    {
        #region Public-Members

        /// <summary>
        /// Suite identifier.
        /// </summary>
        public const string SuiteId = "FsNamespace";

        private const int _ReplaceRounds = 200;
        private const int _DefaultRenameSize = 1000;
        private const int _RenameFanOut = 100;

        /// <summary>
        /// Cases that read the entry tree or the database itself, skipped when the suite runs in Memory mode.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> MemorySkips = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "LinkLimitTwoNodes", "Memory mode is one node; LinkLimit covers concurrent callers there" },
            { "EntriesFollowKeys", "Memory mode has no entry table: its key index is the namespace" },
            { "KeyRenamePlan", "Memory mode keeps nothing to migrate" },
            { "KeyRenameApply", "Memory mode keeps nothing to migrate" },
            { "EntryCacheHits", "Memory mode has no entry cache: its key index is the namespace" },
            { "EntryCacheStale", "Memory mode has no entry cache: its key index is the namespace" }
        };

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
                displayName: "Namespace by reference: entries, keys as paths, name case, key renames",
                cases: new List<TestCaseDescriptor>
                {
                    DbTest.StackCase(SuiteId, "InvalidKeysRefused", "Keys that cannot be paths are refused at write with the reason (F15)", async (stack, ct) =>
                    {
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        await RefusedAsync(stack, c, "a//b", InvalidKeyReasonEnum.EmptyPart, ct).ConfigureAwait(false);
                        await RefusedAsync(stack, c, "/a", InvalidKeyReasonEnum.LeadingSlash, ct).ConfigureAwait(false);
                        await RefusedAsync(stack, c, "a/./b", InvalidKeyReasonEnum.DotPart, ct).ConfigureAwait(false);
                        await RefusedAsync(stack, c, "a/../b", InvalidKeyReasonEnum.DotPart, ct).ConfigureAwait(false);
                        await RefusedAsync(stack, c, "..", InvalidKeyReasonEnum.DotPart, ct).ConfigureAwait(false);
                        await RefusedAsync(stack, c, "nul\0x", InvalidKeyReasonEnum.NulByte, ct).ConfigureAwait(false);
                        await RefusedAsync(stack, c, "d/" + new string('x', 256), InvalidKeyReasonEnum.LongPart, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "d/" + new string('x', 255), "fits", ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "a.b/c..d/.e", "dots inside a name are fine", ct).ConfigureAwait(false);
                    }),

                    DbTest.StackCase(SuiteId, "FileFolderClash", "A key cannot be both a file and a folder, in either order (F15)", async (stack, ct) =>
                    {
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "a", "file", ct).ConfigureAwait(false);
                        await RefusedAsync(stack, c, "a/b", InvalidKeyReasonEnum.ParentIsFile, ct).ConfigureAwait(false);
                        await RefusedAsync(stack, c, "a/b/c", InvalidKeyReasonEnum.ParentIsFile, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "d/x", "inside", ct).ConfigureAwait(false);
                        await RefusedAsync(stack, c, "d", InvalidKeyReasonEnum.IsFolder, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "f/", String.Empty, ct).ConfigureAwait(false);
                        await RefusedAsync(stack, c, "f", InvalidKeyReasonEnum.IsFolder, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "g", "file", ct).ConfigureAwait(false);
                        await RefusedAsync(stack, c, "g/", InvalidKeyReasonEnum.IsFile, ct, String.Empty).ConfigureAwait(false);
                        await RefusedAsync(stack, c, "h/", InvalidKeyReasonEnum.FolderContent, ct, "content").ConfigureAwait(false);

                        // Once the folder's last key is gone the name is free for a file (an implicit folder goes with it).
                        Check.True(await stack.Deletes.DeleteAsync(c, "d/x", ct).ConfigureAwait(false), "deleted");
                        await UnifiedStorageSuite.WriteAsync(stack, c, "d", "now a file", ct).ConfigureAwait(false);
                        Check.Equal("now a file", await ReadTextAsync(stack, c, "d", ct).ConfigureAwait(false), "the file");
                        await UnifiedStorageSuite.WriteAsync(stack, c, "f/inner", "explicit folder holds files", ct).ConfigureAwait(false);
                    }),

                    DbTest.StackCase(SuiteId, "NameCaseInsensitive", "A case-insensitive container refuses a name that differs only in case; a sensitive one keeps both (F14)", async (stack, ct) =>
                    {
                        string insensitive = await UnifiedStorageSuite.NewContainerAsync(stack, new ContainerCreateRequest { NameCase = NameCaseEnum.Insensitive }, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, insensitive, "Docs/Readme.txt", "one", ct).ConfigureAwait(false);
                        await CaseRefusedAsync(stack, insensitive, "docs/other.txt", ct).ConfigureAwait(false);
                        await CaseRefusedAsync(stack, insensitive, "Docs/README.TXT", ct).ConfigureAwait(false);
                        await CaseRefusedAsync(stack, insensitive, "DOCS", ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, insensitive, "Docs/Readme.txt", "an overwrite keeps the spelling", ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, insensitive, "Docs/other.txt", "same folder spelling", ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, insensitive, "Straße", "unicode", ct).ConfigureAwait(false);
                        await CaseRefusedAsync(stack, insensitive, "STRAẞE", ct).ConfigureAwait(false);

                        string sensitive = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, sensitive, "Docs/a", "one", ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, sensitive, "docs/a", "two", ct).ConfigureAwait(false);
                        Check.Equal("one", await ReadTextAsync(stack, sensitive, "Docs/a", ct).ConfigureAwait(false), "first spelling");
                        Check.Equal("two", await ReadTextAsync(stack, sensitive, "docs/a", ct).ConfigureAwait(false), "second spelling");

                        // Deleting the only key that used a spelling frees the name for another.
                        Check.True(await stack.Deletes.DeleteAsync(insensitive, "Straße", ct).ConfigureAwait(false), "deleted");
                        await UnifiedStorageSuite.WriteAsync(stack, insensitive, "STRAẞE", "now free", ct).ConfigureAwait(false);
                    }),

                    DbTest.StackCase(SuiteId, "EntriesFollowKeys", "Writes create entries and implicit folders; deletes remove them and prune empty implicit folders", async (stack, ct) =>
                    {
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "x/y/z", "deep", ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "x/w", "beside", ct).ConfigureAwait(false);
                        Check.Equal(4L, await EntryCountAsync(stack, cid, ct).ConfigureAwait(false), "x, y, z, w");
                        long oid = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "x/y/z", ct).ConfigureAwait(false);
                        Check.Equal(oid, Convert.ToInt64(await DurableTestHelper.ScalarAsync(stack.Db,
                            "SELECT pepperx_resolve('" + cid + "', convert_to('x/y/z', 'UTF8'), 0::smallint, false);", ct).ConfigureAwait(false)), "the path resolves to the object");
                        Check.Equal("x/y/z", Convert.ToString(await DurableTestHelper.ScalarAsync(stack.Db,
                            "SELECT convert_from(pepperx_object_path(" + oid + ", false), 'UTF8');", ct).ConfigureAwait(false)), "the object's path");
                        Check.True(await stack.Deletes.DeleteAsync(c, "x/y/z", ct).ConfigureAwait(false), "deleted");
                        Check.Equal(2L, await EntryCountAsync(stack, cid, ct).ConfigureAwait(false), "y pruned with z; x stays for w");
                        Check.True(await stack.Deletes.DeleteAsync(c, "x/w", ct).ConfigureAwait(false), "deleted");
                        Check.Equal(0L, await EntryCountAsync(stack, cid, ct).ConfigureAwait(false), "every implicit folder pruned");

                        // An explicit folder (a zero-byte key ending in '/') stays when its last file goes.
                        await UnifiedStorageSuite.WriteAsync(stack, c, "keep/", String.Empty, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "keep/f", "file", ct).ConfigureAwait(false);
                        Check.True(await stack.Deletes.DeleteAsync(c, "keep/f", ct).ConfigureAwait(false), "deleted");
                        Check.Equal(1L, await EntryCountAsync(stack, cid, ct).ConfigureAwait(false), "the explicit folder stays");
                        Check.True(await stack.Reads.ReadMetadataAsync(c, "keep/", ct).ConfigureAwait(false) != null, "and reads as its key");
                    }),

                    DbTest.StackCase(SuiteId, "KeyRenamePlan", "check-keys lists what the migration would rename, by rule, and changes nothing (F20)", (unused, ct) => FreshAsync(async (stack, dbName) =>
                    {
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                        await SeedOldKeysAsync(stack, cid, ct).ConfigureAwait(false);
                        List<KeyRename> plan = await PostgresqlKeyCheck.PlanAsync(TestEnvironment.SettingsFor(dbName), c, ct).ConfigureAwait(false);
                        Dictionary<string, KeyRename> byOld = new Dictionary<string, KeyRename>(StringComparer.Ordinal);
                        foreach (KeyRename r in plan) byOld[r.OldKey ?? ("b64:" + r.OldKeyBase64)] = r;
                        Expect(byOld, "a//b", "a/_/b", KeyRenameRuleEnum.EmptySegment);
                        Expect(byOld, "/lead", "_/lead", KeyRenameRuleEnum.LeadingSlash);
                        Expect(byOld, "p/./q", "p/%2E/q", KeyRenameRuleEnum.DotSegment);
                        Expect(byOld, "clash", "clash.file", KeyRenameRuleEnum.FileDirectoryClash);
                        Check.True(byOld.ContainsKey("b64:" + Convert.ToBase64String(Encoding.UTF8.GetBytes("n\0l"))), "a NUL key is listed by its bytes");
                        Check.False(byOld.ContainsKey("folder/"), "a zero-byte key ending in '/' becomes a folder and is not recorded");
                        Check.False(byOld.ContainsKey("clash/x"), "a key inside the clash keeps its name");
                        Check.Equal(0L, Convert.ToInt64(await DurableTestHelper.ScalarAsync(stack.Db, "SELECT count(*) FROM key_renames WHERE container_id = '" + cid + "';", ct).ConfigureAwait(false)), "nothing recorded");
                        Check.Equal("a//b", Convert.ToString(await DurableTestHelper.ScalarAsync(stack.Db, "SELECT convert_from(object_key, 'UTF8') FROM extents WHERE id = 'f20_" + cid + "_1';", ct).ConfigureAwait(false)), "nothing renamed");
                    }, ct)),

                    DbTest.StackCase(SuiteId, "KeyRenameApply", "The migration's rename records each key, keeps the object, and the admin list shows it (F20)", (unused, ct) => FreshAsync(async (stack, dbName) =>
                    {
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                        await SeedOldKeysAsync(stack, cid, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "taken/_/x", "already there", ct).ConfigureAwait(false);
                        await DurableTestHelper.ExecAsync(stack.Db, "BEGIN; SELECT set_config('pepperx.ns_bulk', 'on', true); " +
                            "INSERT INTO extents (id, container_id, object_key, state, size_bytes, sha256, storage_driver, storage_location) VALUES " +
                            "('f20_' || @p0 || '_t', @p0, convert_to('taken//x', 'UTF8'), 'Active', 1, '', 'Distributed', 'x'); COMMIT;", ct, cid).ConfigureAwait(false);
                        await DurableTestHelper.ExecAsync(stack.Db, "SELECT count(*) FROM pepperx_f20_plan(true);", ct).ConfigureAwait(false);

                        EnumerationResult<KeyRename> page = await stack.Db.KeyRenames!.EnumerateAsync(new KeyRenameQuery { Container = c, MaxResults = 3 }, ct).ConfigureAwait(false);
                        Check.True(page.TotalRecords >= 6, "every rename recorded: " + page.TotalRecords);
                        List<KeyRename> all = new List<KeyRename>(page.Objects);
                        while (!page.EndOfResults)
                        {
                            page = await stack.Db.KeyRenames.EnumerateAsync(new KeyRenameQuery { Container = c, MaxResults = 3, ContinuationToken = page.ContinuationToken }, ct).ConfigureAwait(false);
                            all.AddRange(page.Objects);
                        }
                        Check.Equal(page.TotalRecords, (long)all.Count, "pages cover every rename once");
                        bool takenSeen = false;
                        foreach (KeyRename r in all)
                        {
                            if (r.OldKey == "taken//x")
                            {
                                takenSeen = true;
                                Check.Equal(KeyRenameRuleEnum.TargetTaken, r.Rule, "the renamed key existed");
                                Check.True(r.NewKey.StartsWith("taken/_/x~", StringComparison.Ordinal), "the old key's hash goes into the name: " + r.NewKey);
                            }
                        }
                        Check.True(takenSeen, "the clash with an existing key is recorded");
                        EnumerationResult<KeyRename> byRule = await stack.Db.KeyRenames.EnumerateAsync(new KeyRenameQuery { Container = c, Rule = KeyRenameRuleEnum.LeadingSlash }, ct).ConfigureAwait(false);
                        Check.Equal(1L, byRule.TotalRecords, "filtered by rule");
                        Check.Equal("_/lead", Convert.ToString(await DurableTestHelper.ScalarAsync(stack.Db, "SELECT convert_from(object_key, 'UTF8') FROM extents WHERE id = 'f20_" + cid + "_2';", ct).ConfigureAwait(false)), "the row has its new key");
                    }, ct)),

                    DbTest.StackCase(SuiteId, "EntryCacheHits", "A read of a deep key fills the entry cache and the next read uses it (FP3.2)", async (stack, ct) =>
                    {
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                        string key = "a/b/c/d/e/f/g/h";
                        await UnifiedStorageSuite.WriteAsync(stack, c, key, "deep", ct).ConfigureAwait(false);
                        PepperX.Core.Database.EntryCache cache = stack.Db.EntryCache!;
                        long oid = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, key, ct).ConfigureAwait(false);
                        PepperX.Core.Database.EntryCacheItem? item = cache.Get(cid, key);
                        Check.True(item != null && item.ObjectId == oid, "the read cached the object");
                        long hits = cache.Hits;
                        Check.Equal(oid, await UnifiedStorageSuite.ObjectIdAsync(stack, cid, key, ct).ConfigureAwait(false), "a cached read");
                        Check.True(cache.Hits > hits, "the cache answered");
                    }),

                    DbTest.StackCase(SuiteId, "EntryCacheStale", "A cached name never answers wrong: after delete and re-create, and after a rename on another controller (FP3.2)", async (stack, ct) =>
                    {
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                        PepperX.Core.Database.EntryCache cache = stack.Db.EntryCache!;
                        await UnifiedStorageSuite.WriteAsync(stack, c, "p/q", "one", ct).ConfigureAwait(false);
                        long first = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "p/q", ct).ConfigureAwait(false);
                        Check.True(await stack.Deletes.DeleteAsync(c, "p/q", ct).ConfigureAwait(false), "deleted");
                        await UnifiedStorageSuite.WriteAsync(stack, c, "p/q", "two", ct).ConfigureAwait(false);
                        long second = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "p/q", ct).ConfigureAwait(false);
                        Check.True(second != first, "a re-created key is a new object, found past the cached one");
                        Check.Equal("two", await UnifiedStorageSuite.ReadAllAsync(stack, c, "p/q", ct).ConfigureAwait(false), "its content");

                        // Another controller renames the object: this one's cache does not hear of it, the generation does.
                        await UnifiedStorageSuite.WriteAsync(stack, c, "r/s", "moving", ct).ConfigureAwait(false);
                        long moving = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "r/s", ct).ConfigureAwait(false);
                        Check.True(cache.Get(cid, "r/s") != null, "cached");
                        await DurableTestHelper.ExecAsync(stack.Db, "UPDATE extents SET object_key = convert_to('r/t', 'UTF8') WHERE object_id = @p0 AND state = 'Active';", ct, moving).ConfigureAwait(false);
                        Check.True(await stack.Db.Extents.ReadActiveAsync(cid, "r/s", ct).ConfigureAwait(false) == null, "the old name misses although its object is current");
                        Check.Equal(moving, await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "r/t", ct).ConfigureAwait(false), "the new name finds it");
                    }),

                    DbTest.StackCase(SuiteId, "SiblingIsNotFolder", "A key whose name plus '0' exists is not taken for a folder ('w0/1' beside 'w0/10')", async (stack, ct) =>
                    {
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "w0/10", "ten", ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "w0/1", "one", ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "k20", "x", ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "k2", "y", ct).ConfigureAwait(false);
                        Check.Equal("one", await ReadTextAsync(stack, c, "w0/1", ct).ConfigureAwait(false), "w0/1 written");
                        await RefusedAsync(stack, c, "w0", InvalidKeyReasonEnum.IsFolder, ct).ConfigureAwait(false);
                    }),

                    DbTest.StackCase(SuiteId, "CreateKinds", "Create makes a file, a folder, and a symbolic link that every protocol sees (FP3.5)", async (stack, ct) =>
                    {
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        FsEntry dir = await stack.Namespace.CreateAsync(c, "docs", new FsCreateRequest { Kind = FsEntryKindEnum.Directory }, ct).ConfigureAwait(false);
                        Check.Equal(FsEntryKindEnum.Directory, dir.Kind, "folder kind");
                        FsEntry file = await stack.Namespace.CreateAsync(c, "docs/a.txt", new FsCreateRequest { Kind = FsEntryKindEnum.File, Mode = "0600" }, ct).ConfigureAwait(false);
                        Check.Equal(FsEntryKindEnum.File, file.Kind, "file kind");
                        Check.Equal("a.txt", file.Name, "file name");
                        Check.Equal(String.Empty, await ReadTextAsync(stack, c, "docs/a.txt", ct).ConfigureAwait(false), "a new file is empty");
                        FsEntry link = await stack.Namespace.CreateAsync(c, "docs/l", new FsCreateRequest { Kind = FsEntryKindEnum.Symlink, SymlinkTarget = "a.txt" }, ct).ConfigureAwait(false);
                        Check.Equal(FsEntryKindEnum.Symlink, link.Kind, "link kind");
                        Check.Equal("a.txt", await ReadTextAsync(stack, c, "docs/l", ct).ConfigureAwait(false), "a link's content is its target");
                        FsEntry? again = await stack.Namespace.LookupAsync(c, "docs/l", ct).ConfigureAwait(false);
                        Check.Equal(FsEntryKindEnum.Symlink, again!.Kind, "lookup sees the link");
                        Check.Equal(FsEntryKindEnum.Directory, (await stack.Namespace.LookupAsync(c, "docs", ct).ConfigureAwait(false))!.Kind, "lookup sees the folder");
                        Check.True(await stack.Namespace.LookupAsync(c, "docs/missing", ct).ConfigureAwait(false) == null, "a missing name is null");
                        FsEntry same = await stack.Namespace.CreateAsync(c, "docs", new FsCreateRequest { Kind = FsEntryKindEnum.Directory, Exclusive = false }, ct).ConfigureAwait(false);
                        Check.Equal(FsEntryKindEnum.Directory, same.Kind, "a non-exclusive mkdir of an existing folder returns it");
                    }),

                    DbTest.StackCase(SuiteId, "CreateRefusals", "Create refuses an existing name, a missing folder, and a file as a folder (FP3.5)", async (stack, ct) =>
                    {
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "f", "x", ct).ConfigureAwait(false);
                        await RefusedWithAsync(ApiErrorEnum.AlreadyExists, () => stack.Namespace.CreateAsync(c, "f", new FsCreateRequest(), ct)).ConfigureAwait(false);
                        await RefusedWithAsync(ApiErrorEnum.AlreadyExists, () => stack.Namespace.CreateAsync(c, "f", new FsCreateRequest { Kind = FsEntryKindEnum.Directory, Exclusive = false }, ct)).ConfigureAwait(false);
                        await RefusedWithAsync(ApiErrorEnum.NotFound, () => stack.Namespace.CreateAsync(c, "none/x", new FsCreateRequest(), ct)).ConfigureAwait(false);
                        await RefusedWithAsync(ApiErrorEnum.NotADirectory, () => stack.Namespace.CreateAsync(c, "f/x", new FsCreateRequest(), ct)).ConfigureAwait(false);
                        await RefusedWithAsync(ApiErrorEnum.InvalidKey, () => stack.Namespace.CreateAsync(c, "a//b", new FsCreateRequest(), ct)).ConfigureAwait(false);
                    }),

                    DbTest.StackCase(SuiteId, "RemoveAndRmdir", "Remove takes files and links, rmdir only empty folders (FP3.5)", async (stack, ct) =>
                    {
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        await stack.Namespace.CreateAsync(c, "d", new FsCreateRequest { Kind = FsEntryKindEnum.Directory }, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "d/f", "x", ct).ConfigureAwait(false);
                        await RefusedWithAsync(ApiErrorEnum.IsADirectory, () => stack.Namespace.RemoveAsync(c, "d", ct)).ConfigureAwait(false);
                        await RefusedWithAsync(ApiErrorEnum.NotEmpty, () => stack.Namespace.RemoveDirectoryAsync(c, "d", ct)).ConfigureAwait(false);
                        await RefusedWithAsync(ApiErrorEnum.NotADirectory, () => stack.Namespace.RemoveDirectoryAsync(c, "d/f", ct)).ConfigureAwait(false);
                        await stack.Namespace.RemoveAsync(c, "d/f", ct).ConfigureAwait(false);
                        Check.True(await stack.Namespace.LookupAsync(c, "d/f", ct).ConfigureAwait(false) == null, "the file is gone");
                        await RefusedWithAsync(ApiErrorEnum.NotFound, () => stack.Namespace.RemoveAsync(c, "d/f", ct)).ConfigureAwait(false);
                        await stack.Namespace.RemoveDirectoryAsync(c, "d", ct).ConfigureAwait(false);
                        Check.True(await stack.Namespace.LookupAsync(c, "d", ct).ConfigureAwait(false) == null, "the folder is gone");
                        await RefusedWithAsync(ApiErrorEnum.NotFound, () => stack.Namespace.RemoveDirectoryAsync(c, "d", ct)).ConfigureAwait(false);

                        // OQ10: an implicit folder (only names under it) a file protocol empties stays, the same object, with a key of its
                        // own; an object delete that empties one takes it along.
                        await UnifiedStorageSuite.WriteAsync(stack, c, "i/j", "x", ct).ConfigureAwait(false);
                        FsEntry implicitFolder = (await stack.Namespace.LookupAsync(c, "i", ct).ConfigureAwait(false))!;
                        Check.Equal(FsEntryKindEnum.Directory, implicitFolder.Kind, "an implicit folder is a folder");
                        Check.True(implicitFolder.ObjectId > 0, "an implicit folder has an object ID");
                        Check.False(await HasKeyAsync(stack, c, "i/", ct).ConfigureAwait(false), "looking at it writes no key");
                        await stack.Namespace.RemoveAsync(c, "i/j", ct).ConfigureAwait(false);
                        FsEntry? kept = await stack.Namespace.LookupAsync(c, "i", ct).ConfigureAwait(false);
                        Check.True(kept != null, "the folder stays when a file protocol removes its last name");
                        Check.Equal(implicitFolder.ObjectId, kept!.ObjectId, "it is the same object");
                        Check.True(await HasKeyAsync(stack, c, "i/", ct).ConfigureAwait(false), "it has a key of its own now");
                        await stack.Namespace.RemoveDirectoryAsync(c, "i", ct).ConfigureAwait(false);
                        Check.True(await stack.Namespace.LookupAsync(c, "i", ct).ConfigureAwait(false) == null, "rmdir removes it");

                        await UnifiedStorageSuite.WriteAsync(stack, c, "m/n", "x", ct).ConfigureAwait(false);
                        long moved = (await stack.Namespace.LookupAsync(c, "m", ct).ConfigureAwait(false))!.ObjectId;
                        await stack.Namespace.RenameAsync(c, "m/n", "n", false, ct).ConfigureAwait(false);
                        Check.Equal(moved, (await stack.Namespace.LookupAsync(c, "m", ct).ConfigureAwait(false))?.ObjectId ?? 0, "a rename that empties a folder leaves it");
                        Check.True(await HasKeyAsync(stack, c, "m/", ct).ConfigureAwait(false), "with a key of its own");

                        await UnifiedStorageSuite.WriteAsync(stack, c, "o/p/q", "x", ct).ConfigureAwait(false);
                        Check.True(await stack.Namespace.LookupAsync(c, "o/p", ct).ConfigureAwait(false) != null, "both folders exist");
                        await stack.Deletes.DeleteAsync(c, "o/p/q", ct).ConfigureAwait(false);
                        Check.True(await stack.Namespace.LookupAsync(c, "o/p", ct).ConfigureAwait(false) == null, "an object delete takes the folder it empties");
                        Check.True(await stack.Namespace.LookupAsync(c, "o", ct).ConfigureAwait(false) == null, "and the one above");

                        // A folder that loses its key while names are under it is implicit again, the same object.
                        await stack.Namespace.CreateAsync(c, "r", new FsCreateRequest { Kind = FsEntryKindEnum.Directory }, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "r/s", "x", ct).ConfigureAwait(false);
                        long explicitId = (await stack.Namespace.LookupAsync(c, "r", ct).ConfigureAwait(false))!.ObjectId;
                        await stack.Deletes.DeleteAsync(c, "r/", ct).ConfigureAwait(false);
                        Check.Equal(explicitId, (await stack.Namespace.LookupAsync(c, "r", ct).ConfigureAwait(false))?.ObjectId ?? 0, "the folder without its key is the same object");
                    }),

                    DbTest.StackCase(SuiteId, "LinkLimit", "FP6.8: Files.MaxLinkCount holds for links made at the same moment", (stack, ct) => LinkLimitAsync(new ServiceStack[] { stack }, ct)),
                    DurableNodePair.Case(SuiteId, "LinkLimitTwoNodes", "FP6.8: Files.MaxLinkCount holds for links made at the same moment on two controllers", (n, ct) => LinkLimitAsync(new ServiceStack[] { n.Stack1, n.Stack2 }, ct)),

                    DbTest.StackCase(SuiteId, "HardLinks", "A hard link is one more name of the same object; removing one name keeps the other (FP3.5)", async (stack, ct) =>
                    {
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "a", "shared", ct).ConfigureAwait(false);
                        await stack.Namespace.CreateAsync(c, "d", new FsCreateRequest { Kind = FsEntryKindEnum.Directory }, ct).ConfigureAwait(false);
                        FsEntry first = (await stack.Namespace.LookupAsync(c, "a", ct).ConfigureAwait(false))!;
                        FsEntry second = await stack.Namespace.LinkAsync(c, "a", "d/b", ct).ConfigureAwait(false);
                        Check.Equal(first.ObjectId, second.ObjectId, "both names refer to one object");
                        Check.Equal("shared", await ReadTextAsync(stack, c, "d/b", ct).ConfigureAwait(false), "the new name reads the content");
                        await RefusedWithAsync(ApiErrorEnum.AlreadyExists, () => stack.Namespace.LinkAsync(c, "a", "d/b", ct)).ConfigureAwait(false);
                        await RefusedWithAsync(ApiErrorEnum.IsADirectory, () => stack.Namespace.LinkAsync(c, "d", "e", ct)).ConfigureAwait(false);
                        Check.Equal(2, await LinkCountAsync(stack, c, "a", ct).ConfigureAwait(false), "nlink counts both names");
                        Check.Equal(2, await LinkCountAsync(stack, c, "d/b", ct).ConfigureAwait(false), "nlink, the other name");

                        // FP3.12: a write through one name is the object's, so every name reads it; so are its attributes.
                        await UnifiedStorageSuite.WriteAsync(stack, c, "d/b", "rewritten", ct).ConfigureAwait(false);
                        Check.Equal("rewritten", await ReadTextAsync(stack, c, "a", ct).ConfigureAwait(false), "a write through one name shows through the other");
                        Check.Equal(first.ObjectId, (await stack.Namespace.LookupAsync(c, "a", ct).ConfigureAwait(false))!.ObjectId, "still one object");
                        await stack.Namespace.SetAttributesAsync(c, "a", new PepperX.Core.Models.FileAttributes { Mode = "0640" }, ct).ConfigureAwait(false);
                        ObjectMetadata linked = (await stack.Reads.ReadMetadataAsync(c, "d/b", ct).ConfigureAwait(false))!;
                        Check.Equal(Convert.ToInt32("640", 8), linked.Posix!.Mode, "the attributes are shared");

                        // A structured value and a folder cannot have another name.
                        PepperX.Core.DataTypes.IDataTypeEngine engine = stack.DataTypes ?? stack.CreateEngine();
                        PepperX.Core.Models.Container container = (await stack.Db.Containers.ReadByNameAsync(c, ct).ConfigureAwait(false))!;
                        PepperX.Core.DataTypes.Engine.DataTypeContext context = new PepperX.Core.DataTypes.Engine.DataTypeContext(new PepperX.Core.DataTypes.Engine.DataTypeContainer(container.Id, container.Name));
                        await engine.HashSetAsync(context, new PepperX.Core.DataTypes.Hashes.HashSetRequest { Key = "h", Fields = new List<PepperX.Core.DataTypes.Envelopes.HashFieldEntry> { new PepperX.Core.DataTypes.Envelopes.HashFieldEntry(System.Text.Encoding.UTF8.GetBytes("f"), System.Text.Encoding.UTF8.GetBytes("v")) } }, ct).ConfigureAwait(false);
                        await RefusedWithAsync(ApiErrorEnum.NotAFile, () => stack.Namespace.LinkAsync(c, "h", "h2", ct)).ConfigureAwait(false);

                        await stack.Namespace.RemoveAsync(c, "a", ct).ConfigureAwait(false);
                        Check.True(await stack.Namespace.LookupAsync(c, "a", ct).ConfigureAwait(false) == null, "the first name is gone");
                        Check.Equal("rewritten", await ReadTextAsync(stack, c, "d/b", ct).ConfigureAwait(false), "the other name keeps the object");
                        Check.Equal(1, await LinkCountAsync(stack, c, "d/b", ct).ConfigureAwait(false), "nlink after one name went");
                        await stack.Namespace.RemoveAsync(c, "d/b", ct).ConfigureAwait(false);
                        Check.True(await stack.Namespace.LookupAsync(c, "d/b", ct).ConfigureAwait(false) == null, "the last name deletes the object");
                    }),

                    DbTest.StackCase(SuiteId, "RenameFile", "Rename moves a file's name; the object, its content, and its ID stay (FP3.6)", async (stack, ct) =>
                    {
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "a/x", "one", ct).ConfigureAwait(false);
                        FsEntry before = (await stack.Namespace.LookupAsync(c, "a/x", ct).ConfigureAwait(false))!;
                        FsEntry after = await stack.Namespace.RenameAsync(c, "a/x", "y", false, ct).ConfigureAwait(false);
                        Check.Equal(before.ObjectId, after.ObjectId, "same object");
                        Check.Equal(before.EntryId, after.EntryId, "same entry");
                        Check.Equal("one", await ReadTextAsync(stack, c, "y", ct).ConfigureAwait(false), "content under the new name");
                        Check.True(await stack.Namespace.LookupAsync(c, "a/x", ct).ConfigureAwait(false) == null, "the old name is gone");
                        await UnifiedStorageSuite.WriteAsync(stack, c, "y", "two", ct).ConfigureAwait(false);
                        Check.Equal(before.ObjectId, (await stack.Namespace.LookupAsync(c, "y", ct).ConfigureAwait(false))!.ObjectId, "a write to the new name continues the object");
                        Check.Equal("two", await ReadTextAsync(stack, c, "y", ct).ConfigureAwait(false), "rewritten");
                    }),

                    DbTest.StackCase(SuiteId, "RenameDirectory", "Renaming a folder moves everything under it, and listings show the new keys at once (FP3.6, FP3.7)", async (stack, ct) =>
                    {
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "d/1", "1", ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "d/2", "2", ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "d/sub/3", "3", ct).ConfigureAwait(false);
                        await stack.Namespace.CreateAsync(c, "e", new FsCreateRequest { Kind = FsEntryKindEnum.Directory }, ct).ConfigureAwait(false);
                        await stack.Namespace.RenameAsync(c, "d", "e/d2", false, ct).ConfigureAwait(false);
                        Check.Equal("3", await ReadTextAsync(stack, c, "e/d2/sub/3", ct).ConfigureAwait(false), "a deep name moved");
                        Check.True(await stack.Namespace.LookupAsync(c, "d", ct).ConfigureAwait(false) == null, "the old folder is gone");
                        Check.Equal("e/,e/d2/1,e/d2/2,e/d2/sub/3", String.Join(",", await ListAllAsync(stack, c, "e/", ct).ConfigureAwait(false)), "listing under the new folder");
                        Check.Equal(String.Empty, String.Join(",", await ListAllAsync(stack, c, "d/", ct).ConfigureAwait(false)), "nothing under the old folder");
                        Check.Equal("e/,e/d2/1,e/d2/2,e/d2/sub/3", String.Join(",", await ListAllAsync(stack, c, null, ct).ConfigureAwait(false)), "whole container");
                    }),

                    DbTest.StackCase(SuiteId, "RenameRefusals", "Rename refuses a cycle, a taken name, a missing folder; replace takes a file or an empty folder (FP3.6)", async (stack, ct) =>
                    {
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "d/sub/f", "x", ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "g", "g", ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "h", "h", ct).ConfigureAwait(false);
                        await RefusedWithAsync(ApiErrorEnum.RenameCycle, () => stack.Namespace.RenameAsync(c, "d", "d/sub/x", false, ct)).ConfigureAwait(false);
                        await RefusedWithAsync(ApiErrorEnum.AlreadyExists, () => stack.Namespace.RenameAsync(c, "g", "h", false, ct)).ConfigureAwait(false);
                        await RefusedWithAsync(ApiErrorEnum.NotFound, () => stack.Namespace.RenameAsync(c, "g", "none/g", false, ct)).ConfigureAwait(false);
                        await RefusedWithAsync(ApiErrorEnum.NotADirectory, () => stack.Namespace.RenameAsync(c, "g", "h/g", false, ct)).ConfigureAwait(false);
                        await RefusedWithAsync(ApiErrorEnum.NotFound, () => stack.Namespace.RenameAsync(c, "none", "z", false, ct)).ConfigureAwait(false);
                        await RefusedWithAsync(ApiErrorEnum.IsADirectory, () => stack.Namespace.RenameAsync(c, "g", "d", true, ct)).ConfigureAwait(false);
                        await stack.Namespace.RenameAsync(c, "g", "h", true, ct).ConfigureAwait(false);
                        Check.Equal("g", await ReadTextAsync(stack, c, "h", ct).ConfigureAwait(false), "replace took the target's name");
                        await stack.Namespace.CreateAsync(c, "empty", new FsCreateRequest { Kind = FsEntryKindEnum.Directory }, ct).ConfigureAwait(false);
                        await RefusedWithAsync(ApiErrorEnum.NotEmpty, () => stack.Namespace.RenameAsync(c, "empty", "d", true, ct)).ConfigureAwait(false);
                        await stack.Namespace.RenameAsync(c, "d", "empty", true, ct).ConfigureAwait(false);
                        Check.Equal("x", await ReadTextAsync(stack, c, "empty/sub/f", ct).ConfigureAwait(false), "a folder replaced an empty folder");
                    }),

                    DbTest.StackCase(SuiteId, "RenameReplaceAtomic", "Memory mode: a rename that replaces a file or an empty folder never shows neither name (FP3.12, F25)", async (stack, ct) =>
                    {
                        if (!(stack.Db.Namespace is PepperX.Core.Database.Memory.MemoryNamespaceMethods)) return;
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "t", "first", ct).ConfigureAwait(false);
                        int missing = 0;
                        int reads = 0;
                        using (CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(ct))
                        {
                            Task reader = Task.Run(async () =>
                            {
                                while (!stop.IsCancellationRequested)
                                {
                                    if (await stack.Namespace.LookupAsync(c, "t", ct).ConfigureAwait(false) == null) Interlocked.Increment(ref missing);
                                    Interlocked.Increment(ref reads);
                                }
                            });
                            for (int i = 0; i < _ReplaceRounds; i++)
                            {
                                string source = "s" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                                await UnifiedStorageSuite.WriteAsync(stack, c, source, source, ct).ConfigureAwait(false);
                                await stack.Namespace.RenameAsync(c, source, "t", true, ct).ConfigureAwait(false);
                            }
                            stop.Cancel();
                            await reader.ConfigureAwait(false);
                        }
                        Check.Equal(0, missing, "lookups that saw neither name, of " + reads);
                        Check.Equal("s" + (_ReplaceRounds - 1).ToString(System.Globalization.CultureInfo.InvariantCulture), await ReadTextAsync(stack, c, "t", ct).ConfigureAwait(false), "the last source holds the name");

                        // A folder replaces an empty folder in the same step; its history moves with it in a versioned container.
                        await UnifiedStorageSuite.WriteAsync(stack, c, "f/a", "a", ct).ConfigureAwait(false);
                        await stack.Namespace.CreateAsync(c, "g", new FsCreateRequest { Kind = FsEntryKindEnum.Directory }, ct).ConfigureAwait(false);
                        await stack.Namespace.RenameAsync(c, "f", "g", true, ct).ConfigureAwait(false);
                        Check.Equal("a", await ReadTextAsync(stack, c, "g/a", ct).ConfigureAwait(false), "the folder took the name");
                        Check.Equal("g/a,t", String.Join(",", await ListAllAsync(stack, c, null, ct).ConfigureAwait(false)), "no trace of the empty folder or the old name");

                        // A linked name renamed stays linked; renaming onto another name of the same object changes nothing.
                        FsEntry linked = await stack.Namespace.LinkAsync(c, "t", "u", ct).ConfigureAwait(false);
                        await stack.Namespace.RenameAsync(c, "u", "g/u", false, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "t", "through t", ct).ConfigureAwait(false);
                        Check.Equal("through t", await ReadTextAsync(stack, c, "g/u", ct).ConfigureAwait(false), "the renamed link still shows writes");
                        await stack.Namespace.RenameAsync(c, "g/u", "t", true, ct).ConfigureAwait(false);
                        Check.Equal(linked.ObjectId, (await stack.Namespace.LookupAsync(c, "g/u", ct).ConfigureAwait(false))!.ObjectId, "both names stay");
                    }),

                    DbTest.StackCase(SuiteId, "RenameLargeFolder", "Memory mode renames a folder of many names in one pass; set PEPPERX_RENAME_SIZES to time larger ones (FP3.12)", async (stack, ct) =>
                    {
                        if (!(stack.Db.Namespace is PepperX.Core.Database.Memory.MemoryNamespaceMethods)) return;
                        string? sizes = Environment.GetEnvironmentVariable("PEPPERX_RENAME_SIZES");
                        List<int> counts = new List<int>();
                        foreach (string size in (String.IsNullOrEmpty(sizes) ? _DefaultRenameSize.ToString(System.Globalization.CultureInfo.InvariantCulture) : sizes).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                            counts.Add(Int32.Parse(size, System.Globalization.CultureInfo.InvariantCulture));
                        foreach (int count in counts)
                        {
                            string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                            for (int i = 0; i < count; i++)
                            {
                                string name = "big/" + (i % _RenameFanOut).ToString(System.Globalization.CultureInfo.InvariantCulture) + "/" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                                await UnifiedStorageSuite.WriteAsync(stack, c, name, "x", ct).ConfigureAwait(false);
                            }
                            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
                            await stack.Namespace.RenameAsync(c, "big", "moved", false, ct).ConfigureAwait(false);
                            clock.Stop();
                            Console.WriteLine("RenameLargeFolder: " + count + " descendants renamed in " + clock.Elapsed.TotalMilliseconds.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + " ms");
                            Check.True(await stack.Namespace.LookupAsync(c, "big", ct).ConfigureAwait(false) == null, "the old folder is gone");
                            Check.Equal("x", await ReadTextAsync(stack, c, "moved/0/0", ct).ConfigureAwait(false), "a moved name reads");
                            int expected = (count + _RenameFanOut - 1) / _RenameFanOut;
                            Check.Equal(expected, (await ListAllAsync(stack, c, "moved/0/", ct).ConfigureAwait(false)).Count, "listing under the new name");
                            await stack.Containers.DeleteAsync(c, true, ct).ConfigureAwait(false);
                        }
                    }),

                    DbTest.StackCase(SuiteId, "ReadDirectoryPages", "Readdir pages with stable cookies while the folder changes (FP3.7)", async (stack, ct) =>
                    {
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        foreach (string n in new[] { "p/a", "p/b", "p/c/x", "p/d", "p/e" }) await UnifiedStorageSuite.WriteAsync(stack, c, n, n, ct).ConfigureAwait(false);
                        EnumerationResult<FsEntry> first = await stack.Namespace.ReadDirectoryAsync(c, "p", null, 2, ct).ConfigureAwait(false);
                        Check.Equal(2, first.Objects.Count, "first page");
                        Check.False(first.EndOfResults, "more to come");
                        List<string> names = new List<string>();
                        foreach (FsEntry e in first.Objects) names.Add(e.Name);
                        // A name added and one renamed meanwhile never moves the others.
                        await UnifiedStorageSuite.WriteAsync(stack, c, "p/f", "f", ct).ConfigureAwait(false);
                        string? next = first.ContinuationToken;
                        while (next != null)
                        {
                            EnumerationResult<FsEntry> page = await stack.Namespace.ReadDirectoryAsync(c, "p", next, 2, ct).ConfigureAwait(false);
                            foreach (FsEntry e in page.Objects) names.Add(e.Name);
                            next = page.EndOfResults ? null : page.ContinuationToken;
                        }
                        names.Sort(StringComparer.Ordinal);
                        Check.Equal("a,b,c,d,e,f", String.Join(",", names), "every name once");
                        EnumerationResult<FsEntry> root = await stack.Namespace.ReadDirectoryAsync(c, String.Empty, null, 10, ct).ConfigureAwait(false);
                        Check.Equal(1, root.Objects.Count, "the root holds p");
                        Check.Equal(FsEntryKindEnum.Directory, root.Objects[0].Kind, "p is a folder");
                        await RefusedWithAsync(ApiErrorEnum.NotADirectory, () => stack.Namespace.ReadDirectoryAsync(c, "p/a", null, 10, ct)).ConfigureAwait(false);
                    }),

                    DbTest.StackCase(SuiteId, "ScanAfterRename", "SCAN over the entry tree returns the keys a rename gave (FP3.7)", async (stack, ct) =>
                    {
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        for (int i = 0; i < 25; i++) await UnifiedStorageSuite.WriteAsync(stack, c, "s/k" + i.ToString("D2", System.Globalization.CultureInfo.InvariantCulture), "v", ct).ConfigureAwait(false);
                        await stack.Namespace.RenameAsync(c, "s", "t", false, ct).ConfigureAwait(false);
                        PepperX.Core.DataTypes.IDataTypeEngine engine = stack.DataTypes ?? stack.CreateEngine();
                        PepperX.Core.Models.Container container = (await stack.Db.Containers.ReadByNameAsync(c, ct).ConfigureAwait(false))!;
                        PepperX.Core.DataTypes.Engine.DataTypeContext context = new PepperX.Core.DataTypes.Engine.DataTypeContext(new PepperX.Core.DataTypes.Engine.DataTypeContainer(container.Id, container.Name));
                        HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                        ulong cursor = 0;
                        do
                        {
                            PepperX.Core.DataTypes.KeySpace.KeyScanResult page = await engine.KeyScanAsync(context, new PepperX.Core.DataTypes.KeySpace.KeyScanRequest { Cursor = cursor, Count = 7 }, ct).ConfigureAwait(false);
                            foreach (string k in page.Keys) seen.Add(k);
                            cursor = page.NextCursor;
                        }
                        while (cursor != 0);
                        Check.Equal(25, seen.Count, "every key once");
                        foreach (string k in seen) Check.True(k.StartsWith("t/", StringComparison.Ordinal), "new key: " + k);
                    }),

                    DbTest.StackCase(SuiteId, "SetAttributes", "Setattr changes a file's mode and owner, and gives an implicit folder its own key (FP3.8)", async (stack, ct) =>
                    {
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "d/f", "x", ct).ConfigureAwait(false);
                        Extent file = await stack.Namespace.SetAttributesAsync(c, "d/f", new PepperX.Core.Models.FileAttributes { Mode = "0600", Uid = 1000 }, ct).ConfigureAwait(false);
                        Check.Equal(Convert.ToInt32("600", 8), file.Posix!.Mode, "file mode");
                        Check.Equal(1000L, file.Posix!.Uid, "file owner");
                        Check.Equal("x", await ReadTextAsync(stack, c, "d/f", ct).ConfigureAwait(false), "content unchanged");
                        Extent folder = await stack.Namespace.SetAttributesAsync(c, "d", new PepperX.Core.Models.FileAttributes { Mode = "0700" }, ct).ConfigureAwait(false);
                        Check.Equal(Convert.ToInt32("700", 8), folder.Posix!.Mode, "folder mode");
                        Check.Equal("d/", folder.Key, "the folder's own key");
                        Check.Equal("x", await ReadTextAsync(stack, c, "d/f", ct).ConfigureAwait(false), "the folder's file is still there");
                        await RefusedWithAsync(ApiErrorEnum.NotFound, () => stack.Namespace.SetAttributesAsync(c, "none", new PepperX.Core.Models.FileAttributes { Mode = "0600" }, ct)).ConfigureAwait(false);
                    }),

                    DbTest.StackCase(SuiteId, "RootFolderAttributes", "The container root's mtime and ctime move when a name in it is created, linked, renamed, or removed, and its attributes can be set (FP3.12)", async (stack, ct) =>
                    {
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                        Check.True(await stack.Db.Namespace!.ReadRootAttributesAsync(cid, ct).ConfigureAwait(false) == null, "a new container's root has its defaults and no row");

                        DateTime before = DateTime.UtcNow.AddSeconds(-1);
                        await stack.Namespace.CreateAsync(c, "top.txt", new FsCreateRequest { Kind = FsEntryKindEnum.File }, ct).ConfigureAwait(false);
                        FsRootAttributes? created = await stack.Db.Namespace.ReadRootAttributesAsync(cid, ct).ConfigureAwait(false);
                        Check.True(created != null && created.ModifiedUtc >= before && created.ChangedUtc >= before, "create moved the root's times");
                        Check.Equal(1L, created!.ChangeCounter, "one change");

                        // A name created below the root leaves it alone; a rename, link, and remove in the root move it.
                        await stack.Namespace.CreateAsync(c, "docs", new FsCreateRequest { Kind = FsEntryKindEnum.Directory }, ct).ConfigureAwait(false);
                        long afterFolder = (await stack.Db.Namespace.ReadRootAttributesAsync(cid, ct).ConfigureAwait(false))!.ChangeCounter;
                        await stack.Namespace.CreateAsync(c, "docs/inner.txt", new FsCreateRequest { Kind = FsEntryKindEnum.File }, ct).ConfigureAwait(false);
                        Check.Equal(afterFolder, (await stack.Db.Namespace.ReadRootAttributesAsync(cid, ct).ConfigureAwait(false))!.ChangeCounter, "a name in a subfolder leaves the root");
                        await stack.Namespace.RenameAsync(c, "top.txt", "renamed.txt", false, ct).ConfigureAwait(false);
                        long afterRename = (await stack.Db.Namespace.ReadRootAttributesAsync(cid, ct).ConfigureAwait(false))!.ChangeCounter;
                        Check.True(afterRename > afterFolder, "rename in the root moved it");
                        await stack.Namespace.LinkAsync(c, "renamed.txt", "linked.txt", ct).ConfigureAwait(false);
                        long afterLink = (await stack.Db.Namespace.ReadRootAttributesAsync(cid, ct).ConfigureAwait(false))!.ChangeCounter;
                        Check.True(afterLink > afterRename, "link in the root moved it");
                        await stack.Namespace.RemoveAsync(c, "linked.txt", ct).ConfigureAwait(false);
                        Check.True((await stack.Db.Namespace.ReadRootAttributesAsync(cid, ct).ConfigureAwait(false))!.ChangeCounter > afterLink, "remove in the root moved it");

                        // Setattr on the root: mode and owner change, times stay theirs unless given, the change time moves.
                        DateTime mtime = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
                        FsRootAttributes set = await stack.Namespace.SetRootAttributesAsync(c, new FileAttributes { Mode = "0750", Uid = 1001, ModifiedUtc = mtime }, ct).ConfigureAwait(false);
                        Check.Equal(Convert.ToInt32("750", 8), set.Mode!.Value, "mode");
                        Check.Equal(1001L, set.Uid!.Value, "owner");
                        Check.True(set.Gid == null, "group stays the container default");
                        Check.Equal(mtime, set.ModifiedUtc!.Value, "modification time as given");
                        Check.True(set.ChangedUtc >= before, "change time moved");
                        bool refused = false;
                        try
                        {
                            await stack.Namespace.SetRootAttributesAsync(c, new FileAttributes { LinkCount = 3 }, ct).ConfigureAwait(false);
                        }
                        catch (ArgumentException)
                        {
                            refused = true;
                        }
                        Check.True(refused, "a read-only attribute is refused");
                    }),

                    DbTest.StackCase(SuiteId, "HistoryFollowsRename", "A renamed object's versions and delete markers list under its new name (FP3.8)", async (stack, ct) =>
                    {
                        string c = DbTest.NewContainerName();
                        await stack.Containers.CreateAsync(new ContainerCreateRequest { Name = c }, ct).ConfigureAwait(false);
                        await stack.Containers.SetVersioningAsync(c, ContainerVersioningStateEnum.Enabled, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "d/v", "one", ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "d/v", "two", ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "d/gone", "g", ct).ConfigureAwait(false);
                        await stack.Deletes.DeleteAsync(c, "d/gone", ct).ConfigureAwait(false);
                        await stack.Namespace.RenameAsync(c, "d", "e", false, ct).ConfigureAwait(false);
                        ObjectVersionEnumerationResult versions = await stack.Reads.EnumerateVersionsAsync(c, new ObjectVersionEnumerationQuery(), ct).ConfigureAwait(false);
                        List<string> keys = new List<string>();
                        foreach (ObjectVersion v in versions.Versions) keys.Add(v.Key + (v.IsDeleteMarker ? "(marker)" : String.Empty));
                        Check.Equal("e/gone(marker),e/gone,e/v,e/v", String.Join(",", keys), "every version under the new names");
                        // A write to the deleted name continues its history: the same object.
                        await UnifiedStorageSuite.WriteAsync(stack, c, "e/gone", "back", ct).ConfigureAwait(false);
                        Check.Equal("back", await ReadTextAsync(stack, c, "e/gone", ct).ConfigureAwait(false), "written again");
                        ObjectVersionEnumerationResult after = await stack.Reads.EnumerateVersionsAsync(c, new ObjectVersionEnumerationQuery { Prefix = "e/gone" }, ct).ConfigureAwait(false);
                        Check.Equal(3, after.Versions.Count, "the history continues (two versions and the marker)");
                    }),

                    Http("RestInvalidKey", "REST refuses a key that cannot be a path with 400 InvalidKey and its context", async (server, ct) =>
                    {
                        await CreateContainerAsync(server, "nsrest", ct).ConfigureAwait(false);
                        using (StringContent body = new StringContent("x"))
                        {
                            HttpResponseMessage response = await server.Client.PutAsync("/v1.0/containers/nsrest/object?key=" + Uri.EscapeDataString("a//b"), body, ct).ConfigureAwait(false);
                            string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                            Check.Equal(400, (int)response.StatusCode, "status: " + text);
                            Check.True(text.Contains("\"InvalidKey\"", StringComparison.Ordinal), "error InvalidKey: " + text);
                            Check.True(text.Contains("EmptyPart", StringComparison.Ordinal), "context reason: " + text);
                        }
                    }),

                    Http("S3InvalidObjectName", "S3 refuses a key that cannot be a path with 400 InvalidObjectName", async (server, ct) =>
                    {
                        using (AmazonS3Client s3 = S3For(server))
                        {
                            await s3.PutBucketAsync("nss3", ct).ConfigureAwait(false);
                            try
                            {
                                await s3.PutObjectAsync(new PutObjectRequest { BucketName = "nss3", Key = "a/../b", ContentBody = "x" }, ct).ConfigureAwait(false);
                                Check.True(false, "the write was accepted");
                            }
                            catch (AmazonS3Exception ex)
                            {
                                Check.Equal(400, (int)ex.StatusCode, "status");
                                Check.Equal("InvalidObjectName", ex.ErrorCode, "code");
                            }
                            try
                            {
                                await s3.PutObjectAsync(new PutObjectRequest { BucketName = "nss3", Key = "dir/", ContentBody = "content" }, ct).ConfigureAwait(false);
                                Check.True(false, "content under a folder key was accepted");
                            }
                            catch (AmazonS3Exception ex)
                            {
                                Check.Equal("InvalidObjectName", ex.ErrorCode, "folder content code");
                            }
                            await s3.PutObjectAsync(new PutObjectRequest { BucketName = "nss3", Key = "dir/", ContentBody = String.Empty }, ct).ConfigureAwait(false);
                        }
                    }),

                    Http("SymlinkOverwrittenIsFile", "An S3 or RESP write of content to a symbolic link replaces it with an ordinary file (FP3.12)", async (server, ct) =>
                    {
                        string bucket = "nslink";
                        string resp = server.Settings!.Resp.ContainerPrefix + "0";
                        using (AmazonS3Client s3 = S3For(server))
                        using (RespPushClient client = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                        {
                            await s3.PutBucketAsync(bucket, ct).ConfigureAwait(false);
                            Check.Equal("+OK\r\n", await client.CommandAsync("SET", "seed", "x").ConfigureAwait(false), "the RESP container exists");
                            await using (NamespaceProbe names = await NamespaceProbe.OpenAsync(server, ct).ConfigureAwait(false))
                            {
                                // S3: a PutObject over a link, with and without a content type.
                                await names.LinkAsync(bucket, "l1", "target-one", ct).ConfigureAwait(false);
                                Check.Equal(FsEntryKindEnum.Symlink, await names.KindAsync(bucket, "l1", ct).ConfigureAwait(false), "l1 is a link");
                                await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "l1", ContentBody = "plain bytes" }, ct).ConfigureAwait(false);
                                Check.Equal(FsEntryKindEnum.File, await names.KindAsync(bucket, "l1", ct).ConfigureAwait(false), "S3 PutObject made l1 a file");
                                Check.True(await names.TargetAsync(bucket, "l1", ct).ConfigureAwait(false) == null, "l1 has no target");
                                await names.LinkAsync(bucket, "l2", "target-two", ct).ConfigureAwait(false);
                                await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "l2", ContentBody = "{}", ContentType = "application/json" }, ct).ConfigureAwait(false);
                                Check.Equal(FsEntryKindEnum.File, await names.KindAsync(bucket, "l2", ct).ConfigureAwait(false), "S3 PutObject with a content type made l2 a file");
                                GetObjectResponse read = await s3.GetObjectAsync(bucket, "l2", ct).ConfigureAwait(false);
                                Check.Equal("application/json", read.Headers.ContentType, "the new content type");
                                read.Dispose();

                                // RESP: SET and APPEND over a link.
                                await names.LinkAsync(resp, "r1", "target-three", ct).ConfigureAwait(false);
                                Check.Equal(FsEntryKindEnum.Symlink, await names.KindAsync(resp, "r1", ct).ConfigureAwait(false), "r1 is a link");
                                Check.Equal("+OK\r\n", await client.CommandAsync("SET", "r1", "value").ConfigureAwait(false), "SET over the link");
                                Check.Equal(FsEntryKindEnum.File, await names.KindAsync(resp, "r1", ct).ConfigureAwait(false), "RESP SET made r1 a file");
                                await names.LinkAsync(resp, "r2", "t", ct).ConfigureAwait(false);
                                Check.Equal(":2\r\n", await client.CommandAsync("APPEND", "r2", "x").ConfigureAwait(false), "APPEND to the link");
                                Check.Equal(FsEntryKindEnum.File, await names.KindAsync(resp, "r2", ct).ConfigureAwait(false), "RESP APPEND made r2 a file");
                                Check.Equal("$2\r\ntx\r\n", await client.CommandAsync("GET", "r2").ConfigureAwait(false), "the appended bytes");

                                // A change of attributes keeps a link a link.
                                await names.LinkAsync(resp, "r3", "t3", ct).ConfigureAwait(false);
                                Check.Equal(":1\r\n", await client.CommandAsync("EXPIRE", "r3", "1000").ConfigureAwait(false), "EXPIRE on the link");
                                Check.Equal(FsEntryKindEnum.Symlink, await names.KindAsync(resp, "r3", ct).ConfigureAwait(false), "an expiry does not make r3 a file");
                            }
                        }
                    }),

                    Http("RespInvalidKey", "RESP refuses a key that cannot be a path with ERR invalid key", async (server, ct) =>
                    {
                        using (RespPushClient client = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                        {
                            string reply = await client.CommandAsync("SET", "a//b", "x").ConfigureAwait(false);
                            Check.True(reply.StartsWith("-ERR invalid key 'a//b': it has an empty part", StringComparison.Ordinal), "SET: " + reply);
                            reply = await client.CommandAsync("HSET", "", "f", "v").ConfigureAwait(false);
                            Check.True(reply.StartsWith("-ERR invalid key '': ", StringComparison.Ordinal), "empty key: " + reply);
                            Check.Equal("+OK\r\n", await client.CommandAsync("SET", "file", "x").ConfigureAwait(false), "a file");
                            reply = await client.CommandAsync("SET", "file/inner", "x").ConfigureAwait(false);
                            Check.True(reply.StartsWith("-ERR invalid key 'file/inner': 'file' is a file", StringComparison.Ordinal), "inside a file: " + reply);
                            reply = await client.CommandAsync("RENAME", "file", "x/../y").ConfigureAwait(false);
                            Check.True(reply.StartsWith("-ERR invalid key", StringComparison.Ordinal), "RENAME to an invalid key: " + reply);
                            Check.Equal("$1\r\nx\r\n", await client.CommandAsync("GET", "file").ConfigureAwait(false), "the value stays");
                        }
                    })
                });
        }

        #endregion

        #region Private-Methods

        // Many callers link one file to as many new names at once; exactly the names the limit leaves room for are made.
        private static async Task LinkLimitAsync(ServiceStack[] nodes, CancellationToken ct)
        {
            const int limit = 10;
            const int callers = 40;
            string c = await UnifiedStorageSuite.NewContainerAsync(nodes[0], null, ct).ConfigureAwait(false);
            foreach (ServiceStack node in nodes) node.Settings.Files.MaxLinkCount = limit;
            await UnifiedStorageSuite.WriteAsync(nodes[0], c, "f", "limited", ct).ConfigureAwait(false);
            TaskCompletionSource go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            List<Task<bool>> links = new List<Task<bool>>();
            for (int i = 0; i < callers; i++)
            {
                ServiceStack node = nodes[i % nodes.Length];
                string name = "l" + i;
                links.Add(Task.Run(async () =>
                {
                    await go.Task.ConfigureAwait(false);
                    try
                    {
                        await node.Namespace.LinkAsync(c, "f", name, ct).ConfigureAwait(false);
                        return true;
                    }
                    catch (PepperXException ex) when (ex.ErrorType == ApiErrorEnum.TooManyLinks)
                    {
                        return false;
                    }
                }, ct));
            }
            go.SetResult();
            int made = 0;
            foreach (bool linked in await Task.WhenAll(links).ConfigureAwait(false)) made += linked ? 1 : 0;
            Check.Equal(limit - 1, made, "links made beside the first name");
            Check.Equal(limit, await LinkCountAsync(nodes[0], c, "f", ct).ConfigureAwait(false), "the link count");
            FsEntry entry = (await nodes[0].Namespace.LookupAsync(c, "f", ct).ConfigureAwait(false))!;
            string cid = await UnifiedStorageSuite.ContainerIdAsync(nodes[0], c, ct).ConfigureAwait(false);
            Check.Equal(limit, (await nodes[0].Db.Namespace!.NamesOfAsync(cid, entry.ObjectId, ct).ConfigureAwait(false)).Count, "the names");
        }

        private static async Task<bool> HasKeyAsync(ServiceStack stack, string container, string key, CancellationToken token)
        {
            Container found = (await stack.Db.Containers.ReadByNameAsync(container, token).ConfigureAwait(false))!;
            return await stack.Db.Extents.ReadActiveAsync(found.Id, key, token).ConfigureAwait(false) != null;
        }

        private static async Task RefusedAsync(ServiceStack stack, string container, string key, InvalidKeyReasonEnum reason, CancellationToken ct, string content = "x")
        {
            try
            {
                await UnifiedStorageSuite.WriteAsync(stack, container, key, content, ct).ConfigureAwait(false);
                Check.True(false, "key '" + key + "' was accepted");
            }
            catch (InvalidKeyException ex)
            {
                Check.Equal(reason, ex.Reason, "reason for '" + key + "'");
                Check.Equal(ApiErrorEnum.InvalidKey, ex.ErrorType, "error type");
                Check.Equal(400, ex.StatusCode, "status");
            }
        }

        // Every key of a container (or under a prefix) through the S3 listing path, in pages of three.
        private static async Task<List<string>> ListAllAsync(ServiceStack stack, string container, string? prefix, CancellationToken ct)
        {
            List<string> keys = new List<string>();
            string? after = null;
            while (true)
            {
                EnumerationQuery query = new EnumerationQuery { MaxResults = 3, Prefix = prefix, KeyAfter = after, Ordering = EnumerationOrderEnum.KeyAscending, IncludeTotals = false };
                EnumerationResult<ObjectMetadata> page = await stack.Search.EnumerateContainerAsync(container, query, ct).ConfigureAwait(false);
                foreach (ObjectMetadata m in page.Objects)
                {
                    keys.Add(m.Key);
                    after = m.Key;
                }
                if (page.EndOfResults || page.Objects.Count == 0) break;
            }
            return keys;
        }

        private static async Task RefusedWithAsync(ApiErrorEnum expected, Func<Task> action)
        {
            try
            {
                await action().ConfigureAwait(false);
                Check.True(false, "expected " + expected + ", but the operation succeeded");
            }
            catch (PepperXException ex)
            {
                Check.Equal(expected, ex.ErrorType, "error type: " + ex.Message);
            }
        }

        private static async Task CaseRefusedAsync(ServiceStack stack, string container, string key, CancellationToken ct)
        {
            try
            {
                await UnifiedStorageSuite.WriteAsync(stack, container, key, "x", ct).ConfigureAwait(false);
                Check.True(false, "key '" + key + "' was accepted");
            }
            catch (NameCaseConflictException ex)
            {
                Check.Equal(ApiErrorEnum.NameCaseConflict, ex.ErrorType, "error type for '" + key + "'");
                Check.Equal(409, ex.StatusCode, "status");
            }
        }

        private static async Task<int> LinkCountAsync(ServiceStack stack, string container, string key, CancellationToken ct)
        {
            ObjectMetadata metadata = (await stack.Reads.ReadMetadataAsync(container, key, ct).ConfigureAwait(false)) ?? throw new InvalidOperationException("No object at '" + key + "'.");
            return metadata.Posix?.LinkCount ?? 1;
        }

        private static async Task<string> ReadTextAsync(ServiceStack stack, string container, string key, CancellationToken ct)
        {
            return await UnifiedStorageSuite.ReadAllAsync(stack, container, key, ct).ConfigureAwait(false);
        }

        // A database of its own: the F20 plan reads every container.
        private static async Task FreshAsync(Func<ServiceStack, string, Task> body, CancellationToken ct)
        {
            string dbName = await PostgresTestFixture.CreateDatabaseAsync(ct).ConfigureAwait(false);
            string root = StorageTestHelper.NewRoot();
            try
            {
                await using (PepperX.Core.Database.IMetadataDatabaseDriver driver = await PepperX.Core.Database.MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(dbName), null, ct).ConfigureAwait(false))
                {
                    using (ServiceStack stack = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, null, ct).ConfigureAwait(false))
                    {
                        await body(stack, dbName).ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                StorageTestHelper.Cleanup(root);
                await PostgresTestFixture.DropDatabaseAsync(dbName, ct).ConfigureAwait(false);
            }
        }

        private static async Task<long> EntryCountAsync(ServiceStack stack, string containerId, CancellationToken ct)
        {
            return Convert.ToInt64(await DurableTestHelper.ScalarAsync(stack.Db, "SELECT count(*) FROM entries WHERE container_id = '" + containerId + "';", ct).ConfigureAwait(false));
        }

        // Rows as a 0.6.x database could hold them, written past the entry triggers.
        private static Task SeedOldKeysAsync(ServiceStack stack, string containerId, CancellationToken ct)
        {
            return DurableTestHelper.ExecAsync(stack.Db, "BEGIN; SELECT set_config('pepperx.ns_bulk', 'on', true); " +
                "INSERT INTO extents (id, container_id, object_key, state, size_bytes, sha256, storage_driver, storage_location) SELECT 'f20_' || @p0 || '_' || n, @p0, k, 'Active', s, '', 'Distributed', 'x' FROM (VALUES " +
                "(1, convert_to('a//b', 'UTF8'), 1), (2, convert_to('/lead', 'UTF8'), 1), (3, convert_to('p/./q', 'UTF8'), 1), (4, '\\x6e006c'::bytea, 1), " +
                "(5, convert_to('clash', 'UTF8'), 1), (6, convert_to('clash/x', 'UTF8'), 1), (7, convert_to('folder/', 'UTF8'), 0)) v(n, k, s); COMMIT;", ct, containerId);
        }

        private static void Expect(Dictionary<string, KeyRename> byOld, string oldKey, string newKey, KeyRenameRuleEnum rule)
        {
            Check.True(byOld.ContainsKey(oldKey), "'" + oldKey + "' is listed");
            Check.Equal(newKey, byOld[oldKey].NewKey, "new key of '" + oldKey + "'");
            Check.Equal(rule, byOld[oldKey].Rule, "rule of '" + oldKey + "'");
        }

        private static TestCaseDescriptor Http(string caseId, string displayName, Func<RestTestServer, CancellationToken, Task> body)
        {
            if (!PostgresTestFixture.IsAvailable() && TestTarget.Current != TestTargetEnum.Memory)
            {
                return new TestCaseDescriptor(SuiteId, caseId, displayName, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            }
            return new TestCaseDescriptor(SuiteId, caseId, displayName, async ct =>
            {
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, true, false, false, null, ct).ConfigureAwait(false))
                {
                    await body(server, ct).ConfigureAwait(false);
                }
            });
        }

        private static async Task CreateContainerAsync(RestTestServer server, string name, CancellationToken ct)
        {
            using (StringContent body = new StringContent("{\"Name\":\"" + name + "\"}", Encoding.UTF8, "application/json"))
            {
                HttpResponseMessage created = await server.Client.PutAsync("/v1.0/containers", body, ct).ConfigureAwait(false);
                Check.Equal(201, (int)created.StatusCode, "container created");
            }
        }

        private static AmazonS3Client S3For(RestTestServer server)
        {
            AmazonS3Config config = new AmazonS3Config
            {
                ServiceURL = server.S3ServiceUrl,
                ForcePathStyle = true,
                UseHttp = true,
                AuthenticationRegion = "us-west-1",
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
                MaxErrorRetry = 0
            };
            return new AmazonS3Client(new BasicAWSCredentials("pepperx", "pepperx"), config);
        }

        #endregion
    }
}
