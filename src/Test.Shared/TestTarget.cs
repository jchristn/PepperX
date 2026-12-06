namespace Test.Shared
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Memory;
    using PepperX.Core.Memory;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Memory;

    /// <summary>
    /// Helpers for running a suite per target (D26): suite naming and Memory store and driver construction.
    /// </summary>
    public static class TestTarget
    {
        /// <summary>
        /// Both targets, Durable first.
        /// </summary>
        public static TestTargetEnum[] All
        {
            get
            {
                return new TestTargetEnum[] { TestTargetEnum.Durable, TestTargetEnum.Memory };
            }
        }

        /// <summary>
        /// The suite identifier for a target: the base identifier for Durable (so existing identifiers are
        /// stable) and the base identifier with a <c>Memory</c> suffix for Memory.
        /// </summary>
        /// <param name="baseId">Base suite identifier.</param>
        /// <param name="target">Target.</param>
        /// <returns>Suite identifier.</returns>
        public static string SuiteId(string baseId, TestTargetEnum target)
        {
            return target == TestTargetEnum.Durable ? baseId : baseId + "Memory";
        }

        /// <summary>
        /// A display name tagged with the target.
        /// </summary>
        /// <param name="name">Display name.</param>
        /// <param name="target">Target.</param>
        /// <returns>Display name.</returns>
        public static string DisplayName(string name, TestTargetEnum target)
        {
            return target == TestTargetEnum.Durable ? name : "[Memory] " + name;
        }

        /// <summary>
        /// Build a Memory store with an explicit limit and policy.
        /// </summary>
        /// <param name="maxMemoryBytes">Memory limit (clamped to at least 16 MiB by the settings).</param>
        /// <param name="policy">Eviction policy name.</param>
        /// <param name="clock">Clock, or null for the system clock.</param>
        /// <param name="maxObjectBytes">Largest string, or 0 for the default.</param>
        /// <returns>The store.</returns>
        public static MemoryStore NewStore(long maxMemoryBytes = 256L * 1024 * 1024, string policy = "noeviction", IMemoryClock? clock = null, long maxObjectBytes = 0)
        {
            MemoryStorageSettings settings = new MemoryStorageSettings
            {
                MaxMemoryBytes = maxMemoryBytes,
                EvictionPolicy = policy
            };
            if (maxObjectBytes > 0) settings.MaxObjectBytes = maxObjectBytes;
            return new MemoryStore(settings, clock);
        }

        /// <summary>
        /// Build a Memory metadata driver that owns a store.
        /// </summary>
        /// <param name="store">Store (disposed with the driver).</param>
        /// <returns>The driver.</returns>
        public static MemoryMetadataDatabaseDriver NewMemoryMetadata(MemoryStore store)
        {
            return new MemoryMetadataDatabaseDriver(store, true);
        }

        /// <summary>
        /// Build and initialize a Memory storage driver over a store.
        /// </summary>
        /// <param name="store">Store.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The driver.</returns>
        public static async Task<MemoryExtentStorageDriver> NewMemoryStorageAsync(MemoryStore store, CancellationToken token = default)
        {
            MemoryExtentStorageDriver driver = new MemoryExtentStorageDriver(store);
            await driver.InitializeAsync(token).ConfigureAwait(false);
            return driver;
        }

        /// <summary>
        /// Build an initialized storage driver for a target: a disk driver over <paramref name="root"/>, or a
        /// Memory driver over a new store.
        /// </summary>
        /// <param name="target">Target.</param>
        /// <param name="root">Disk root (ignored for Memory).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The driver.</returns>
        public static async Task<IExtentStorageDriver> NewStorageAsync(TestTargetEnum target, string root, CancellationToken token = default)
        {
            if (target == TestTargetEnum.Memory) return await NewMemoryStorageAsync(NewStore(), token).ConfigureAwait(false);
            return await StorageTestHelper.NewDriverAsync(root, token).ConfigureAwait(false);
        }
    }
}
