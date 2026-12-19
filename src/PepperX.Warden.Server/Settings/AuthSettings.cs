namespace PepperX.Warden.Server.Settings
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Keys and limits for authentication (D9, D10, <c>AUTHENTICATION.md</c>). Keys are 32 bytes, base64 encoded.
    /// </summary>
    public class AuthSettings
    {
        /// <summary>
        /// AES-256-GCM key for bearer tokens (D9), base64 of 32 bytes. Every replica must share it. Null or all
        /// zero stops startup unless <see cref="SecuritySettings.AllowInsecureDefaultKeys"/> is true.
        /// </summary>
        public string? TokenEncryptionKey { get; set; } = null;

        /// <summary>
        /// Earlier token keys still accepted for reading tokens during a rotation. Never null.
        /// </summary>
        public List<string> PreviousTokenEncryptionKeys
        {
            get
            {
                return _PreviousTokenEncryptionKeys;
            }
            set
            {
                _PreviousTokenEncryptionKeys = value ?? new List<string>();
            }
        }

        /// <summary>
        /// AES-256-GCM key for credential secrets at rest (D10), base64 of 32 bytes. Null or all zero stops startup
        /// unless <see cref="SecuritySettings.AllowInsecureDefaultKeys"/> is true.
        /// </summary>
        public string? SecretEncryptionKey { get; set; } = null;

        /// <summary>
        /// Static administrator API keys (<c>AUTHENTICATION.md</c>, bootstrap access). Default empty. Never null.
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
        /// Lifetime of an access token, in seconds. Default 3600, minimum 60, maximum 86400.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 60 to 86400.</exception>
        public int AccessTokenLifetimeSeconds
        {
            get
            {
                return _AccessTokenLifetimeSeconds;
            }
            set
            {
                if (value < 60 || value > 86400) throw new ArgumentOutOfRangeException(nameof(AccessTokenLifetimeSeconds), "AccessTokenLifetimeSeconds must be between 60 and 86400.");
                _AccessTokenLifetimeSeconds = value;
            }
        }

        /// <summary>
        /// Lifetime of a refresh token and its session, in seconds. Default 604800 (7 days), minimum 300, maximum
        /// 7776000 (90 days).
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 300 to 7776000.</exception>
        public int SessionLifetimeSeconds
        {
            get
            {
                return _SessionLifetimeSeconds;
            }
            set
            {
                if (value < 300 || value > 7776000) throw new ArgumentOutOfRangeException(nameof(SessionLifetimeSeconds), "SessionLifetimeSeconds must be between 300 and 7776000.");
                _SessionLifetimeSeconds = value;
            }
        }

        /// <summary>
        /// Allowed clock skew for signed requests, in seconds. Default 300, minimum 30, maximum 3600.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 30 to 3600.</exception>
        public int SignedRequestClockSkewSeconds
        {
            get
            {
                return _SignedRequestClockSkewSeconds;
            }
            set
            {
                if (value < 30 || value > 3600) throw new ArgumentOutOfRangeException(nameof(SignedRequestClockSkewSeconds), "SignedRequestClockSkewSeconds must be between 30 and 3600.");
                _SignedRequestClockSkewSeconds = value;
            }
        }

        /// <summary>
        /// Failed logins allowed per client address in <see cref="LoginRateLimitWindowSeconds"/>, and ten times as many for one email from all
        /// addresses together.
        /// Default 10, minimum 1, maximum 10000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 10000.</exception>
        public int LoginRateLimitAttempts
        {
            get
            {
                return _LoginRateLimitAttempts;
            }
            set
            {
                if (value < 1 || value > 10000) throw new ArgumentOutOfRangeException(nameof(LoginRateLimitAttempts), "LoginRateLimitAttempts must be between 1 and 10000.");
                _LoginRateLimitAttempts = value;
            }
        }

        /// <summary>
        /// Window for <see cref="LoginRateLimitAttempts"/>, in seconds. Default 300, minimum 10, maximum 86400.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 10 to 86400.</exception>
        public int LoginRateLimitWindowSeconds
        {
            get
            {
                return _LoginRateLimitWindowSeconds;
            }
            set
            {
                if (value < 10 || value > 86400) throw new ArgumentOutOfRangeException(nameof(LoginRateLimitWindowSeconds), "LoginRateLimitWindowSeconds must be between 10 and 86400.");
                _LoginRateLimitWindowSeconds = value;
            }
        }

        /// <summary>
        /// How long, in seconds, a replica keeps an authenticated access key (its credential, owner, tenant, and account)
        /// before reading it from the database again. An entry is dropped at once when an identity or RBAC write
        /// changes the tenant's authorization version (on every replica, through the shared authorization channel), so
        /// this is only the backstop. Every request still checks its secret or signature, the credential's expiry, and
        /// its authorization. 0 turns the cache off, and every key request then reads the failed-sign-in counters from
        /// the shared state store, as before. Default 30, minimum 0, maximum 300.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 0 to 300.</exception>
        public int KeyCacheSeconds
        {
            get
            {
                return _KeyCacheSeconds;
            }
            set
            {
                if (value < 0 || value > 300) throw new ArgumentOutOfRangeException(nameof(KeyCacheSeconds), "KeyCacheSeconds must be between 0 and 300.");
                _KeyCacheSeconds = value;
            }
        }

        private List<string> _PreviousTokenEncryptionKeys = new List<string>();
        private List<string> _AdminApiKeys = new List<string>();
        private int _AccessTokenLifetimeSeconds = 3600;
        private int _SessionLifetimeSeconds = 604800;
        private int _SignedRequestClockSkewSeconds = 300;
        private int _LoginRateLimitAttempts = 10;
        private int _LoginRateLimitWindowSeconds = 300;
        private int _KeyCacheSeconds = 30;
    }
}
