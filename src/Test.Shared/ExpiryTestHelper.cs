namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Settings;
    using Touchstone.Core;

    /// <summary>
    /// Helpers shared by the object-expiry and notification suites.
    /// </summary>
    public static class ExpiryTestHelper
    {
        /// <summary>
        /// Build a test case that needs the database, or a skipped case when it is unavailable.
        /// </summary>
        /// <param name="suiteId">Suite identifier.</param>
        /// <param name="caseId">Case identifier.</param>
        /// <param name="displayName">Display name.</param>
        /// <param name="body">Case body.</param>
        /// <returns>A descriptor.</returns>
        public static TestCaseDescriptor Case(string suiteId, string caseId, string displayName, Func<CancellationToken, Task> body)
        {
            if (!PostgresTestFixture.IsAvailable())
            {
                return new TestCaseDescriptor(suiteId, caseId, displayName, _ => Task.CompletedTask,
                    skip: true, skipReason: "PostgreSQL test database unavailable");
            }

            return new TestCaseDescriptor(suiteId, caseId, displayName, ct => body(ct));
        }

        /// <summary>
        /// Build a test case over a service stack on an isolated database and storage root, so counts and
        /// sweeps are exact and unaffected by other suites.
        /// </summary>
        /// <param name="suiteId">Suite identifier.</param>
        /// <param name="caseId">Case identifier.</param>
        /// <param name="displayName">Display name.</param>
        /// <param name="body">Case body receiving the isolated driver and a stack.</param>
        /// <returns>A descriptor.</returns>
        public static TestCaseDescriptor IsolatedCase(string suiteId, string caseId, string displayName, Func<IMetadataDatabaseDriver, ServiceStack, CancellationToken, Task> body)
        {
            return Case(suiteId, caseId, displayName, async ct =>
            {
                string dbName = await PostgresTestFixture.CreateDatabaseAsync(ct).ConfigureAwait(false);
                string root = StorageTestHelper.NewRoot();
                try
                {
                    await using (IMetadataDatabaseDriver driver = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(dbName), null, ct).ConfigureAwait(false))
                    {
                        using (ServiceStack stack = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, null, ct).ConfigureAwait(false))
                        {
                            await body(driver, stack, ct).ConfigureAwait(false);
                        }
                    }
                }
                finally
                {
                    await PostgresTestFixture.DropDatabaseAsync(dbName, ct).ConfigureAwait(false);
                    StorageTestHelper.Cleanup(root);
                }
            });
        }

        /// <summary>
        /// Create a container with a unique name.
        /// </summary>
        /// <param name="stack">Stack.</param>
        /// <param name="defaultTtlSeconds">Optional default time-to-live.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>The container name.</returns>
        public static async Task<string> NewContainerAsync(ServiceStack stack, long? defaultTtlSeconds, CancellationToken ct)
        {
            string name = DbTest.NewContainerName();
            await stack.Containers.CreateAsync(new ContainerCreateRequest
            {
                Name = name,
                DefaultTtlSeconds = defaultTtlSeconds,
                Cache = new UpdateCacheSettingsRequest { Enabled = false }
            }, ct).ConfigureAwait(false);
            return name;
        }

        /// <summary>
        /// Write a text object with an expiry.
        /// </summary>
        /// <param name="stack">Stack.</param>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="payload">Payload text.</param>
        /// <param name="expiry">Expiry, or null for the container default.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <param name="noOverwrite">Fail if a live object exists.</param>
        /// <returns>The write response.</returns>
        public static Task<ObjectWriteResponse> WriteAsync(ServiceStack stack, string container, string key, string payload, ObjectExpiry? expiry, CancellationToken ct, bool noOverwrite = false)
        {
            MemoryStream ms = new MemoryStream(Encoding.UTF8.GetBytes(payload));
            return stack.Writes.WriteAsync(container, key, ms, "text/plain", null, null, null, noOverwrite, ct, null, expiry);
        }

        /// <summary>
        /// Expire an object immediately by moving its expiry into the past.
        /// </summary>
        /// <param name="stack">Stack.</param>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task ExpireNowAsync(ServiceStack stack, string container, string key, CancellationToken ct)
        {
            ExpiryUpdateResult result = await stack.Expiry.SetExpiryAsync(container, key, DateTime.UtcNow.AddSeconds(-1), ExpiryConditionEnum.Always, ct).ConfigureAwait(false);
            Check.True(result.Applied, "expired " + key);
        }

        /// <summary>
        /// Whether two times are within a tolerance of each other.
        /// </summary>
        /// <param name="expected">Expected.</param>
        /// <param name="actual">Actual.</param>
        /// <param name="toleranceSeconds">Tolerance.</param>
        /// <returns>True when close.</returns>
        public static bool Near(DateTime expected, DateTime? actual, double toleranceSeconds)
        {
            if (!actual.HasValue) return false;
            return Math.Abs((ObjectExpiry.ToUtc(actual.Value) - ObjectExpiry.ToUtc(expected)).TotalSeconds) <= toleranceSeconds;
        }

        /// <summary>
        /// Read the next event from a subscription, or null when none arrives in time.
        /// </summary>
        /// <param name="subscription">Subscription.</param>
        /// <param name="timeoutMs">Timeout in milliseconds.</param>
        /// <returns>The event or null.</returns>
        public static async Task<ObjectEvent?> NextAsync(ObjectEventSubscription subscription, int timeoutMs = 5000)
        {
            using (CancellationTokenSource cts = new CancellationTokenSource(timeoutMs))
            {
                try
                {
                    return await subscription.Reader.ReadAsync(cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return null;
                }
            }
        }

        /// <summary>
        /// Read events until one of the given type arrives (skipping others), or null on timeout.
        /// </summary>
        /// <param name="subscription">Subscription.</param>
        /// <param name="type">Event type.</param>
        /// <param name="timeoutMs">Overall timeout in milliseconds.</param>
        /// <returns>The event or null.</returns>
        public static async Task<ObjectEvent?> NextOfTypeAsync(ObjectEventSubscription subscription, ObjectEventTypeEnum type, int timeoutMs = 5000)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                int remaining = (int)Math.Max(1, (deadline - DateTime.UtcNow).TotalMilliseconds);
                ObjectEvent? evt = await NextAsync(subscription, remaining).ConfigureAwait(false);
                if (evt == null) return null;
                if (evt.EventType == type) return evt;
            }
            return null;
        }

        /// <summary>
        /// Notification settings that fan out over a channel unique to one test, so concurrent tests on the
        /// shared database never see each other's events.
        /// </summary>
        /// <param name="queueSize">Per-subscriber queue size.</param>
        /// <returns>Settings.</returns>
        public static NotificationSettings ClusterNotifications(int queueSize = 1000)
        {
            return new NotificationSettings
            {
                Enabled = true,
                ClusterFanout = true,
                Channel = "pxt_" + Guid.NewGuid().ToString("N").Substring(0, 16),
                SubscriberQueueSize = queueSize
            };
        }

        /// <summary>
        /// Count the extent files (not sidecars) under a storage root.
        /// </summary>
        /// <param name="root">Storage root.</param>
        /// <param name="containerId">Container identifier.</param>
        /// <returns>Number of extent files.</returns>
        public static int CountExtentFiles(string root, string containerId)
        {
            string dir = Path.Combine(root, containerId);
            if (!Directory.Exists(dir)) return 0;
            return Directory.GetFiles(dir, "*.pxe", SearchOption.AllDirectories).Length;
        }

        /// <summary>
        /// Resolve the absolute path of an extent from its storage location.
        /// </summary>
        /// <param name="root">Storage root.</param>
        /// <param name="location">Storage location.</param>
        /// <returns>Absolute path.</returns>
        public static string ExtentPath(string root, string location)
        {
            return Path.Combine(root, location.Replace('/', Path.DirectorySeparatorChar));
        }

        /// <summary>
        /// A list of keys "prefix0".."prefix{n-1}".
        /// </summary>
        /// <param name="prefix">Prefix.</param>
        /// <param name="count">Count.</param>
        /// <returns>Keys.</returns>
        public static List<string> Keys(string prefix, int count)
        {
            List<string> keys = new List<string>();
            for (int i = 0; i < count; i++) keys.Add(prefix + i);
            return keys;
        }
    }
}
