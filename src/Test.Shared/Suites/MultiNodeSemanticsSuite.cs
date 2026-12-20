namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// Verifies cluster semantics using two independent service stacks (two node identities) over one shared
    /// database and one shared storage root.
    /// </summary>
    public static class MultiNodeSemanticsSuite
    {
        /// <summary>
        /// Build the multi-node semantics suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: "MultiNodeSemantics",
                displayName: "Multi-node semantics",
                cases: new List<TestCaseDescriptor>
                {
                    TwoNodeCase("CrossNodeDeleteWaitsForRead", "A delete on one node waits for a read on another", async (driver, node1, node2, ct) =>
                    {
                        // Caching disabled: the cross-node delete-waits-for-readers guarantee protects a read
                        // that streams from storage under a database lease. A cache hit holds no lease (D2), so
                        // this case exercises the uncached path where the lease drain is observable. The payload is
                        // larger than node 1's lease-free limit, so the read streams under a lease.
                        node1.Settings.Cluster.LeaseFreeReadMaxBytes = 4;
                        string container = DbTest.NewContainerName();
                        await node1.Containers.CreateAsync(new ContainerCreateRequest { Name = container, Cache = new UpdateCacheSettingsRequest { Enabled = false } }, ct);
                        await WriteAsync(node1, container, "k", "content", ct);

                        ObjectReadHandle? reader = await node1.Reads.ReadAsync(container, "k", null, null, ct);
                        Check.NotNull(reader, "node1 reader open");

                        Task<bool> deleteTask = Task.Run(() => node2.Deletes.DeleteAsync(container, "k", ct), ct);

                        // Wait until node 2's delete has placed its tombstone (the task may start late under load).
                        Check.True(await TestWait.UntilAsync(async () =>
                        {
                            ObjectReadHandle? probe = await node1.Reads.ReadAsync(container, "k", null, null, ct);
                            if (probe == null) return true;
                            await probe.DisposeAsync();
                            return false;
                        }, ct), "new read on node1 blocked by tombstone");
                        await Task.Delay(300, ct);

                        Check.False(deleteTask.IsCompleted, "node2 delete blocked by node1 read");
                        ObjectReadHandle? blocked = await node1.Reads.ReadAsync(container, "k", null, null, ct);
                        Check.True(blocked == null, "new read on node1 blocked by tombstone");

                        await reader!.DisposeAsync();
                        Check.True(await deleteTask, "delete completed after node1 read released");
                        Check.False(await node2.Reads.ExistsAsync(container, "k", ct), "object gone cluster-wide");
                    }),

                    TwoNodeCase("SmallReadTakesNoLease", "A read within the lease-free limit holds its bytes, takes no lease, and does not hold up a delete on another node", async (driver, node1, node2, ct) =>
                    {
                        string container = DbTest.NewContainerName();
                        await node1.Containers.CreateAsync(new ContainerCreateRequest { Name = container, Cache = new UpdateCacheSettingsRequest { Enabled = false } }, ct);
                        await WriteAsync(node1, container, "k", "content", ct);
                        Container? c = await driver.Containers.ReadByNameAsync(container, ct);
                        Extent? extent = await driver.Extents.ReadActiveAsync(c!.Id, "k", ct);

                        ObjectReadHandle? reader = await node1.Reads.ReadAsync(container, "k", null, null, ct);
                        Check.NotNull(reader, "node1 reader open");
                        Check.Equal(0L, await driver.ReadLeases.CountActiveForExtentAsync(extent!.Id, ct), "no lease row for a small read");

                        Task<bool> deleteTask = Task.Run(() => node2.Deletes.DeleteAsync(container, "k", ct), ct);
                        Check.True(await Task.WhenAny(deleteTask, Task.Delay(TimeSpan.FromSeconds(10), ct)) == deleteTask, "node2 delete finishes while node1 still holds its handle");
                        Check.True(await deleteTask, "delete reported the object");

                        using (StreamReader sr = new StreamReader(reader!.Payload))
                        {
                            Check.Equal("content", await sr.ReadToEndAsync(ct), "the open read still returns every byte");
                        }
                        await reader.DisposeAsync();
                        Check.False(await node2.Reads.ExistsAsync(container, "k", ct), "object gone cluster-wide");
                    }),

                    TwoNodeCase("RangeWithinLimitTakesNoLease", "A range read within the limit takes no lease even when the object is larger", async (driver, node1, node2, ct) =>
                    {
                        node1.Settings.Cluster.LeaseFreeReadMaxBytes = 16;
                        string container = DbTest.NewContainerName();
                        await node1.Containers.CreateAsync(new ContainerCreateRequest { Name = container, Cache = new UpdateCacheSettingsRequest { Enabled = false } }, ct);
                        await WriteAsync(node1, container, "k", "0123456789abcdefghijklmnopqrstuvwxyz", ct);
                        Container? c = await driver.Containers.ReadByNameAsync(container, ct);
                        Extent? extent = await driver.Extents.ReadActiveAsync(c!.Id, "k", ct);

                        ObjectReadHandle? range = await node1.Reads.ReadAsync(container, "k", 10, 6, ct);
                        Check.NotNull(range, "range read open");
                        Check.Equal(0L, await driver.ReadLeases.CountActiveForExtentAsync(extent!.Id, ct), "no lease for a 6-byte range");
                        using (StreamReader sr = new StreamReader(range!.Payload))
                        {
                            Check.Equal("abcdef", await sr.ReadToEndAsync(ct), "range bytes");
                        }
                        await range.DisposeAsync();

                        ObjectReadHandle? whole = await node1.Reads.ReadAsync(container, "k", null, null, ct);
                        Check.NotNull(whole, "whole read open");
                        Check.Equal(1L, await driver.ReadLeases.CountActiveForExtentAsync(extent.Id, ct), "a 36-byte read is over the limit and takes a lease");
                        await whole!.DisposeAsync();
                        Check.Equal(0L, await driver.ReadLeases.CountActiveForExtentAsync(extent.Id, ct), "the lease is released with the handle");
                    }),

                    TwoNodeCase("ReadAfterDeleteOnOtherNode", "A small read never returns a payload another node has deleted, and sees a replacement at once", async (driver, node1, node2, ct) =>
                    {
                        string container = DbTest.NewContainerName();
                        await node1.Containers.CreateAsync(new ContainerCreateRequest { Name = container, Cache = new UpdateCacheSettingsRequest { Enabled = false } }, ct);
                        for (int round = 0; round < 25; round++)
                        {
                            string value = "v" + round;
                            await WriteAsync(node2, container, "k", value, ct);
                            ObjectReadHandle? read = await node1.Reads.ReadAsync(container, "k", null, null, ct);
                            Check.NotNull(read, "round " + round + ": read after write");
                            using (StreamReader sr = new StreamReader(read!.Payload))
                            {
                                Check.Equal(value, await sr.ReadToEndAsync(ct), "round " + round + ": node1 reads node2's latest value");
                            }
                            await read.DisposeAsync();
                        }

                        Check.True(await node2.Deletes.DeleteAsync(container, "k", ct), "delete on node2");
                        Check.True(await node1.Reads.ReadAsync(container, "k", null, null, ct) == null, "node1 finds nothing after the delete");
                    }),

                    TwoNodeCase("JanitorReclaimsDeadNodeLeases", "The janitor reclaims leases held by a dead node", async (driver, node1, node2, ct) =>
                    {
                        string container = DbTest.NewContainerName();
                        await node1.Containers.CreateAsync(new ContainerCreateRequest { Name = container }, ct);
                        await WriteAsync(node1, container, "k", "content", ct);

                        Container? c = await driver.Containers.ReadByNameAsync(container, ct);
                        Extent? extent = await driver.Extents.ReadActiveAsync(c!.Id, "k", ct);
                        LeaseAcquisition? ghost = await driver.ReadLeases.AcquireForActiveExtentAsync(c.Id, "k", "ghostnode", 600, ct);
                        Check.NotNull(ghost, "ghost lease acquired");
                        Check.Equal(1L, await driver.ReadLeases.CountActiveForExtentAsync(extent!.Id, ct), "ghost lease present");

                        await driver.Nodes.UpsertHeartbeatAsync(new NodeRecord { Id = "ghostnode", Hostname = "ghost", StartedUtc = DateTime.UtcNow.AddHours(-2), LastHeartbeatUtc = DateTime.UtcNow.AddHours(-2) }, ct);

                        await node2.Janitor.RunOnceAsync(ct);
                        Check.Equal(0L, await driver.ReadLeases.CountActiveForExtentAsync(extent.Id, ct), "dead node lease reclaimed");
                    })
                });
        }

        private static TestCaseDescriptor TwoNodeCase(string caseId, string displayName, Func<IMetadataDatabaseDriver, ServiceStack, ServiceStack, CancellationToken, Task> body)
        {
            if (!PostgresTestFixture.IsAvailable())
            {
                return new TestCaseDescriptor("MultiNodeSemantics", caseId, displayName, _ => Task.CompletedTask,
                    skipReason: "PostgreSQL test database unavailable");
            }

            return new TestCaseDescriptor("MultiNodeSemantics", caseId, displayName, async ct =>
            {
                IMetadataDatabaseDriver driver = await PostgresTestFixture.GetSharedAsync(ct).ConfigureAwait(false);
                string root = StorageTestHelper.NewRoot();
                try
                {
                    using ServiceStack node1 = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, "node1", ct).ConfigureAwait(false);
                    using ServiceStack node2 = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, "node2", ct).ConfigureAwait(false);
                    await body(driver, node1, node2, ct).ConfigureAwait(false);
                }
                finally
                {
                    StorageTestHelper.Cleanup(root);
                }
            });
        }

        private static Task WriteAsync(ServiceStack stack, string container, string key, string payload, CancellationToken ct)
        {
            MemoryStream ms = new MemoryStream(Encoding.UTF8.GetBytes(payload));
            return stack.Writes.WriteAsync(container, key, ms, "text/plain", null, null, null, false, ct);
        }
    }
}
