namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using Touchstone.Core;

    /// <summary>
    /// Verifies container data access.
    /// </summary>
    public static class DatabaseContainerSuite
    {
        /// <summary>
        /// Build the container database suite.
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
                suiteId: TestTarget.SuiteId("DatabaseContainer", target),
                displayName: TestTarget.DisplayName("Database: containers", target),
                cases: new List<TestCaseDescriptor>
                {
                    DbTest.Case(target, "DatabaseContainer", "CreateReadExists", "Create, read by id and name, and exists", async (driver, ct) =>
                    {
                        Container created = await DbTest.NewContainerAsync(driver, ct);
                        Container? byId = await driver.Containers.ReadByIdAsync(created.Id, ct);
                        Container? byName = await driver.Containers.ReadByNameAsync(created.Name, ct);
                        Check.NotNull(byId, "read by id");
                        Check.NotNull(byName, "read by name");
                        Check.Equal(created.Id, byName!.Id, "same container");
                        Check.True(await driver.Containers.ExistsAsync(created.Name, ct), "exists true");
                        Check.False(await driver.Containers.ExistsAsync("does-not-exist-xyz", ct), "exists false");
                    }),

                    DbTest.Case(target, "DatabaseContainer", "UpdateTags", "Update container tags", async (driver, ct) =>
                    {
                        Container created = await DbTest.NewContainerAsync(driver, ct);
                        Container? updated = await driver.Containers.UpdateTagsAsync(created.Id, new Dictionary<string, string> { { "tier", "gold" } }, ct);
                        Check.NotNull(updated, "updated returned");
                        Check.Equal("gold", updated!.Tags["tier"], "tag persisted");
                    }),

                    DbTest.Case(target, "DatabaseContainer", "Counters", "Adjust counters", async (driver, ct) =>
                    {
                        Container created = await DbTest.NewContainerAsync(driver, ct);
                        await driver.Containers.AdjustCountersAsync(created.Id, 3, 3000, ct);
                        Container? after = await driver.Containers.ReadByIdAsync(created.Id, ct);
                        Check.Equal(3L, after!.ObjectCount, "object count");
                        Check.Equal(3000L, after.TotalBytes, "total bytes");
                        await driver.Containers.AdjustCountersAsync(created.Id, -1, -1000, ct);
                        Container? after2 = await driver.Containers.ReadByIdAsync(created.Id, ct);
                        Check.Equal(2L, after2!.ObjectCount, "object count decremented");
                    }),

                    DbTest.Case(target, "DatabaseContainer", "RespIndexAssignReadClear", "Assign, look up, and clear a RESP database index", async (driver, ct) =>
                    {
                        // The RESP index is globally unique, and the test database is shared across suites and
                        // (under the xUnit adapter) each case runs both individually and inside RunAll, so a
                        // fixed index would collide with the other run. A per-invocation random index keeps
                        // each run independent.
                        int idx = Random.Shared.Next(1_000_000, int.MaxValue);
                        Container created = await DbTest.NewContainerAsync(driver, ct);

                        Container? assigned = await driver.Containers.UpdateRespDatabaseIndexAsync(created.Id, idx, ct);
                        Check.Equal(idx, assigned!.RespDatabaseIndex ?? -1, "index assigned");

                        Container? byId = await driver.Containers.ReadByIdAsync(created.Id, ct);
                        Check.Equal(idx, byId!.RespDatabaseIndex ?? -1, "index persisted");

                        Container? byIndex = await driver.Containers.ReadByRespDatabaseIndexAsync(idx, ct);
                        Check.NotNull(byIndex, "lookup by index finds the container");
                        Check.Equal(created.Id, byIndex!.Id, "same container");

                        Container? cleared = await driver.Containers.UpdateRespDatabaseIndexAsync(created.Id, null, ct);
                        Check.True(cleared!.RespDatabaseIndex == null, "index cleared");
                        Check.True(await driver.Containers.ReadByRespDatabaseIndexAsync(idx, ct) == null, "lookup finds nothing after clear");
                    }),

                    DbTest.Case(target, "DatabaseContainer", "RespIndexUnique", "A RESP database index is unique across containers", async (driver, ct) =>
                    {
                        // Per-invocation random indices; see RespIndexAssignReadClear for why.
                        int taken = Random.Shared.Next(1_000_000, int.MaxValue);
                        int free = Random.Shared.Next(1_000_000, int.MaxValue);
                        Container first = await DbTest.NewContainerAsync(driver, ct);
                        Container second = await DbTest.NewContainerAsync(driver, ct);

                        await driver.Containers.UpdateRespDatabaseIndexAsync(first.Id, taken, ct);
                        await Check.ThrowsAsync<PepperXException>(
                            () => driver.Containers.UpdateRespDatabaseIndexAsync(second.Id, taken, ct),
                            "assigning an already-claimed index conflicts");

                        // The second container can still claim a different index.
                        Container? ok = await driver.Containers.UpdateRespDatabaseIndexAsync(second.Id, free, ct);
                        Check.Equal(free, ok!.RespDatabaseIndex ?? -1, "a free index is accepted");
                    }),

                    DbTest.Case(target, "DatabaseContainer", "MultipartExpirySetReadClear", "Set, persist, and clear a per-container multipart expiry", async (driver, ct) =>
                    {
                        Container created = await DbTest.NewContainerAsync(driver, ct);
                        Check.True(created.MultipartUploadExpiryDays == null, "new container inherits (null) by default");

                        Container? set = await driver.Containers.UpdateMultipartExpiryAsync(created.Id, 30, ct);
                        Check.Equal(30, set!.MultipartUploadExpiryDays ?? -1, "expiry set");

                        Container? byId = await driver.Containers.ReadByIdAsync(created.Id, ct);
                        Check.Equal(30, byId!.MultipartUploadExpiryDays ?? -1, "expiry persisted");

                        Container? cleared = await driver.Containers.UpdateMultipartExpiryAsync(created.Id, null, ct);
                        Check.True(cleared!.MultipartUploadExpiryDays == null, "expiry cleared (inherit)");
                        Container? afterClear = await driver.Containers.ReadByIdAsync(created.Id, ct);
                        Check.True(afterClear!.MultipartUploadExpiryDays == null, "cleared value persisted");
                    }),

                    DbTest.Case(target, "DatabaseContainer", "VersioningRoundTrip", "Versioning state, retention, and version counters round-trip", async (driver, ct) =>
                    {
                        Container created = await DbTest.NewContainerAsync(driver, ct);
                        Check.Equal(ContainerVersioningStateEnum.Unversioned, created.VersioningState, "new container is unversioned");
                        Container? fresh = await driver.Containers.ReadByIdAsync(created.Id, ct);
                        Check.Equal(ContainerVersioningStateEnum.Unversioned, fresh!.VersioningState, "unversioned persisted");
                        Check.True(fresh.NoncurrentVersionExpirationDays == null && fresh.NewerNoncurrentVersions == null && !fresh.ExpiredObjectDeleteMarkerCleanup, "no retention");

                        Container? enabled = await driver.Containers.UpdateVersioningAsync(created.Id, ContainerVersioningStateEnum.Enabled, ct);
                        Check.Equal(ContainerVersioningStateEnum.Enabled, enabled!.VersioningState, "enabled returned");
                        Container? suspended = await driver.Containers.UpdateVersioningAsync(created.Id, ContainerVersioningStateEnum.Suspended, ct);
                        Check.Equal(ContainerVersioningStateEnum.Suspended, suspended!.VersioningState, "suspended returned");
                        Container? byName = await driver.Containers.ReadByNameAsync(created.Name, ct);
                        Check.Equal(ContainerVersioningStateEnum.Suspended, byName!.VersioningState, "suspended persisted");

                        ContainerRetentionSettings retention = new ContainerRetentionSettings
                        {
                            NoncurrentVersionExpirationDays = 30,
                            NewerNoncurrentVersions = 5,
                            ExpiredObjectDeleteMarkerCleanup = true
                        };
                        await driver.Containers.UpdateRetentionAsync(created.Id, retention, ct);
                        Container? withRetention = await driver.Containers.ReadByIdAsync(created.Id, ct);
                        Check.Equal(30, withRetention!.NoncurrentVersionExpirationDays ?? -1, "expiration days persisted");
                        Check.Equal(5, withRetention.NewerNoncurrentVersions ?? -1, "newer versions persisted");
                        Check.True(withRetention.ExpiredObjectDeleteMarkerCleanup, "marker cleanup persisted");

                        await driver.Containers.UpdateRetentionAsync(created.Id, new ContainerRetentionSettings(), ct);
                        Container? cleared = await driver.Containers.ReadByIdAsync(created.Id, ct);
                        Check.True(cleared!.GetRetentionSettings().IsEmpty, "retention cleared");

                        await driver.Containers.AdjustVersionCountersAsync(created.Id, 3, 300, 2, ct);
                        await driver.Containers.AdjustVersionCountersAsync(created.Id, -1, -100, -5, ct);
                        Container? counted = await driver.Containers.ReadByIdAsync(created.Id, ct);
                        Check.Equal(2L, counted!.NoncurrentVersionCount, "noncurrent count");
                        Check.Equal(200L, counted.NoncurrentBytes, "noncurrent bytes");
                        Check.Equal(0L, counted.DeleteMarkerCount, "marker count floors at zero");
                        Check.Equal(0L, counted.ObjectCount, "current-object counters untouched");
                    }),

                    DbTest.Case(target, "DatabaseContainer", "Delete", "Delete a container", async (driver, ct) =>
                    {
                        Container created = await DbTest.NewContainerAsync(driver, ct);
                        Check.True(await driver.Containers.DeleteAsync(created.Id, ct), "deleted");
                        Check.False(await driver.Containers.ExistsAsync(created.Name, ct), "gone");
                        Check.False(await driver.Containers.DeleteAsync(created.Id, ct), "second delete false");
                    }),

                    DbTest.Case(target, "DatabaseContainer", "Enumerate", "Enumerate containers with pagination", async (driver, ct) =>
                    {
                        for (int i = 0; i < 5; i++) await DbTest.NewContainerAsync(driver, ct);
                        EnumerationQuery query = new EnumerationQuery { MaxResults = 3 };
                        EnumerationResult<Container> page = await driver.Containers.EnumerateAsync(query, ct);
                        Check.True(page.Objects.Count <= 3, "page size respected");
                        Check.True(page.TotalRecords >= 5, "total at least five");
                    }),

                    DbTest.Case(target, "DatabaseContainer", "Statistics", "Read all statistics", async (driver, ct) =>
                    {
                        Container created = await DbTest.NewContainerAsync(driver, ct);
                        await driver.Containers.AdjustCountersAsync(created.Id, 2, 200, ct);
                        IReadOnlyList<ContainerStatistics> stats = await driver.Containers.ReadAllStatisticsAsync(ct);
                        bool found = false;
                        foreach (ContainerStatistics s in stats)
                        {
                            if (s.Id == created.Id) { found = true; Check.Equal(2L, s.ObjectCount, "stat object count"); }
                        }
                        Check.True(found, "container present in stats");
                    })
                });
        }
    }
}
