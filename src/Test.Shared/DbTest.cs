namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using Touchstone.Core;

    /// <summary>
    /// Helpers for database-backed Touchstone cases. Cases are skipped when the test database is unavailable.
    /// </summary>
    public static class DbTest
    {
        /// <summary>
        /// Build a database-backed test case that receives the shared driver, or a skipped case when the
        /// database is unavailable.
        /// </summary>
        /// <param name="suiteId">Suite identifier.</param>
        /// <param name="caseId">Case identifier.</param>
        /// <param name="displayName">Display name.</param>
        /// <param name="body">Case body receiving the driver and a token.</param>
        /// <returns>A descriptor.</returns>
        public static TestCaseDescriptor Case(string suiteId, string caseId, string displayName, Func<IMetadataDatabaseDriver, CancellationToken, Task> body)
        {
            if (!PostgresTestFixture.IsAvailable())
            {
                return new TestCaseDescriptor(suiteId, caseId, displayName, _ => Task.CompletedTask,
                    skipReason: "PostgreSQL test database unavailable");
            }

            return new TestCaseDescriptor(suiteId, caseId, displayName, async ct =>
            {
                IMetadataDatabaseDriver driver = await PostgresTestFixture.GetSharedAsync(ct).ConfigureAwait(false);
                await body(driver, ct).ConfigureAwait(false);
            });
        }

        /// <summary>
        /// Build a metadata-driver test case for a target (D26). Durable cases use the shared PostgreSQL driver
        /// and skip when it is unavailable; Memory cases always run, each over a fresh Memory store and driver.
        /// The suite identifier gets the target's suffix and the display name its tag.
        /// </summary>
        /// <param name="target">Target.</param>
        /// <param name="suiteId">Base suite identifier.</param>
        /// <param name="caseId">Case identifier.</param>
        /// <param name="displayName">Display name.</param>
        /// <param name="body">Case body receiving the driver and a token.</param>
        /// <returns>A descriptor.</returns>
        public static TestCaseDescriptor Case(TestTargetEnum target, string suiteId, string caseId, string displayName, Func<IMetadataDatabaseDriver, CancellationToken, Task> body)
        {
            if (target == TestTargetEnum.Durable) return Case(suiteId, caseId, displayName, body);

            return new TestCaseDescriptor(TestTarget.SuiteId(suiteId, target), caseId, TestTarget.DisplayName(displayName, target), async ct =>
            {
                await using (IMetadataDatabaseDriver driver = TestTarget.NewMemoryMetadata(TestTarget.NewStore()))
                {
                    await body(driver, ct).ConfigureAwait(false);
                }
            });
        }

        /// <summary>
        /// Build a service-stack test case over the shared database and a fresh storage root, or a skipped
        /// case when the database is unavailable.
        /// </summary>
        /// <param name="suiteId">Suite identifier.</param>
        /// <param name="caseId">Case identifier.</param>
        /// <param name="displayName">Display name.</param>
        /// <param name="body">Case body receiving a wired service stack and a token.</param>
        /// <param name="mode">Delete coordination mode.</param>
        /// <returns>A descriptor.</returns>
        public static TestCaseDescriptor StackCase(string suiteId, string caseId, string displayName, Func<ServiceStack, CancellationToken, Task> body, DeleteCoordinationModeEnum mode = DeleteCoordinationModeEnum.Cluster)
        {
            if (!PostgresTestFixture.IsAvailable())
            {
                return new TestCaseDescriptor(suiteId, caseId, displayName, _ => Task.CompletedTask,
                    skipReason: "PostgreSQL test database unavailable");
            }

            return new TestCaseDescriptor(suiteId, caseId, displayName, async ct =>
            {
                if (TestTarget.Current == TestTargetEnum.Memory)
                {
                    // A suite retargeted with TestTarget.Retarget: the same body over a Memory stack.
                    using (ServiceStack memory = await ServiceStack.CreateMemoryAsync(null, null, ct).ConfigureAwait(false))
                    {
                        await body(memory, ct).ConfigureAwait(false);
                    }
                    return;
                }

                IMetadataDatabaseDriver driver = await PostgresTestFixture.GetSharedAsync(ct).ConfigureAwait(false);
                string root = StorageTestHelper.NewRoot();
                try
                {
                    using (ServiceStack stack = await ServiceStack.CreateAsync(driver, root, mode, null, ct).ConfigureAwait(false))
                    {
                        await body(stack, ct).ConfigureAwait(false);
                    }
                }
                finally
                {
                    StorageTestHelper.Cleanup(root);
                }
            });
        }

        /// <summary>
        /// Whether an exception is a transient, retryable conflict that a concurrent workload can produce
        /// under contention: a concurrent-modification conflict, a PostgreSQL deadlock or serialization
        /// failure, or any Npgsql exception flagged transient. Concurrency suites tolerate these (a real
        /// client retries them) so they do not mask themselves as coherence failures; every other exception
        /// is still surfaced.
        /// </summary>
        /// <param name="ex">Exception to classify.</param>
        /// <returns>True when the exception is a retryable transient conflict.</returns>
        public static bool IsTransientContention(Exception ex)
        {
            for (Exception? current = ex; current != null; current = current.InnerException)
            {
                if (current is ConcurrentModificationException) return true;
                if (current is PostgresException pg && (pg.SqlState == "40P01" || pg.SqlState == "40001")) return true;
                if (current is NpgsqlException npg && npg.IsTransient) return true;
            }
            return false;
        }

        /// <summary>
        /// Generate a unique, valid container name.
        /// </summary>
        /// <returns>Container name.</returns>
        public static string NewContainerName()
        {
            return "c" + Guid.NewGuid().ToString("N").Substring(0, 20);
        }

        /// <summary>
        /// Create and persist a container with a unique name.
        /// </summary>
        /// <param name="driver">Driver.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The created container.</returns>
        public static async Task<Container> NewContainerAsync(IMetadataDatabaseDriver driver, CancellationToken token)
        {
            Container container = new Container { Name = NewContainerName() };
            return await driver.Containers.CreateAsync(container, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Build an in-memory extent for a container and key with an arbitrary storage location.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Object key.</param>
        /// <param name="sizeBytes">Payload size.</param>
        /// <param name="labels">Optional labels.</param>
        /// <param name="tags">Optional tags.</param>
        /// <returns>An extent (not yet persisted).</returns>
        public static Extent MakeExtent(string containerId, string key, long sizeBytes, List<string>? labels = null, Dictionary<string, string>? tags = null)
        {
            Extent extent = new Extent
            {
                ContainerId = containerId,
                Key = key,
                SizeBytes = sizeBytes,
                Sha256 = new string('0', 64),
                StorageDriver = StorageDriverTypeEnum.Distributed,
                StorageLocation = containerId + "/" + IdGenerator.GenerateExtentId(),
                HasMetadataObject = false
            };
            if (labels != null) extent.Labels = labels;
            if (tags != null) extent.Tags = tags;
            return extent;
        }
    }
}
