namespace PepperX.Warden.Server.Settings
{
    using System;

    /// <summary>
    /// Graceful shutdown (W1.7).
    /// </summary>
    public class ShutdownSettings
    {
        /// <summary>
        /// Time between reporting not ready and closing listeners, in milliseconds, so the edge's health checks
        /// notice and stop sending. Default 5000, minimum 0, maximum 120000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 0 to 120000.</exception>
        public int ReadinessGraceMs
        {
            get
            {
                return _ReadinessGraceMs;
            }
            set
            {
                if (value < 0 || value > 120000) throw new ArgumentOutOfRangeException(nameof(ReadinessGraceMs), "ReadinessGraceMs must be between 0 and 120000.");
                _ReadinessGraceMs = value;
            }
        }

        /// <summary>
        /// Most time in-flight work may take to finish after listeners close, in milliseconds. Default 30000,
        /// minimum 0, maximum 600000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 0 to 600000.</exception>
        public int DrainTimeoutMs
        {
            get
            {
                return _DrainTimeoutMs;
            }
            set
            {
                if (value < 0 || value > 600000) throw new ArgumentOutOfRangeException(nameof(DrainTimeoutMs), "DrainTimeoutMs must be between 0 and 600000.");
                _DrainTimeoutMs = value;
            }
        }

        private int _ReadinessGraceMs = 5000;
        private int _DrainTimeoutMs = 30000;
    }
}
