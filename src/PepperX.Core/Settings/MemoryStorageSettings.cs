namespace PepperX.Core.Settings
{
    using System;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;

    /// <summary>
    /// Memory-mode storage configuration: the memory limit, eviction, expiry sampling, and key locking.
    /// Ignored in Durable mode.
    /// </summary>
    public class MemoryStorageSettings
    {
        #region Public-Members

        /// <summary>
        /// Memory limit in bytes for everything the node stores. <c>0</c> (the default) means 75% of the
        /// memory available to the process, which honors a container's cgroup limit. Any other value is
        /// clamped to the range 16 MiB to 1 TiB.
        /// </summary>
        public long MaxMemoryBytes
        {
            get
            {
                return _MaxMemoryBytes;
            }
            set
            {
                _MaxMemoryBytes = value <= 0 ? 0 : Math.Clamp(value, _MinMemoryBytes, _MaxMemoryCeiling);
            }
        }

        /// <summary>
        /// Eviction policy by its Redis name (<c>noeviction</c>, <c>allkeys-lru</c>, <c>allkeys-lfu</c>,
        /// <c>allkeys-random</c>, <c>volatile-lru</c>, <c>volatile-lfu</c>, <c>volatile-random</c>,
        /// <c>volatile-ttl</c>). Case-insensitive; PascalCase names are also accepted and normalized to the
        /// Redis name. An unknown name is kept as given and reported by <see cref="Validate"/>. Default
        /// <c>noeviction</c>.
        /// </summary>
        public string EvictionPolicy
        {
            get
            {
                return _EvictionPolicy;
            }
            set
            {
                EvictionPolicyEnum parsed;
                if (EvictionPolicyNames.TryParse(value, out parsed)) _EvictionPolicy = EvictionPolicyNames.ToRedisName(parsed);
                else _EvictionPolicy = value == null ? "noeviction" : value.Trim();
            }
        }

        /// <summary>
        /// Keys sampled per eviction (Redis <c>maxmemory-samples</c>). Clamped to the range 1 to 64. Default 5.
        /// </summary>
        public int EvictionSampleSize
        {
            get
            {
                return _EvictionSampleSize;
            }
            set
            {
                _EvictionSampleSize = Math.Clamp(value, 1, 64);
            }
        }

        /// <summary>
        /// Maximum size of one string value in bytes. Clamped to the range 1 KiB to 1 TiB; must not exceed
        /// <c>Storage.MaxObjectBytes</c> (checked by validation). It may exceed the memory limit, as Redis's
        /// <c>proto-max-bulk-len</c> may exceed <c>maxmemory</c>; such a write is refused by admission
        /// instead. Default 512 MiB, Redis's limit.
        /// </summary>
        public long MaxObjectBytes
        {
            get
            {
                return _MaxObjectBytes;
            }
            set
            {
                _MaxObjectBytes = Math.Clamp(value, 1024L, _MaxMemoryCeiling);
            }
        }

        /// <summary>
        /// Interval between active expiry passes in milliseconds. Clamped to the range 10 to 10,000. Default
        /// 100.
        /// </summary>
        public int ActiveExpiryIntervalMs
        {
            get
            {
                return _ActiveExpiryIntervalMs;
            }
            set
            {
                _ActiveExpiryIntervalMs = Math.Clamp(value, 10, 10000);
            }
        }

        /// <summary>
        /// Keys with an expiry sampled per active expiry round. Clamped to the range 1 to 1,000. Default 20.
        /// </summary>
        public int ActiveExpirySampleSize
        {
            get
            {
                return _ActiveExpirySampleSize;
            }
            set
            {
                _ActiveExpirySampleSize = Math.Clamp(value, 1, 1000);
            }
        }

        /// <summary>
        /// Number of key lock stripes. Clamped to the range 64 to 65,536 and rounded up to a power of two.
        /// Default 4,096.
        /// </summary>
        public int LockStripes
        {
            get
            {
                return _LockStripes;
            }
            set
            {
                int clamped = Math.Clamp(value, 64, 65536);
                _LockStripes = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)clamped);
            }
        }

        #endregion

        #region Private-Members

        private static readonly long _MinMemoryBytes = 16L * 1024 * 1024;
        private static readonly long _MaxMemoryCeiling = 1099511627776L;

        private long _MaxMemoryBytes = 0;
        private string _EvictionPolicy = "noeviction";
        private int _EvictionSampleSize = 5;
        private long _MaxObjectBytes = 536870912L;
        private int _ActiveExpiryIntervalMs = 100;
        private int _ActiveExpirySampleSize = 20;
        private int _LockStripes = 4096;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate Memory-mode storage settings.
        /// </summary>
        public MemoryStorageSettings()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The configured eviction policy; <see cref="EvictionPolicyEnum.NoEviction"/> when the name is unknown.
        /// </summary>
        /// <returns>Eviction policy.</returns>
        public EvictionPolicyEnum GetEvictionPolicy()
        {
            EvictionPolicyEnum policy;
            return EvictionPolicyNames.TryParse(_EvictionPolicy, out policy) ? policy : EvictionPolicyEnum.NoEviction;
        }

        /// <summary>
        /// The memory limit in effect: <see cref="MaxMemoryBytes"/>, or 75% of available memory when it is 0.
        /// </summary>
        /// <returns>Limit in bytes.</returns>
        public long ResolveMaxMemoryBytes()
        {
            if (_MaxMemoryBytes > 0) return _MaxMemoryBytes;
            return DeriveLimit(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);
        }

        /// <summary>
        /// The limit derived from an amount of available memory: 75% of it, at least 16 MiB.
        /// </summary>
        /// <param name="availableBytes">Memory available to the process.</param>
        /// <returns>Limit in bytes.</returns>
        public static long DeriveLimit(long availableBytes)
        {
            long derived = availableBytes / 4 * 3;
            return Math.Max(derived, _MinMemoryBytes);
        }

        /// <summary>
        /// Report cross-field and name errors.
        /// </summary>
        /// <param name="maxObjectBytesCeiling">The node-wide <c>Storage.MaxObjectBytes</c>.</param>
        /// <param name="error">Reason, naming the field, when the result is false.</param>
        /// <returns>True when valid.</returns>
        public bool Validate(long maxObjectBytesCeiling, out string? error)
        {
            EvictionPolicyEnum policy;
            if (!EvictionPolicyNames.TryParse(_EvictionPolicy, out policy))
            {
                error = "Storage.Memory.EvictionPolicy '" + _EvictionPolicy + "' is not a known policy. Use noeviction, allkeys-lru, allkeys-lfu, allkeys-random, volatile-lru, volatile-lfu, volatile-random, or volatile-ttl.";
                return false;
            }

            if (_MaxObjectBytes > maxObjectBytesCeiling)
            {
                error = "Storage.Memory.MaxObjectBytes (" + _MaxObjectBytes + ") cannot exceed Storage.MaxObjectBytes (" + maxObjectBytesCeiling + ").";
                return false;
            }

            error = null;
            return true;
        }

        /// <summary>
        /// Create a deep copy.
        /// </summary>
        /// <returns>A copy carrying the same values.</returns>
        public MemoryStorageSettings Clone()
        {
            MemoryStorageSettings copy = new MemoryStorageSettings();
            copy._MaxMemoryBytes = _MaxMemoryBytes;
            copy._EvictionPolicy = _EvictionPolicy;
            copy._EvictionSampleSize = _EvictionSampleSize;
            copy._MaxObjectBytes = _MaxObjectBytes;
            copy._ActiveExpiryIntervalMs = _ActiveExpiryIntervalMs;
            copy._ActiveExpirySampleSize = _ActiveExpirySampleSize;
            copy._LockStripes = _LockStripes;
            return copy;
        }

        #endregion
    }
}
