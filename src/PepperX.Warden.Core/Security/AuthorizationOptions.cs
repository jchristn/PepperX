namespace PepperX.Warden.Core.Security
{
    using System;

    /// <summary>
    /// Authorization behavior (W5). Settings are read when a check runs, so changes apply to the next check; the cache
    /// size and poll interval apply when the cache and monitor are created.
    /// </summary>
    public class AuthorizationOptions
    {
        /// <summary>
        /// Intersect a credential's grants with its owning user's current access (<c>AUTHENTICATION.md</c>, step 7).
        /// Default true. When true, a credential without an owner is denied.
        /// </summary>
        public bool OwnerCeiling { get; set; } = true;

        /// <summary>
        /// The unassigned-principal compatibility fallback (<c>AUTHENTICATION.md</c>, Backward Compatibility): a user
        /// with no role assignment or legacy map receives <see cref="FallbackRoleName"/> at tenant scope, and a
        /// credential with no grants receives every permission in its tenant (still under the owner ceiling). Never
        /// applied to admin-class operations (W5.7). Default false (fail closed, D6).
        /// </summary>
        public bool UnassignedFallback { get; set; } = false;

        /// <summary>
        /// Built-in role given to unassigned users when <see cref="UnassignedFallback"/> is on. Default
        /// <see cref="BuiltInRoles.TenantMember"/>. Never null or empty.
        /// </summary>
        public string FallbackRoleName
        {
            get
            {
                return _FallbackRoleName;
            }
            set
            {
                ArgumentException.ThrowIfNullOrEmpty(value);
                _FallbackRoleName = value;
            }
        }

        /// <summary>
        /// Most cached effective permission sets. Default 100,000; minimum 1. When full, the cache is cleared.
        /// </summary>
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
        /// How often the authorization version counters are polled, in milliseconds (W5.8). Default 1000; minimum 50,
        /// maximum 60,000.
        /// </summary>
        public int VersionPollIntervalMs
        {
            get
            {
                return _VersionPollIntervalMs;
            }
            set
            {
                ArgumentOutOfRangeException.ThrowIfLessThan(value, 50);
                ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 60000);
                _VersionPollIntervalMs = value;
            }
        }

        private string _FallbackRoleName = BuiltInRoles.TenantMember;
        private int _CacheMaxEntries = 100000;
        private int _VersionPollIntervalMs = 1000;
    }
}
