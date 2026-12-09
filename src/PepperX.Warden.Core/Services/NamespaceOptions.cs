namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Container namespace behavior (W7, D2). Values are read on every use, so changes apply to the next operation;
    /// the reconcile interval applies at the next pass. Setting a property replaces its whole value.
    /// </summary>
    public class NamespaceOptions
    {
        /// <summary>
        /// The reserved prefix of Warden's own containers (<c>wx-system-</c>), never created, adopted, or mapped to a
        /// tenant whatever <see cref="BackendPrefix"/> is.
        /// </summary>
        public const string SystemPrefix = "wx-system-";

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
        /// Container names no tenant may create and no administrator may adopt (W7.6), compared case-insensitively.
        /// Default empty. Never null; null entries are dropped.
        /// </summary>
        public List<string> ReservedNames
        {
            get
            {
                return _ReservedNames;
            }
            set
            {
                List<string> list = new List<string>();
                if (value != null)
                {
                    foreach (string name in value)
                    {
                        if (!String.IsNullOrWhiteSpace(name)) list.Add(name.Trim().ToLowerInvariant());
                    }
                }

                _ReservedNames = list;
            }
        }

        /// <summary>
        /// RESP database indexes (<c>SELECT n</c>) each tenant can use, 0 to this value minus 1 (W7.5). Default 16,
        /// minimum 1, maximum 256.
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
        /// Prefix of the default container a tenant's unmapped <c>SELECT n</c> reaches (<c>resp</c> gives
        /// <c>resp0</c>, <c>resp1</c>, ...), matching PepperX's <c>Resp.ContainerPrefix</c>. Default <c>resp</c>.
        /// 1 to 32 lowercase letters, digits, or hyphens, starting with a letter or digit.
        /// </summary>
        /// <exception cref="ArgumentException">The value breaks those rules.</exception>
        public string RespContainerPrefix
        {
            get
            {
                return _RespContainerPrefix;
            }
            set
            {
                if (String.IsNullOrEmpty(value) || value.Length > 32 || value[0] == '-') throw new ArgumentException("RespContainerPrefix must be 1 to 32 characters starting with a letter or digit.", nameof(RespContainerPrefix));
                foreach (char c in value)
                {
                    bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-';
                    if (!ok) throw new ArgumentException("RespContainerPrefix may contain only lowercase letters, digits, and hyphens.", nameof(RespContainerPrefix));
                }

                _RespContainerPrefix = value;
            }
        }

        /// <summary>
        /// How long a resolved name stays in a replica's cache while the invalidation channel is connected, in seconds
        /// (W7.1). Default 300, minimum 1, maximum 86400. Invalidations normally remove entries first; the lifetime
        /// bounds the damage of a lost message.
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
        /// How long a resolved name stays cached when there is no invalidation channel or it is disconnected, in
        /// milliseconds. Default 2000, minimum 0 (no caching: every resolution reads the database), maximum 60000.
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
        /// Most cached names per replica. Default 100,000, minimum 1. When full, the cache is cleared.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is below 1.</exception>
        public int CacheMaxEntries
        {
            get
            {
                return _CacheMaxEntries;
            }
            set
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
                _CacheMaxEntries = value;
            }
        }

        /// <summary>
        /// Time between reconciler passes, in seconds (W7.4). Default 60, minimum 1, maximum 86400.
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
        /// How long a <c>Provisioning</c> or <c>Deleting</c> record is left to the replica running the operation before
        /// the reconciler takes it over, in seconds. Default 120, minimum 0, maximum 86400.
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

        private string _BackendPrefix = "wx-";
        private List<string> _ReservedNames = new List<string>();
        private int _RespDatabasesPerTenant = 16;
        private string _RespContainerPrefix = "resp";
        private int _CacheSeconds = 300;
        private int _FallbackCacheMs = 2000;
        private int _CacheMaxEntries = 100000;
        private int _ReconcileIntervalSeconds = 60;
        private int _PendingGraceSeconds = 120;
    }
}
