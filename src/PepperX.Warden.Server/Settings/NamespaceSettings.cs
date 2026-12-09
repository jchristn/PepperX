namespace PepperX.Warden.Server.Settings
{
    using System;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Services;

    /// <summary>
    /// Frontend and backend container names (D2).
    /// </summary>
    public class NamespaceSettings
    {
        /// <summary>
        /// Prefix of every backend container name Warden creates in PepperX. Default <c>wx-</c>. 1 to 16 lowercase
        /// letters, digits, or hyphens, starting with a letter or digit.
        /// </summary>
        /// <exception cref="ArgumentException">The value breaks those rules.</exception>
        public string BackendPrefix
        {
            get
            {
                return _BackendPrefix;
            }
            set
            {
                if (String.IsNullOrEmpty(value) || value.Length > 16) throw new ArgumentException("BackendPrefix must be 1 to 16 characters.", nameof(BackendPrefix));
                if (value[0] == '-') throw new ArgumentException("BackendPrefix must start with a letter or digit.", nameof(BackendPrefix));
                foreach (char c in value)
                {
                    bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-';
                    if (!ok) throw new ArgumentException("BackendPrefix may contain only lowercase letters, digits, and hyphens.", nameof(BackendPrefix));
                }

                _BackendPrefix = value;
            }
        }

        /// <summary>
        /// RESP database indexes (<c>SELECT n</c>) each tenant can map to containers. Default 16, minimum 1,
        /// maximum 256.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 256.</exception>
        public int RespDatabasesPerTenant
        {
            get
            {
                return _RespDatabasesPerTenant;
            }
            set
            {
                if (value < 1 || value > 256) throw new ArgumentOutOfRangeException(nameof(RespDatabasesPerTenant), "RespDatabasesPerTenant must be between 1 and 256.");
                _RespDatabasesPerTenant = value;
            }
        }

        /// <summary>
        /// Frontend container names no tenant may create. Default empty. Never null.
        /// </summary>
        public List<string> ReservedNames
        {
            get
            {
                return _ReservedNames;
            }
            set
            {
                _ReservedNames = value ?? new List<string>();
            }
        }

        /// <summary>
        /// How long a replica caches a resolved container name while the shared invalidation channel is connected, in
        /// seconds (W7.1). Default 300, minimum 1, maximum 86400.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 86400.</exception>
        public int CacheSeconds
        {
            get
            {
                return _CacheSeconds;
            }
            set
            {
                if (value < 1 || value > 86400) throw new ArgumentOutOfRangeException(nameof(CacheSeconds), "CacheSeconds must be between 1 and 86400.");
                _CacheSeconds = value;
            }
        }

        /// <summary>
        /// How long a replica caches a resolved container name without the shared invalidation channel, in
        /// milliseconds. Default 2000, minimum 0 (no caching), maximum 60000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 0 to 60000.</exception>
        public int FallbackCacheMs
        {
            get
            {
                return _FallbackCacheMs;
            }
            set
            {
                if (value < 0 || value > 60000) throw new ArgumentOutOfRangeException(nameof(FallbackCacheMs), "FallbackCacheMs must be between 0 and 60000.");
                _FallbackCacheMs = value;
            }
        }

        /// <summary>
        /// Time between container reconciler passes, in seconds (W7.4). Default 60, minimum 1, maximum 86400.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 86400.</exception>
        public int ReconcileIntervalSeconds
        {
            get
            {
                return _ReconcileIntervalSeconds;
            }
            set
            {
                if (value < 1 || value > 86400) throw new ArgumentOutOfRangeException(nameof(ReconcileIntervalSeconds), "ReconcileIntervalSeconds must be between 1 and 86400.");
                _ReconcileIntervalSeconds = value;
            }
        }

        /// <summary>
        /// How long a container create or delete in flight is left alone before the reconciler finishes or rolls it
        /// back, in seconds. Default 120, minimum 0, maximum 86400.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 0 to 86400.</exception>
        public int PendingGraceSeconds
        {
            get
            {
                return _PendingGraceSeconds;
            }
            set
            {
                if (value < 0 || value > 86400) throw new ArgumentOutOfRangeException(nameof(PendingGraceSeconds), "PendingGraceSeconds must be between 0 and 86400.");
                _PendingGraceSeconds = value;
            }
        }

        /// <summary>
        /// Build the Core options these settings describe.
        /// </summary>
        /// <returns>New options. Never null.</returns>
        public NamespaceOptions ToOptions()
        {
            NamespaceOptions options = new NamespaceOptions();
            options.BackendPrefix = BackendPrefix;
            options.ReservedNames = new List<string>(ReservedNames);
            options.RespDatabasesPerTenant = RespDatabasesPerTenant;
            options.CacheSeconds = CacheSeconds;
            options.FallbackCacheMs = FallbackCacheMs;
            options.ReconcileIntervalSeconds = ReconcileIntervalSeconds;
            options.PendingGraceSeconds = PendingGraceSeconds;
            return options;
        }

        private string _BackendPrefix = "wx-";
        private int _RespDatabasesPerTenant = 16;
        private List<string> _ReservedNames = new List<string>();
        private int _CacheSeconds = 300;
        private int _FallbackCacheMs = 2000;
        private int _ReconcileIntervalSeconds = 60;
        private int _PendingGraceSeconds = 120;
    }
}
