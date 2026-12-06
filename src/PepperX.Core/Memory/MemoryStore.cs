namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Threading;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;

    /// <summary>
    /// Everything a Memory-mode node stores, in process memory. The Memory metadata driver, the Memory storage
    /// driver, and the Memory data-type engine are adapters over one store, so every service runs unchanged.
    /// The store owns the payload table (string payloads and multipart parts), container manifests, the
    /// accountant, and admission against the memory limit. This type is thread-safe.
    /// </summary>
    public sealed class MemoryStore : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// The clock used for expiry, the LRU clock, and the LFU decay.
        /// </summary>
        public IMemoryClock Clock
        {
            get
            {
                return _Clock;
            }
        }

        /// <summary>
        /// The accountant.
        /// </summary>
        public MemoryAccountant Accountant
        {
            get
            {
                return _Accountant;
            }
        }

        /// <summary>
        /// The memory limit in effect, in bytes.
        /// </summary>
        public long MaxMemoryBytes
        {
            get
            {
                return Volatile.Read(ref _MaxMemoryBytes);
            }
        }

        /// <summary>
        /// The largest string value accepted, in bytes.
        /// </summary>
        public long MaxObjectBytes
        {
            get
            {
                return Volatile.Read(ref _MaxObjectBytes);
            }
        }

        /// <summary>
        /// The eviction policy in effect.
        /// </summary>
        public EvictionPolicyEnum EvictionPolicy
        {
            get
            {
                return (EvictionPolicyEnum)Volatile.Read(ref _EvictionPolicy);
            }
        }

        /// <summary>
        /// Keys sampled per eviction (Redis <c>maxmemory-samples</c>).
        /// </summary>
        public int EvictionSampleSize
        {
            get
            {
                return Volatile.Read(ref _EvictionSampleSize);
            }
        }

        /// <summary>
        /// Message of the exception thrown when admission refuses a write; Redis's OOM error text.
        /// </summary>
        public static string OutOfMemoryMessage
        {
            get
            {
                return _OutOfMemoryMessage;
            }
        }

        #endregion

        #region Private-Members

        private static readonly string _OutOfMemoryMessage = "OOM command not allowed when used memory > 'maxmemory'.";

        private readonly IMemoryClock _Clock;
        private readonly MemoryAccountant _Accountant = new MemoryAccountant();
        private readonly ConcurrentDictionary<string, MemoryPayloadRecord> _Payloads = new ConcurrentDictionary<string, MemoryPayloadRecord>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, ContainerManifest> _Manifests = new ConcurrentDictionary<string, ContainerManifest>(StringComparer.Ordinal);
        private long _MaxMemoryBytes;
        private long _MaxObjectBytes;
        private int _EvictionPolicy;
        private int _EvictionSampleSize;
        private bool _Disposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty store.
        /// </summary>
        /// <param name="settings">Memory-mode settings, or null for the defaults.</param>
        /// <param name="clock">Clock, or null for the system clock.</param>
        public MemoryStore(MemoryStorageSettings? settings = null, IMemoryClock? clock = null)
        {
            _Clock = clock ?? SystemMemoryClock.Instance;
            ApplySettings(settings ?? new MemoryStorageSettings());
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Apply Memory-mode settings. The memory limit, policy, and sample size change live.
        /// </summary>
        /// <param name="settings">Settings.</param>
        public void ApplySettings(MemoryStorageSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            Volatile.Write(ref _MaxMemoryBytes, settings.ResolveMaxMemoryBytes());
            Volatile.Write(ref _MaxObjectBytes, settings.MaxObjectBytes);
            Volatile.Write(ref _EvictionPolicy, (int)settings.GetEvictionPolicy());
            Volatile.Write(ref _EvictionSampleSize, settings.EvictionSampleSize);
        }

        /// <summary>
        /// Reserve bytes for growth against the memory limit. Growth of zero or less always succeeds.
        /// </summary>
        /// <param name="growthBytes">Bytes the caller is about to add.</param>
        /// <returns>The bytes reserved (zero when <paramref name="growthBytes"/> is zero or less). The caller
        /// turns the reservation into real bytes or gives it back with <see cref="ReleaseBytes"/>.</returns>
        /// <exception cref="InsufficientStorageException">The growth does not fit under the limit.</exception>
        public long ReserveBytes(long growthBytes)
        {
            if (growthBytes <= 0) return 0;
            if (_Accountant.TryReserve(growthBytes, MaxMemoryBytes)) return growthBytes;
            throw new InsufficientStorageException(_OutOfMemoryMessage);
        }

        /// <summary>
        /// Give back a reservation that was not used.
        /// </summary>
        /// <param name="reservedBytes">Bytes reserved.</param>
        public void ReleaseBytes(long reservedBytes)
        {
            if (reservedBytes > 0) _Accountant.Release(reservedBytes);
        }

        /// <summary>
        /// Add a payload record whose bytes were reserved by the caller. The reservation becomes staged bytes.
        /// A record already stored at the same location is replaced and its bytes released.
        /// </summary>
        /// <param name="record">Record.</param>
        /// <param name="reservedBytes">Bytes the caller reserved for it; any difference from the record's
        /// accounted bytes is settled here.</param>
        public void AddPayloadRecord(MemoryPayloadRecord record, long reservedBytes)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));

            _Accountant.Charge(record.AccountedBytes - reservedBytes);
            _Accountant.AddStagedBytes(record.AccountedBytes);

            MemoryPayloadRecord? prior = null;
            _Payloads.AddOrUpdate(record.Location, record, (location, existing) =>
            {
                prior = existing;
                return record;
            });

            if (prior != null && !ReferenceEquals(prior, record)) ReleaseRecord(prior);
        }

        /// <summary>
        /// Look up a payload record.
        /// </summary>
        /// <param name="location">Location.</param>
        /// <param name="record">The record when found.</param>
        /// <returns>True when found.</returns>
        public bool TryGetPayloadRecord(string location, out MemoryPayloadRecord record)
        {
            if (String.IsNullOrEmpty(location))
            {
                record = null!;
                return false;
            }

            MemoryPayloadRecord? found;
            bool ok = _Payloads.TryGetValue(location, out found);
            record = found!;
            return ok;
        }

        /// <summary>
        /// Remove a payload record. Its bytes are released unless a live entry still owns the payload, in which
        /// case they are released when that entry goes.
        /// </summary>
        /// <param name="location">Location.</param>
        /// <returns>True when a record was removed.</returns>
        public bool RemovePayloadRecord(string location)
        {
            if (String.IsNullOrEmpty(location)) return false;
            MemoryPayloadRecord? removed;
            if (!_Payloads.TryRemove(location, out removed)) return false;
            ReleaseRecord(removed);
            return true;
        }

        /// <summary>
        /// Locations of every stored record, extents and parts.
        /// </summary>
        /// <returns>Snapshot of the records.</returns>
        public List<MemoryPayloadRecord> SnapshotPayloadRecords()
        {
            return new List<MemoryPayloadRecord>(_Payloads.Values);
        }

        /// <summary>
        /// Write or replace a container manifest (a copy is kept).
        /// </summary>
        /// <param name="manifest">Manifest.</param>
        public void PutManifest(ContainerManifest manifest)
        {
            if (manifest == null) throw new ArgumentNullException(nameof(manifest));
            _Manifests[manifest.Id] = CopyManifest(manifest);
        }

        /// <summary>
        /// Read a container manifest (a copy).
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <returns>The manifest, or null.</returns>
        public ContainerManifest? GetManifest(string containerId)
        {
            ContainerManifest? manifest;
            if (String.IsNullOrEmpty(containerId) || !_Manifests.TryGetValue(containerId, out manifest)) return null;
            return CopyManifest(manifest);
        }

        /// <summary>
        /// Read every container manifest (copies).
        /// </summary>
        /// <returns>Manifests.</returns>
        public List<ContainerManifest> GetManifests()
        {
            List<ContainerManifest> result = new List<ContainerManifest>();
            foreach (ContainerManifest manifest in _Manifests.Values) result.Add(CopyManifest(manifest));
            return result;
        }

        /// <summary>
        /// Remove a container's manifest and every payload record stored for it.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <returns>Records removed.</returns>
        public int RemoveContainerStorage(string containerId)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            ContainerManifest? manifest;
            _Manifests.TryRemove(containerId, out manifest);

            int removed = 0;
            foreach (KeyValuePair<string, MemoryPayloadRecord> pair in _Payloads)
            {
                if (!String.Equals(pair.Value.ContainerId, containerId, StringComparison.Ordinal)) continue;
                if (RemovePayloadRecord(pair.Key)) removed++;
            }

            return removed;
        }

        /// <summary>
        /// Stop background work. Idempotent.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
        }

        #endregion

        #region Private-Methods

        private void ReleaseRecord(MemoryPayloadRecord record)
        {
            lock (record)
            {
                if (record.Removed) return;
                record.SetRemoved();
                if (record.Owned) return;
            }

            _Accountant.AddStagedBytes(-record.AccountedBytes);
            _Accountant.Release(record.AccountedBytes);
        }

        private static ContainerManifest CopyManifest(ContainerManifest source)
        {
            return new ContainerManifest
            {
                Id = source.Id,
                Name = source.Name,
                Tags = new Dictionary<string, string>(source.Tags),
                CreatedUtc = source.CreatedUtc,
                RespDatabaseIndex = source.RespDatabaseIndex,
                MultipartUploadExpiryDays = source.MultipartUploadExpiryDays,
                DefaultTtlSeconds = source.DefaultTtlSeconds,
                Cache = source.Cache.Clone()
            };
        }

        #endregion
    }
}
