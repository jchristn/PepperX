namespace PepperX.Warden.Server.Settings
{
    using System;

    /// <summary>
    /// Audit retention and sampling, and the throttle of callers refused too often.
    /// </summary>
    public class AuditSettings
    {
        /// <summary>
        /// Days an audit record is kept. Default 365, minimum 1, maximum 3650.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 3650.</exception>
        public int RetentionDays
        {
            get
            {
                return _RetentionDays;
            }
            set
            {
                if (value < 1 || value > 3650) throw new ArgumentOutOfRangeException(nameof(RetentionDays), "RetentionDays must be between 1 and 3650.");
                _RetentionDays = value;
            }
        }

        /// <summary>
        /// Shortest interval, in seconds, between two <c>CredentialUsed</c> records for one credential on one replica, so
        /// a credential used on every request writes one record per interval. 0 turns the record off. Default 300,
        /// minimum 0, maximum 86400.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 0 to 86400.</exception>
        public int CredentialUsedIntervalSeconds
        {
            get
            {
                return _CredentialUsedIntervalSeconds;
            }
            set
            {
                if (value < 0 || value > 86400) throw new ArgumentOutOfRangeException(nameof(CredentialUsedIntervalSeconds), "CredentialUsedIntervalSeconds must be between 0 and 86400.");
                _CredentialUsedIntervalSeconds = value;
            }
        }

        /// <summary>
        /// Refusals of one caller (a principal, a key or user that was tried, or a client address) within <see
        /// cref="ThrottleWindowSeconds"/> that it may have on a replica; one more throttles it, so its requests get
        /// <c>429</c> without being evaluated, and are counted in one audit record instead of one each. 0 turns the
        /// throttle off. Default 100, minimum 0, maximum 1000000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 0 to 1000000.</exception>
        public int ThrottleRefusals
        {
            get
            {
                return _ThrottleRefusals;
            }
            set
            {
                if (value < 0 || value > 1000000) throw new ArgumentOutOfRangeException(nameof(ThrottleRefusals), "ThrottleRefusals must be between 0 and 1000000.");
                _ThrottleRefusals = value;
            }
        }

        /// <summary>
        /// Seconds, from a caller's first counted refusal, in which its refusals are counted. Default 5, minimum 1, maximum
        /// 3600.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 3600.</exception>
        public int ThrottleWindowSeconds
        {
            get
            {
                return _ThrottleWindowSeconds;
            }
            set
            {
                if (value < 1 || value > 3600) throw new ArgumentOutOfRangeException(nameof(ThrottleWindowSeconds), "ThrottleWindowSeconds must be between 1 and 3600.");
                _ThrottleWindowSeconds = value;
            }
        }

        /// <summary>
        /// Seconds a throttled caller stays throttled, counted again from each request it makes while it is. Default 5,
        /// minimum 1, maximum 3600.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 3600.</exception>
        public int ThrottleSeconds
        {
            get
            {
                return _ThrottleSeconds;
            }
            set
            {
                if (value < 1 || value > 3600) throw new ArgumentOutOfRangeException(nameof(ThrottleSeconds), "ThrottleSeconds must be between 1 and 3600.");
                _ThrottleSeconds = value;
            }
        }

        private int _RetentionDays = 365;
        private int _CredentialUsedIntervalSeconds = 300;
        private int _ThrottleRefusals = 100;
        private int _ThrottleWindowSeconds = 5;
        private int _ThrottleSeconds = 5;
    }
}
