namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// Reference accounting of the unified storage model (archive/FILE_PROTOCOLS_PLAN.md FP1.4): an extent is held while any piece,
    /// version, snapshot entry, backup, or restored row references a range of it, and released once nothing does. Durable
    /// cases look at rows; the Memory target checks that content survives the same histories.
    /// </summary>
    public static class ContentReferenceSuite
    {
        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: "ContentReference",
                displayName: "Content reference accounting",
                cases: new List<TestCaseDescriptor>
                {
                    DbTest.StackCase("ContentReference", "PieceHoldsExtent", "A replaced extent a piece names is retained, not destroyed, and released after the object goes", async (stack, ct) =>
                    {
                        string container = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        string containerId = await UnifiedStorageSuite.ContainerIdAsync(stack, container, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, container, "o", "abcdefghij", ct).ConfigureAwait(false);
                        Extent original = (await stack.Db.Extents.ReadActiveAsync(containerId, "o", ct).ConfigureAwait(false))!;
                        await UnifiedStorageSuite.WriteRangeAsync(stack, container, "o", 4, "XY", null, ct).ConfigureAwait(false);

                        if (stack.Target == TestTargetEnum.Durable)
                        {
                            Check.True(await WaitForStateAsync(stack, original.Id, "Retained", ct).ConfigureAwait(false), "the replaced extent is retained while pieces name it");
                            await stack.Janitor.RunOnceAsync(ct).ConfigureAwait(false);
                            Check.Equal("Retained", await StateAsync(stack, original.Id, ct).ConfigureAwait(false) ?? "gone", "the janitor keeps it");
                        }
                        Check.Equal("abcdXYghij", await UnifiedStorageSuite.ReadAllAsync(stack, container, "o", ct).ConfigureAwait(false), "content reads after the janitor ran");

                        Check.True(await stack.Deletes.DeleteAsync(container, "o", ct).ConfigureAwait(false), "deleted");
                        if (stack.Target == TestTargetEnum.Durable)
                        {
                            Check.True(await TestWait.UntilAsync(async () =>
                            {
                                await stack.Janitor.RunOnceAsync(ct).ConfigureAwait(false);
                                return await StateAsync(stack, original.Id, ct).ConfigureAwait(false) == null
                                    && await CountAsync(stack, "SELECT count(*) FROM extents WHERE container_id = @p0 AND state = 'Piece';", ct, containerId).ConfigureAwait(false) == 0;
                            }, ct).ConfigureAwait(false), "the extent and the data extents are released once the object is gone");
                            Check.Equal(0L, await CountAsync(stack, "SELECT count(*) FROM content_pieces p JOIN extents e ON e.id = p.version_row_id WHERE e.container_id = @p0;", ct, containerId).ConfigureAwait(false), "no pieces left");
                        }
                    }),

                    DbTest.StackCase("ContentReference", "OverwriteReleasesPieces", "A whole-object overwrite of a piece list releases its data extents", async (stack, ct) =>
                    {
                        string container = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        string containerId = await UnifiedStorageSuite.ContainerIdAsync(stack, container, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteRangeAsync(stack, container, "p", 0, "one", null, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteRangeAsync(stack, container, "p", 3, "two", null, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, container, "p", "whole", ct).ConfigureAwait(false);
                        Check.Equal("whole", await UnifiedStorageSuite.ReadAllAsync(stack, container, "p", ct).ConfigureAwait(false), "the overwrite reads");
                        if (stack.Target == TestTargetEnum.Durable)
                        {
                            Check.True(await TestWait.UntilAsync(async () =>
                            {
                                await stack.Janitor.RunOnceAsync(ct).ConfigureAwait(false);
                                return await CountAsync(stack, "SELECT count(*) FROM extents WHERE container_id = @p0 AND state IN ('Piece', 'Deleting', 'Retained');", ct, containerId).ConfigureAwait(false) == 0;
                            }, ct).ConfigureAwait(false), "data extents and the replaced version are released");
                        }
                    }),

                    DbTest.StackCase("ContentReference", "VersionsHoldPieces", "Noncurrent versions keep the extents their pieces name until they are purged", async (stack, ct) =>
                    {
                        string container = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        await stack.Containers.SetVersioningAsync(container, ContainerVersioningStateEnum.Enabled, ct).ConfigureAwait(false);
                        string containerId = await UnifiedStorageSuite.ContainerIdAsync(stack, container, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteRangeAsync(stack, container, "v", 0, "aaaa", null, ct).ConfigureAwait(false);
                        ObjectMetadata first = (await stack.Reads.ReadMetadataAsync(container, "v", ct).ConfigureAwait(false))!;
                        await UnifiedStorageSuite.WriteRangeAsync(stack, container, "v", 2, "bb", null, ct).ConfigureAwait(false);
                        Check.True(await stack.Deletes.DeleteAsync(container, "v", ct).ConfigureAwait(false), "delete marker");
                        await stack.Janitor.RunOnceAsync(ct).ConfigureAwait(false);
                        await using (ObjectReadHandle? old = await stack.Reads.ReadVersionAsync(container, "v", first.VersionId, null, null, ct).ConfigureAwait(false))
                        {
                            Check.NotNull(old, "first version");
                            Check.Equal("aaaa", await UnifiedStorageSuite.DrainAsync(old!.Payload, ct).ConfigureAwait(false), "the first version reads after a delete and a janitor pass");
                        }
                        if (stack.Target == TestTargetEnum.Durable)
                        {
                            Check.True(await CountAsync(stack, "SELECT count(*) FROM extents WHERE container_id = @p0 AND state = 'Piece';", ct, containerId).ConfigureAwait(false) >= 2, "data extents held by the versions");
                        }
                    }),

                    DbTest.StackCase("ContentReference", "DatabaseRefuses", "The database refuses to drop an extent a piece names (RESTRICT)", async (stack, ct) =>
                    {
                        if (stack.Target != TestTargetEnum.Durable) return;
                        string container = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        string containerId = await UnifiedStorageSuite.ContainerIdAsync(stack, container, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteRangeAsync(stack, container, "r", 0, "held", null, ct).ConfigureAwait(false);
                        object? dataId = await DurableTestHelper.ScalarAsync(stack.Db, "SELECT id FROM extents WHERE container_id = @p0 AND state = 'Piece' LIMIT 1;", ct, containerId).ConfigureAwait(false);
                        Check.NotNull(dataId, "a data extent");
                        await Check.ThrowsAsync<PostgresException>(
                            () => DurableTestHelper.ExecAsync(stack.Db, "DELETE FROM extents WHERE id = @p0;", ct, (string)dataId!),
                            "foreign key violation");
                        object? referenced = await DurableTestHelper.ScalarAsync(stack.Db,
                            "SELECT EXISTS (SELECT 1 FROM content_pieces WHERE extent_id = @p0);", ct, (string)dataId!).ConfigureAwait(false);
                        Check.True(referenced is true, "the piece still names it");
                        await stack.Janitor.RunOnceAsync(ct).ConfigureAwait(false);
                        Check.Equal("Piece", await StateAsync(stack, (string)dataId!, ct).ConfigureAwait(false) ?? "gone", "the janitor keeps a referenced data extent");
                    })
                });
        }

        #endregion

        #region Private-Methods

        private static async Task<string?> StateAsync(ServiceStack stack, string id, CancellationToken ct)
        {
            object? state = await DurableTestHelper.ScalarAsync(stack.Db, "SELECT state FROM extents WHERE id = @p0;", ct, id).ConfigureAwait(false);
            return state as string;
        }

        private static async Task<long> CountAsync(ServiceStack stack, string sql, CancellationToken ct, params object[] args)
        {
            object? value = await DurableTestHelper.ScalarAsync(stack.Db, sql, ct, args).ConfigureAwait(false);
            return Convert.ToInt64(value);
        }

        private static async Task<bool> WaitForStateAsync(ServiceStack stack, string id, string state, CancellationToken ct)
        {
            return await TestWait.UntilAsync(async () => String.Equals(await StateAsync(stack, id, ct).ConfigureAwait(false), state, StringComparison.Ordinal), ct).ConfigureAwait(false);
        }

        #endregion
    }
}
