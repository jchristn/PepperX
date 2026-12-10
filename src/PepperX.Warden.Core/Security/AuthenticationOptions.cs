namespace PepperX.Warden.Core.Security
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Authentication options, filled from <c>Auth</c> and <c>Security</c> settings by the server.
    /// </summary>
    public class AuthenticationOptions
    {
        /// <summary>
        /// Token lifetime for user sessions, in seconds. Default 3600.
        /// </summary>
        public int UserTokenLifetimeSeconds { get; set; } = 3600;

        /// <summary>
        /// Token lifetime for credential sessions, in seconds. Default 3600.
        /// </summary>
        public int CredentialTokenLifetimeSeconds { get; set; } = 3600;

        /// <summary>
        /// Token lifetime for administrator sessions, in seconds. Default 900.
        /// </summary>
        public int AdministratorTokenLifetimeSeconds { get; set; } = 900;

        /// <summary>
        /// Longest a session may be kept alive by refreshing, from its creation, in seconds (the refresh window).
        /// Default 604800 (7 days).
        /// </summary>
        public int SessionLifetimeSeconds { get; set; } = 604800;

        /// <summary>
        /// Allowed clock skew for signed requests, in seconds; also how long nonces are remembered. Default 300.
        /// </summary>
        public int SignedRequestClockSkewSeconds { get; set; } = 300;

        /// <summary>
        /// Failed authentication attempts allowed per window, per source address and per account key. Default 10.
        /// </summary>
        public int RateLimitAttempts { get; set; } = 10;

        /// <summary>
        /// Rate limit window, in seconds. Default 300.
        /// </summary>
        public int RateLimitWindowSeconds { get; set; } = 300;

        /// <summary>
        /// Whether <c>x-password</c> and <c>x-secret-key</c> are accepted without TLS (Q6). Default false.
        /// </summary>
        public bool AllowSecretsWithoutTls { get; set; } = false;

        /// <summary>
        /// Administrator API keys (<c>x-api-key</c>), accepted on the management port only. Never null.
        /// </summary>
        public List<string> AdminApiKeys
        {
            get
            {
                return _AdminApiKeys;
            }
            set
            {
                _AdminApiKeys = value ?? new List<string>();
            }
        }

        /// <summary>
        /// Shortest interval between <c>lastusedutc</c> writes for one session or credential. Default one minute.
        /// </summary>
        public TimeSpan TouchInterval { get; set; } = TimeSpan.FromMinutes(1);

        /// <summary>
        /// Shortest interval between two <c>CredentialUsed</c> audit records for one credential on this replica, so a
        /// credential on a hot path writes one record per interval rather than one per request. Zero or less turns the
        /// record off. Default five minutes.
        /// </summary>
        public TimeSpan CredentialUsedAuditInterval { get; set; } = TimeSpan.FromMinutes(5);

        private List<string> _AdminApiKeys = new List<string>();
    }
}
