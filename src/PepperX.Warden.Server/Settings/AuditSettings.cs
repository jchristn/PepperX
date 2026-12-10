namespace PepperX.Warden.Server.Settings
{
    using System;

    /// <summary>
    /// Audit retention and sampling.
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

        private int _RetentionDays = 365;
        private int _CredentialUsedIntervalSeconds = 300;
    }
}
