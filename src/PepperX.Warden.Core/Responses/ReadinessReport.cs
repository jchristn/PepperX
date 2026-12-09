namespace PepperX.Warden.Core.Responses
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The readiness response: overall state and each check's result.
    /// </summary>
    public class ReadinessReport
    {
        /// <summary>
        /// True when every check passed and the instance is not draining.
        /// </summary>
        public bool Ready { get; set; } = false;

        /// <summary>
        /// True while the instance is shutting down. A draining instance is never ready.
        /// </summary>
        public bool Draining { get; set; } = false;

        /// <summary>
        /// When the report was produced, UTC.
        /// </summary>
        public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Each check's result, in registration order. Never null.
        /// </summary>
        public List<ReadinessCheckResult> Checks
        {
            get
            {
                return _Checks;
            }
            set
            {
                _Checks = value ?? new List<ReadinessCheckResult>();
            }
        }

        private List<ReadinessCheckResult> _Checks = new List<ReadinessCheckResult>();
    }
}
