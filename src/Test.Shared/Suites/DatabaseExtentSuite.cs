namespace Test.Shared.Suites
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using Touchstone.Core;

    /// <summary>
    /// Verifies extent data access, including counter maintenance and the atomic-replace race.
    /// </summary>
    public static class DatabaseExtentSuite
    {
        /// <summary>
        /// Build the extent database suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return Build(TestTargetEnum.Durable);
        }

        /// <summary>
        /// Build the suite for a target (D26): the Durable suite keeps its identifier, the Memory suite adds a
        /// <c>Memory</c> suffix, and both have the same case list.
        /// </summary>
        /// <param name="target">Target.</param>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build(TestTargetEnum target)
        {
            return new TestSuiteDescriptor(
                suiteId: TestTarget.SuiteId("DatabaseExtent", target),
                displayName: TestTarget.DisplayName("Database: extents", target),
                cases: new List<TestCaseDescriptor>
                {
                    DbTest.Case(target, "DatabaseExtent", "CreateReadHydrate", "Create with labels and tags, read active with hydration", async (driver, ct) =>
                    {
                        Container c = await DbTest.NewContainerAsync(driver, ct);
                        Extent extent = DbTest.MakeExtent(c.Id, "a/b.bin", 100,
                            new List<string> { "animal", "cute" },
                            new Dictionary<string, string> { { "team", "mammals" } });
                        await driver.Extents.CreateAsync(extent, ct);

                        Extent? active = await driver.Extents.ReadActiveAsync(c.Id, "a/b.bin", ct);
                        Check.NotNull(active, "read active");
                        Check.Equal(2, active!.Labels.Count, "labels hydrated");
                        Check.Equal("mammals", active.Tags["team"], "tags hydrated");

                        Container? cAfter = await driver.Containers.ReadByIdAsync(c.Id, ct);
                        Check.Equal(1L, cAfter!.ObjectCount, "counter incremented");
                        Check.Equal(100L, cAfter.TotalBytes, "bytes incremented");
                    }),

                    DbTest.Case(target, "DatabaseExtent", "UnversionedVersionContracts", "Unversioned: the null version reads, lists, and deletes as the current object", async (driver, ct) =>
                    {
                        Container c = await DbTest.NewContainerAsync(driver, ct);
                        await driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "v/a", 10), ct);
                        await driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "v/b", 20), ct);
                        await driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "v/d/x", 30), ct);
                        await driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "v/d/y", 40), ct);

                        Extent? active = await driver.Extents.ReadActiveAsync(c.Id, "v/a", ct);
                        Check.Equal(PepperX.Core.Constants.NullVersionId, active!.VersionId, "null version id");
                        Check.False(active.IsDeleteMarker, "not a marker");
                        Check.True(active.NoncurrentSinceUtc == null, "not noncurrent");
                        if (target == TestTargetEnum.Durable) Check.True(active.VersionSequence > 0, "durable rows carry a version sequence");

                        Extent? byVersion = await driver.Extents.ReadVersionAsync(c.Id, "v/a", PepperX.Core.Constants.NullVersionId, ct);
                        Check.NotNull(byVersion, "null version readable by id");
                        Check.True(byVersion!.IsLatest, "null version is latest");
                        Check.True(await driver.Extents.ReadVersionAsync(c.Id, "v/a", "0123456789abcdefghijklmnopqrstuv", ct) == null, "other id not found");

                        ObjectVersionEnumerationResult all = await driver.Extents.EnumerateVersionsAsync(c.Id, new ObjectVersionEnumerationQuery { Prefix = "v/" }, ct);
                        Check.Equal(4, all.Versions.Count, "every object listed once");
                        Check.False(all.IsTruncated, "single page");
                        foreach (ObjectVersion v in all.Versions)
                        {
                            Check.True(v.IsLatest && !v.IsDeleteMarker && v.VersionId == PepperX.Core.Constants.NullVersionId, "null, latest, not a marker");
                        }

                        ObjectVersionEnumerationResult grouped = await driver.Extents.EnumerateVersionsAsync(c.Id, new ObjectVersionEnumerationQuery { Prefix = "v/", Delimiter = "/" }, ct);
                        Check.Equal(2, grouped.Versions.Count, "two keys outside the common prefix");
                        Check.Equal(1, grouped.CommonPrefixes.Count, "one common prefix");
                        Check.Equal("v/d/", grouped.CommonPrefixes[0], "common prefix");

                        ObjectVersionEnumerationResult first = await driver.Extents.EnumerateVersionsAsync(c.Id, new ObjectVersionEnumerationQuery { Prefix = "v/", Delimiter = "/", MaxResults = 2 }, ct);
                        Check.True(first.IsTruncated, "first page truncated");
                        Check.Equal("v/b", first.NextKeyMarker ?? "", "next key marker");
                        Check.Equal(PepperX.Core.Constants.NullVersionId, first.NextVersionIdMarker ?? "", "next version marker");
                        ObjectVersionEnumerationResult second = await driver.Extents.EnumerateVersionsAsync(c.Id, new ObjectVersionEnumerationQuery { Prefix = "v/", Delimiter = "/", MaxResults = 2, KeyMarker = first.NextKeyMarker, VersionIdMarker = first.NextVersionIdMarker }, ct);
                        Check.False(second.IsTruncated, "second page complete");
                        Check.Equal(0, second.Versions.Count, "no versions left");
                        Check.Equal(1, second.CommonPrefixes.Count, "the common prefix");

                        ExtentVersionDeleteResult missing = await driver.Extents.DeleteVersionAsync(c.Id, "v/a", "0123456789abcdefghijklmnopqrstuv", ct);
                        Check.False(missing.Found, "unknown version not found");
                        ExtentVersionDeleteResult removed = await driver.Extents.DeleteVersionAsync(c.Id, "v/a", PepperX.Core.Constants.NullVersionId, ct);
                        Check.True(removed.Found && removed.WasLatest && removed.Removed != null, "null version removed");
                        Check.True(removed.Promoted == null, "nothing promoted");
                        Check.False(await driver.Extents.ExistsActiveAsync(c.Id, "v/a", ct), "object gone");
                        Container? after = await driver.Containers.ReadByIdAsync(c.Id, ct);
                        Check.Equal(3L, after!.ObjectCount, "counter released");

                        IReadOnlyList<Extent> claimed = await driver.Extents.ClaimNoncurrentForRetentionAsync(c.Id, new ContainerRetentionSettings { NoncurrentVersionExpirationDays = 1 }, System.DateTime.UtcNow.AddYears(1), 100, ct);
                        Check.Equal(0, claimed.Count, "no noncurrent versions to claim");
                        IReadOnlyList<Extent> markers = await driver.Extents.ClaimOrphanDeleteMarkersAsync(c.Id, 100, ct);
                        Check.Equal(0, markers.Count, "no markers to claim");
                    }),

                    DbTest.Case(target, "DatabaseExtent", "ExistsAndDuplicate", "Exists-active and duplicate-key rejection", async (driver, ct) =>
                    {
                        Container c = await DbTest.NewContainerAsync(driver, ct);
                        await driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "dup", 10), ct);
                        Check.True(await driver.Extents.ExistsActiveAsync(c.Id, "dup", ct), "exists active");
                        await Check.ThrowsAsync<ObjectAlreadyExistsException>(
                            () => driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "dup", 10), ct),
                            "duplicate active key rejected");
                    }),

                    DbTest.Case(target, "DatabaseExtent", "MarkDeleting", "Tombstone decrements counters and blocks active reads", async (driver, ct) =>
                    {
                        Container c = await DbTest.NewContainerAsync(driver, ct);
                        await driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "k", 500), ct);
                        Extent? tomb = await driver.Extents.MarkDeletingAsync(c.Id, "k", ct);
                        Check.NotNull(tomb, "tombstoned");
                        Check.Equal(ExtentStateEnum.Deleting, tomb!.State, "state deleting");
                        Check.False(await driver.Extents.ExistsActiveAsync(c.Id, "k", ct), "no longer active");
                        Container? cAfter = await driver.Containers.ReadByIdAsync(c.Id, ct);
                        Check.Equal(0L, cAfter!.ObjectCount, "counter decremented");
                        Check.Equal(0L, cAfter.TotalBytes, "bytes decremented");
                    }),

                    DbTest.Case(target, "DatabaseExtent", "Replace", "Replace tombstones old and keeps one active", async (driver, ct) =>
                    {
                        Container c = await DbTest.NewContainerAsync(driver, ct);
                        Extent first = DbTest.MakeExtent(c.Id, "hot", 100);
                        await driver.Extents.CreateAsync(first, ct);

                        Extent second = DbTest.MakeExtent(c.Id, "hot", 250);
                        string? oldId = await driver.Extents.ReplaceAsync(second, ct);
                        Check.Equal(first.Id, oldId!, "old id returned");

                        Extent? active = await driver.Extents.ReadActiveAsync(c.Id, "hot", ct);
                        Check.Equal(second.Id, active!.Id, "new extent active");
                        Container? cAfter = await driver.Containers.ReadByIdAsync(c.Id, ct);
                        Check.Equal(1L, cAfter!.ObjectCount, "count unchanged by replace");
                        Check.Equal(250L, cAfter.TotalBytes, "bytes reflect new size");
                    }),

                    DbTest.Case(target, "DatabaseExtent", "Purge", "Purge removes the row, labels, and tags", async (driver, ct) =>
                    {
                        Container c = await DbTest.NewContainerAsync(driver, ct);
                        Extent extent = DbTest.MakeExtent(c.Id, "purgeme", 10, new List<string> { "l1" }, new Dictionary<string, string> { { "k", "v" } });
                        await driver.Extents.CreateAsync(extent, ct);
                        await driver.Extents.MarkDeletingAsync(c.Id, "purgeme", ct);
                        await driver.Extents.PurgeAsync(extent.Id, ct);
                        Check.True(await driver.Extents.ReadByIdAsync(extent.Id, ct) == null, "row gone");
                    }),

                    DbTest.Case(target, "DatabaseExtent", "ConcurrentReplace", "Concurrent replaces keep exactly one active", async (driver, ct) =>
                    {
                        Container c = await DbTest.NewContainerAsync(driver, ct);
                        await driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "race", 10), ct);

                        int conflicts = 0;
                        List<Task> tasks = new List<Task>();
                        for (int i = 0; i < 16; i++)
                        {
                            tasks.Add(Task.Run(async () =>
                            {
                                try
                                {
                                    await driver.Extents.ReplaceAsync(DbTest.MakeExtent(c.Id, "race", 20), ct);
                                }
                                catch (ConcurrentModificationException)
                                {
                                    Interlocked.Increment(ref conflicts);
                                }
                            }, ct));
                        }
                        await Task.WhenAll(tasks);

                        Extent? active = await driver.Extents.ReadActiveAsync(c.Id, "race", ct);
                        Check.NotNull(active, "one active remains");
                        Container? cAfter = await driver.Containers.ReadByIdAsync(c.Id, ct);
                        Check.Equal(1L, cAfter!.ObjectCount, "exactly one active object");
                    })
                });
        }
    }
}
