namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.KeySpace;
    using PepperX.Core.Models;

    /// <summary>
    /// What a replaced file leaves in storage until the manifest records of its replacement are written (archive/FILE_PROTOCOLS_PLAN.md FP26).
    /// </summary>
    public static partial class ManifestRehydrationSuite
    {
        #region Private-Methods-Replaced

        private const string _Unneeded = "SELECT count(*) FROM extents e WHERE state IN ('Retained', 'Piece', 'Deleting') AND NOT EXISTS (SELECT 1 FROM content_pieces p WHERE p.extent_id = e.id);";

        private static async Task<long> CountAsync(ServiceStack stack, string sql, CancellationToken ct)
        {
            return Convert.ToInt64(await DurableTestHelper.ScalarAsync(stack.Db, sql, ct).ConfigureAwait(false));
        }

        private static async Task CleanAsync(ServiceStack stack, CancellationToken ct)
        {
            for (int i = 0; i < 2; i++) await stack.Janitor.RunOnceAsync(ct).ConfigureAwait(false);
        }

        // "whole" is one file, "edited" is a piece list. Their records and headers are in storage.
        private static async Task SeedAsync(ServiceStack stack, string c, string[] keys, CancellationToken ct)
        {
            foreach (string key in keys)
            {
                await UnifiedStorageSuite.WriteAsync(stack, c, key, key + " before", ct).ConfigureAwait(false);
                if (key.StartsWith("edited", StringComparison.Ordinal)) await UnifiedStorageSuite.WriteRangeAsync(stack, c, key, key.Length, " BEFORE", null, ct).ConfigureAwait(false);
            }
        }

        private static string Seeded(string key)
        {
            return key + (key.StartsWith("edited", StringComparison.Ordinal) ? " BEFORE" : " before");
        }

        private static async Task SaveAsync(ServiceStack stack, string c, string key, string content, CancellationToken ct)
        {
            await UnifiedStorageSuite.WriteRangeAsync(stack, c, key + ".tmp", 0, content, null, ct).ConfigureAwait(false);
            await stack.Namespace.RenameAsync(c, key + ".tmp", key, true, ct).ConfigureAwait(false);
        }

        private static Task ReplaceLinkedAsync(CancellationToken ct)
        {
            return DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                string[] keys = new string[] { "whole-kept", "whole-gone", "edited-kept", "edited-gone" };
                await SeedAsync(stack, c, keys, ct).ConfigureAwait(false);
                Dictionary<string, string> before = new Dictionary<string, string>();
                Dictionary<string, string> after = new Dictionary<string, string>();
                List<string> gone = new List<string>();
                foreach (string key in keys)
                {
                    await stack.Namespace.LinkAsync(c, key, key + "-2", ct).ConfigureAwait(false);
                    before[key] = Seeded(key);
                    after[key] = key + " after";
                    if (key.EndsWith("-kept", StringComparison.Ordinal)) before[key + "-2"] = after[key + "-2"] = Seeded(key);
                    else gone.Add(key + "-2");
                }
                await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
                await CleanAsync(stack, ct).ConfigureAwait(false);

                // The other name keeps the file for some; for the others it is deleted before the records are written.
                foreach (string key in keys) await SaveAsync(stack, c, key, after[key], ct).ConfigureAwait(false);
                foreach (string key in gone) await stack.Deletes.DeleteAsync(c, key, ct).ConfigureAwait(false);
                await CleanAsync(stack, ct).ConfigureAwait(false);
                await ExpectAfterLossAsync(root, cid, before, Array.ConvertAll(keys, k => k + ".tmp"), "while the records are queued", ct).ConfigureAwait(false);

                await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
                gone.AddRange(Array.ConvertAll(keys, k => k + ".tmp"));
                await ExpectAfterLossAsync(root, cid, after, gone.ToArray(), "once the records are written", ct).ConfigureAwait(false);
                await CleanAsync(stack, ct).ConfigureAwait(false);
                Check.Equal(0L, await CountAsync(stack, _Unneeded, ct).ConfigureAwait(false), "the replaced files are destroyed then");
            }, ct);
        }

        private static Task ReplaceChainAsync(CancellationToken ct)
        {
            return DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                string[] keys = new string[] { "whole", "edited" };
                string[] temporary = new string[] { "whole.tmp", "edited.tmp" };
                await SeedAsync(stack, c, keys, ct).ConfigureAwait(false);
                await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
                await CleanAsync(stack, ct).ConfigureAwait(false);

                Dictionary<string, string> before = new Dictionary<string, string>();
                Dictionary<string, string> after = new Dictionary<string, string>();
                foreach (string key in keys)
                {
                    before[key] = Seeded(key);
                    after[key] = key + " second";
                    await SaveAsync(stack, c, key, key + " first", ct).ConfigureAwait(false);
                    await SaveAsync(stack, c, key, after[key], ct).ConfigureAwait(false);
                }
                await CleanAsync(stack, ct).ConfigureAwait(false);
                await ExpectAfterLossAsync(root, cid, before, temporary, "while the records are queued", ct).ConfigureAwait(false);

                // Storage that takes no segment: nothing is freed, however often it is tried.
                for (int i = 0; i < 2; i++)
                {
                    await Check.ThrowsAsync<IOException>(() => stack.Db.Manifests!.DrainAsync(cid, 100, (segment, token) => throw new IOException("storage nodes unreachable"), ct), "the drain fails").ConfigureAwait(false);
                    await CleanAsync(stack, ct).ConfigureAwait(false);
                }
                await ExpectAfterLossAsync(root, cid, before, temporary, "after a drain that failed", ct).ConfigureAwait(false);

                await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
                await ExpectAfterLossAsync(root, cid, after, temporary, "once the records are written", ct).ConfigureAwait(false);
                await CleanAsync(stack, ct).ConfigureAwait(false);
                Check.Equal(0L, await CountAsync(stack, _Unneeded, ct).ConfigureAwait(false), "the replaced files are destroyed then");
            }, ct);
        }

        private static Task ReplaceByRespAsync(CancellationToken ct)
        {
            return DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                string[] keys = new string[] { "whole", "edited" };
                string[] temporary = new string[] { "whole.tmp", "edited.tmp" };
                await SeedAsync(stack, c, keys, ct).ConfigureAwait(false);
                await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
                await CleanAsync(stack, ct).ConfigureAwait(false);

                Dictionary<string, string> before = new Dictionary<string, string>();
                Dictionary<string, string> after = new Dictionary<string, string>();
                using PepperX.Core.Database.Postgresql.PostgresqlDataTypeEngine engine = stack.CreateEngine();
                DataTypeContext context = new DataTypeContext(new DataTypeContainer(cid, c, null));
                foreach (string key in keys)
                {
                    before[key] = Seeded(key);
                    after[key] = key + " after";
                    await UnifiedStorageSuite.WriteRangeAsync(stack, c, key + ".tmp", 0, after[key], null, ct).ConfigureAwait(false);
                    await engine.KeyRenameAsync(context, new KeyRenameRequest { Source = key + ".tmp", Destination = key }, ct).ConfigureAwait(false);
                }
                await CleanAsync(stack, ct).ConfigureAwait(false);
                await ExpectAfterLossAsync(root, cid, before, temporary, "while the records are queued", ct).ConfigureAwait(false);

                await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
                await ExpectAfterLossAsync(root, cid, after, temporary, "once the records are written", ct).ConfigureAwait(false);
                await CleanAsync(stack, ct).ConfigureAwait(false);
                Check.Equal(0L, await CountAsync(stack, _Unneeded, ct).ConfigureAwait(false), "the replaced files are destroyed then");
            }, ct);
        }

        private static Task ReplaceCopiedAsync(CancellationToken ct)
        {
            return DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                string[] sources = new string[] { "whole-source", "edited-source" };
                await SeedAsync(stack, c, sources, ct).ConfigureAwait(false);
                await UnifiedStorageSuite.WriteAsync(stack, c, "saved", "saved before", ct).ConfigureAwait(false);
                Dictionary<string, string> before = new Dictionary<string, string>();
                Dictionary<string, string> after = new Dictionary<string, string>();
                foreach (string source in sources)
                {
                    foreach (string kind in new string[] { "-written", "-renamed" })
                    {
                        string target = source + kind;
                        await UnifiedStorageSuite.WriteAsync(stack, c, target, "x", ct).ConfigureAwait(false);
                        long from = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, source, ct).ConfigureAwait(false);
                        long to = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, target, ct).ConfigureAwait(false);
                        await stack.FileData.CopyAsync(from, 0, to, 0, 0, ct).ConfigureAwait(false);
                        before[target] = Seeded(source);
                        after[target] = "0123456789 0123456789 0123456789";
                    }
                    await stack.Deletes.DeleteAsync(c, source, ct).ConfigureAwait(false);
                }
                await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
                await CleanAsync(stack, ct).ConfigureAwait(false);
                await ExpectAfterLossAsync(root, cid, before, sources, "after the copy", ct).ConfigureAwait(false);

                // The data the copies name was written for objects that are gone.
                foreach (string target in after.Keys)
                {
                    if (target.EndsWith("-renamed", StringComparison.Ordinal)) await SaveAsync(stack, c, target, after[target], ct).ConfigureAwait(false);
                    else await UnifiedStorageSuite.WriteRangeAsync(stack, c, target, 0, after[target], null, ct).ConfigureAwait(false);
                }
                await CleanAsync(stack, ct).ConfigureAwait(false);
                await ExpectAfterLossAsync(root, cid, before, sources, "while the records are queued", ct).ConfigureAwait(false);

                await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
                await ExpectAfterLossAsync(root, cid, after, sources, "once the records are written", ct).ConfigureAwait(false);
                await CleanAsync(stack, ct).ConfigureAwait(false);
                Check.Equal(0L, await CountAsync(stack, _Unneeded, ct).ConfigureAwait(false), "the replaced files are destroyed then");
            }, ct);
        }

        private static Task ReplaceWaitEndsAsync(CancellationToken ct)
        {
            return DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string[] keys = new string[] { "whole", "edited", "whole-deleted", "edited-deleted" };
                await SeedAsync(stack, c, keys, ct).ConfigureAwait(false);
                await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
                await CleanAsync(stack, ct).ConfigureAwait(false);

                // A delete replaces nothing, and neither does a rename to a name that is free: neither waits for the writer.
                foreach (string key in new string[] { "whole-deleted", "edited-deleted" }) await stack.Deletes.DeleteAsync(c, key, ct).ConfigureAwait(false);
                await stack.Namespace.RenameAsync(c, "whole", "whole-moved", true, ct).ConfigureAwait(false);
                await CleanAsync(stack, ct).ConfigureAwait(false);
                Check.Equal(0L, await CountAsync(stack, _Unneeded, ct).ConfigureAwait(false), "deleted files are destroyed while their records are queued");
                Check.Equal(0L, await CountAsync(stack, "SELECT count(*) FROM manifest_waits;", ct).ConfigureAwait(false), "nothing waits");

                // What waited for a file that is deleted then waits no longer, also with one replaced in between.
                foreach (string key in new string[] { "whole-short", "edited-short" })
                {
                    await SeedAsync(stack, c, new string[] { key }, ct).ConfigureAwait(false);
                    await SaveAsync(stack, c, key, "first", ct).ConfigureAwait(false);
                    await SaveAsync(stack, c, key, "second", ct).ConfigureAwait(false);
                    await UnifiedStorageSuite.WriteRangeAsync(stack, c, key, 0, "SEC", null, ct).ConfigureAwait(false);
                    await CleanAsync(stack, ct).ConfigureAwait(false);
                    Check.True(await CountAsync(stack, _Unneeded, ct).ConfigureAwait(false) > 0, "the replaced files are kept");
                    await stack.Deletes.DeleteAsync(c, key, ct).ConfigureAwait(false);
                    await CleanAsync(stack, ct).ConfigureAwait(false);
                    Check.Equal(0L, await CountAsync(stack, _Unneeded, ct).ConfigureAwait(false), "and are destroyed with the file, without the writer");
                }

                await SaveAsync(stack, c, "whole-moved", "after", ct).ConfigureAwait(false);
                await SaveAsync(stack, c, "edited", "after", ct).ConfigureAwait(false);
                await CleanAsync(stack, ct).ConfigureAwait(false);
                Check.True(await CountAsync(stack, _Unneeded, ct).ConfigureAwait(false) > 0, "the replaced files are kept");
                Check.True(await CountAsync(stack, "SELECT count(*) FROM manifest_waits;", ct).ConfigureAwait(false) > 0, "they wait");

                // The container goes while its records are still queued.
                await stack.Containers.DeleteAsync(c, true, ct).ConfigureAwait(false);
                await CleanAsync(stack, ct).ConfigureAwait(false);
                Check.Equal(0L, await CountAsync(stack, "SELECT count(*) FROM extents;", ct).ConfigureAwait(false), "every file of the deleted container is destroyed");
                Check.Equal(0L, await CountAsync(stack, "SELECT count(*) FROM manifest_waits;", ct).ConfigureAwait(false), "and nothing waits any more");
            }, ct);
        }

        #endregion
    }
}
