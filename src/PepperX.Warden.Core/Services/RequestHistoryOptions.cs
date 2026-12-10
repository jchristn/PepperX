namespace PepperX.Warden.Core.Services
{
    using System;

    /// <summary>
    /// What <see cref="RequestHistoryRecorder"/> records and how much it buffers. The server builds this from its
    /// <c>RequestHistory</c> settings; members may be changed while running (reads are not synchronized, so a change
    /// applies to later entries).
    /// </summary>
    public class RequestHistoryOptions
    {
        /// <summary>
        /// Whether entries are recorded. Default true. When false, entries are discarded without counting as drops.
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// Whether bodies of data-plane requests are kept (W6.5). Default false, so tenant data stays out of Warden's
        /// database; byte counts are kept either way. Management bodies are always kept (redacted and truncated).
        /// </summary>
        public bool CaptureDataPlaneBodies { get; set; } = false;

        /// <summary>
        /// Whether requests to the health and readiness probes (<see cref="HealthProbePaths"/>) on the REST data port are
        /// recorded. Default false: the edge probes every few seconds, and those entries would crowd out real requests.
        /// The management port applies the same setting in its own capture.
        /// </summary>
        public bool CaptureHealthChecks { get; set; } = false;

        /// <summary>
        /// Most bytes of a stored body. Default 65536; minimum 0; maximum 1048576. Longer bodies are cut and marked
        /// truncated.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 0 to 1048576.</exception>
        public int MaxBodyBytes
        {
            get
            {
                return _MaxBodyBytes;
            }
            set
            {
                if (value < 0 || value > 1048576) throw new ArgumentOutOfRangeException(nameof(MaxBodyBytes), "MaxBodyBytes must be between 0 and 1048576.");
                _MaxBodyBytes = value;
            }
        }

        /// <summary>
        /// Share of data-plane requests recorded, from 0.0 (none) to 1.0 (all). Default 1.0. Management requests are
        /// always recorded.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 0.0 to 1.0.</exception>
        public double DataPlaneSampleRate
        {
            get
            {
                return _DataPlaneSampleRate;
            }
            set
            {
                if (Double.IsNaN(value) || value < 0.0 || value > 1.0) throw new ArgumentOutOfRangeException(nameof(DataPlaneSampleRate), "DataPlaneSampleRate must be between 0.0 and 1.0.");
                _DataPlaneSampleRate = value;
            }
        }

        /// <summary>
        /// Entries the write queue holds before new ones are dropped (and counted). Default 10000; minimum 1; maximum
        /// 1000000. Read once, when the recorder is created.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 1000000.</exception>
        public int QueueCapacity
        {
            get
            {
                return _QueueCapacity;
            }
            set
            {
                if (value < 1 || value > 1000000) throw new ArgumentOutOfRangeException(nameof(QueueCapacity), "QueueCapacity must be between 1 and 1000000.");
                _QueueCapacity = value;
            }
        }

        private int _MaxBodyBytes = 65536;
        private double _DataPlaneSampleRate = 1.0;
        private int _QueueCapacity = 10000;
    }
}
