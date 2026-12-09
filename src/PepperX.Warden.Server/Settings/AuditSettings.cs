namespace PepperX.Warden.Server.Settings
{
    using System;

    /// <summary>
    /// Audit retention.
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

        private int _RetentionDays = 365;
    }
}
