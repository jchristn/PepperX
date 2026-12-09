namespace PepperX.Sdk.Warden
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Warden's readiness answer (returned for both 200 and 503).
    /// </summary>
    public class WardenReadiness
    {
        #region Public-Members

        /// <summary>
        /// Whether Warden is ready to serve.
        /// </summary>
        public bool Ready { get; set; } = false;

        /// <summary>
        /// Whether Warden is draining before a stop or restart.
        /// </summary>
        public bool Draining { get; set; } = false;

        /// <summary>
        /// Time of the answer, UTC.
        /// </summary>
        public DateTime? TimestampUtc { get; set; } = null;

        /// <summary>
        /// Individual checks. Never null.
        /// </summary>
        public List<WardenReadinessCheck> Checks
        {
            get
            {
                return _Checks;
            }
            set
            {
                _Checks = value ?? new List<WardenReadinessCheck>();
            }
        }

        #endregion

        #region Private-Members

        private List<WardenReadinessCheck> _Checks = new List<WardenReadinessCheck>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenReadiness()
        {
        }

        #endregion
    }
}
