namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;

    /// <summary>
    /// Store-level helpers for the Memory accounting, eviction, and expiry suites: build stores, insert and
    /// mutate entries the way the Memory engine will (holding the key's stripe), and recount bytes.
    /// </summary>
    public static class MemoryTestHelper
    {
        /// <summary>
        /// The smallest memory limit the settings accept (16 MiB).
        /// </summary>
        public static long SixteenMiB
        {
            get
            {
                return 16L * 1024 * 1024;
            }
        }

        /// <summary>
        /// The skip reason for cases that need the Memory engine, RESP, or the server.
        /// </summary>
        public static string NeedsEngine
        {
            get
            {
                return "Needs the Memory engine and server wiring (M6)";
            }
        }

        /// <summary>
        /// A fresh Memory data-type engine over its own 256 MiB <c>noeviction</c> store (disposed with the engine),
        /// for the engine contract suite (T-ENG).
        /// </summary>
        /// <returns>The engine.</returns>
        public static IDataTypeEngine NewEngine()
        {
            return new MemoryDataTypeEngine(TestTarget.NewStore(), null, true);
        }

        /// <summary>
        /// Build a store with an explicit limit, policy, sample size, and clock.
        /// </summary>
        /// <param name="maxMemoryBytes">Memory limit.</param>
        /// <param name="policy">Eviction policy name.</param>
        /// <param name="sampleSize">Eviction sample size (64 samples every key of a small store, so LRU, LFU, and
        /// TTL choices are exact).</param>
        /// <param name="clock">Clock, or null for the system clock.</param>
        /// <returns>The store.</returns>
        public static MemoryStore NewStore(long maxMemoryBytes, string policy, int sampleSize = 5, IMemoryClock? clock = null)
        {
            MemoryStorageSettings settings = new MemoryStorageSettings
            {
                MaxMemoryBytes = maxMemoryBytes,
                EvictionPolicy = policy,
                EvictionSampleSize = sampleSize
            };
            return new MemoryStore(settings, clock);
        }

        /// <summary>
        /// Create a container in a store.
        /// </summary>
        /// <param name="store">Store.</param>
        /// <returns>The container.</returns>
        public static MemoryContainer NewContainer(MemoryStore store)
        {
            return store.CreateContainer(new Container { Name = DbTest.NewContainerName() });
        }

        /// <summary>
        /// Insert an entry holding the key's stripe, as the engine does.
        /// </summary>
        /// <param name="store">Store.</param>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="value">Value.</param>
        /// <param name="expiresUtc">Expiry, or null.</param>
        /// <param name="labels">Labels, or null.</param>
        /// <param name="tags">Tags, or null.</param>
        /// <param name="metadataObjectBytes">Metadata object bytes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The entry.</returns>
        public static async Task<MemoryEntry> PutAsync(MemoryStore store, MemoryContainer container, string key, MemoryValue value, DateTime? expiresUtc = null, List<string>? labels = null, Dictionary<string, string>? tags = null, long metadataObjectBytes = 0, CancellationToken token = default)
        {
            Extent metadata = DbTest.MakeExtent(container.Id, key, value is MemoryStringValue ? ((MemoryStringValue)value).Length : 0, labels, tags);
            metadata.ValueType = value.ValueType;
            metadata.ExpiresUtc = expiresUtc;
            int stripe = store.Locks.GetStripe(container.Id, key);
            await store.Locks.WaitAsync(stripe, token).ConfigureAwait(false);
            try
            {
                MemoryEntry? existing = store.GetEntryForWrite(container, key);
                if (existing != null) store.RemoveEntry(container, existing, MemoryRemovalReasonEnum.Deleted, true, true);
                return store.InsertEntry(container, metadata, value, metadataObjectBytes, 0);
            }
            finally
            {
                store.Locks.Release(stripe);
            }
        }

        /// <summary>
        /// Mutate an entry's value holding its stripe: reserve the expected growth, apply the change, settle.
        /// </summary>
        /// <param name="store">Store.</param>
        /// <param name="entry">Entry.</param>
        /// <param name="expectedGrowth">Bytes to reserve before the change (zero or less for shrinking
        /// changes).</param>
        /// <param name="change">The change.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The change in accounted bytes.</returns>
        public static async Task<long> MutateAsync(MemoryStore store, MemoryEntry entry, long expectedGrowth, Action change, CancellationToken token = default)
        {
            int stripe = store.Locks.GetStripe(entry.ContainerId, entry.Key);
            await store.Locks.WaitAsync(stripe, token).ConfigureAwait(false);
            try
            {
                long reserved = store.ReserveBytes(expectedGrowth);
                try
                {
                    change();
                }
                catch (Exception)
                {
                    store.ReleaseBytes(reserved);
                    throw;
                }
                return store.ApplyEntryDelta(entry, reserved);
            }
            finally
            {
                store.Locks.Release(stripe);
            }
        }

        /// <summary>
        /// Sum the accounted bytes of every entry in the store.
        /// </summary>
        /// <param name="store">Store.</param>
        /// <returns>Bytes.</returns>
        public static long RecountEntryBytes(MemoryStore store)
        {
            long total = 0;
            foreach (MemoryContainer container in store.GetContainers())
            {
                foreach (MemoryEntry entry in container.SnapshotEntries()) total += entry.AccountedBytes;
            }
            return total;
        }

        /// <summary>
        /// Whether a key is present (live or expired, not removed).
        /// </summary>
        /// <param name="store">Store.</param>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <returns>True when present.</returns>
        public static bool Has(MemoryStore store, MemoryContainer container, string key)
        {
            return store.GetEntryIncludingExpired(container, key) != null;
        }

        /// <summary>
        /// A byte array of a repeating pattern.
        /// </summary>
        /// <param name="length">Length.</param>
        /// <returns>Bytes.</returns>
        public static byte[] Pattern(int length)
        {
            byte[] data = new byte[length];
            for (int i = 0; i < length; i++) data[i] = (byte)((i * 31 + 7) % 251);
            return data;
        }
    }
}
