namespace Test.Shared.Suites
{
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Models;
    using Touchstone.Core;

    /// <summary>
    /// Verifies read lease data access.
    /// </summary>
    public static class DatabaseLeaseSuite
    {
        /// <summary>
        /// Build the lease database suite.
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
                suiteId: TestTarget.SuiteId("DatabaseLease", target),
                displayName: TestTarget.DisplayName("Database: read leases", target),
                cases: new List<TestCaseDescriptor>
                {
                    DbTest.Case(target, "DatabaseLease", "AcquireRelease", "Acquire and release a lease", async (driver, ct) =>
                    {
                        Container c = await DbTest.NewContainerAsync(driver, ct);
                        Extent extent = DbTest.MakeExtent(c.Id, "k", 100);
                        await driver.Extents.CreateAsync(extent, ct);

                        LeaseAcquisition? lease = await driver.ReadLeases.AcquireForActiveExtentAsync(c.Id, "k", "nodeA", 30, ct);
                        Check.NotNull(lease, "lease acquired");
                        Check.Equal(extent.Id, lease!.Extent.Id, "extent resolved");
                        // D16: Memory leases are untracked, so nothing ever counts as waiting on a reader.
                        long expectedActive = target == TestTargetEnum.Memory ? 0L : 1L;
                        Check.Equal(expectedActive, await driver.ReadLeases.CountActiveForExtentAsync(extent.Id, ct), "one active lease (none tracked in Memory mode)");

                        await driver.ReadLeases.ReleaseAsync(lease.LeaseId, ct);
                        Check.Equal(0L, await driver.ReadLeases.CountActiveForExtentAsync(extent.Id, ct), "lease released");
                    }),

                    DbTest.Case(target, "DatabaseLease", "BlockedWhenDeleting", "Acquisition fails once the extent is deleting", async (driver, ct) =>
                    {
                        Container c = await DbTest.NewContainerAsync(driver, ct);
                        await driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "k", 10), ct);
                        await driver.Extents.MarkDeletingAsync(c.Id, "k", ct);

                        LeaseAcquisition? lease = await driver.ReadLeases.AcquireForActiveExtentAsync(c.Id, "k", "nodeA", 30, ct);
                        Check.True(lease == null, "no lease on deleting extent");
                    }),

                    DbTest.Case(target, "DatabaseLease", "Renew", "Renew extends a lease", async (driver, ct) =>
                    {
                        Container c = await DbTest.NewContainerAsync(driver, ct);
                        Extent extent = DbTest.MakeExtent(c.Id, "k", 10);
                        await driver.Extents.CreateAsync(extent, ct);
                        LeaseAcquisition? lease = await driver.ReadLeases.AcquireForActiveExtentAsync(c.Id, "k", "nodeA", 5, ct);
                        Check.True(await driver.ReadLeases.RenewAsync(lease!.LeaseId, 100, ct), "renew succeeds");
                        if (target == TestTargetEnum.Memory)
                            Check.True(await driver.ReadLeases.RenewAsync("lse_missing", 100, ct), "renew of an untracked lease succeeds (D16)");
                        else
                            Check.False(await driver.ReadLeases.RenewAsync("lse_missing", 100, ct), "renew missing fails");
                    }),

                    DbTest.Case(target, "DatabaseLease", "PurgeExpired", "Expired leases are purged", async (driver, ct) =>
                    {
                        Container c = await DbTest.NewContainerAsync(driver, ct);
                        Extent extent = DbTest.MakeExtent(c.Id, "k", 10);
                        await driver.Extents.CreateAsync(extent, ct);
                        await driver.ReadLeases.AcquireForActiveExtentAsync(c.Id, "k", "nodeA", 1, ct);
                        await Task.Delay(1100, ct);
                        // Lease expiry is judged on the database clock: purge until the lease is gone.
                        bool purged = await TestWait.UntilAsync(async () =>
                        {
                            await driver.ReadLeases.PurgeExpiredAsync(ct);
                            return await driver.ReadLeases.CountActiveForExtentAsync(extent.Id, ct) == 0L;
                        }, ct);
                        Check.True(purged, "expired lease purged");
                    }),

                    DbTest.Case(target, "DatabaseLease", "PurgeForNode", "Leases for a dead node are purged", async (driver, ct) =>
                    {
                        Container c = await DbTest.NewContainerAsync(driver, ct);
                        Extent extent = DbTest.MakeExtent(c.Id, "k", 10);
                        await driver.Extents.CreateAsync(extent, ct);
                        await driver.ReadLeases.AcquireForActiveExtentAsync(c.Id, "k", "deadNode", 60, ct);
                        int purged = await driver.ReadLeases.PurgeForNodeAsync("deadNode", ct);
                        if (target == TestTargetEnum.Memory) Check.Equal(0, purged, "nothing to purge (D16)");
                        else Check.True(purged >= 1, "at least one lease purged");
                        Check.Equal(0L, await driver.ReadLeases.CountActiveForExtentAsync(extent.Id, ct), "node leases gone");
                    })
                });
        }
    }
}
