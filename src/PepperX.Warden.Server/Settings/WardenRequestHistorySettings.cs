namespace PepperX.Warden.Server.Settings
{
    using System;

    /// <summary>
    /// Warden's request history (<c>BACKEND_ARCHITECTURE.md</c>, Request History).
    /// </summary>
    public class WardenRequestHistorySettings
    {
        /// <summary>
        /// Whether request history is recorded. Default true.
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// Whether data-plane bodies are captured. Default false, so tenant data stays out of Warden's database.
        /// </summary>
        public bool CaptureDataPlaneBodies { get; set; } = false;

        /// <summary>
        /// Most bytes of a captured body. Default 65536, minimum 0, maximum 1048576.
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
        /// Days a record is kept. Default 30, minimum 1, maximum 3650.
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
        /// Share of data-plane requests recorded, from 0.0 (none) to 1.0 (all). Default 1.0. Management requests
        /// are always recorded.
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
                if (value < 0.0 || value > 1.0 || Double.IsNaN(value)) throw new ArgumentOutOfRangeException(nameof(DataPlaneSampleRate), "DataPlaneSampleRate must be between 0.0 and 1.0.");
                _DataPlaneSampleRate = value;
            }
        }

        /// <summary>
        /// Entries the write queue holds before new ones are dropped and counted
        /// (<c>warden_history_dropped_total</c>). Default 10000, minimum 1, maximum 1000000. Applies at start.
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

        /// <summary>
        /// Minutes between retention passes over request history and audit records. Default 60, minimum 1, maximum
        /// 1440. Applies at start.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 1440.</exception>
        public int PruneIntervalMinutes
        {
            get
            {
                return _PruneIntervalMinutes;
            }
            set
            {
                if (value < 1 || value > 1440) throw new ArgumentOutOfRangeException(nameof(PruneIntervalMinutes), "PruneIntervalMinutes must be between 1 and 1440.");
                _PruneIntervalMinutes = value;
            }
        }

        /// <summary>
        /// Whether the anonymous health and readiness probes (<c>/v1.0/api/health</c> and <c>/v1.0/api/ready</c>) are
        /// recorded, on the management port and on the REST data port alike. Default false: the edge and the
        /// orchestrator probe every few seconds, and those entries would crowd out real requests.
        /// </summary>
        public bool CaptureHealthChecks { get; set; } = false;

        private int _MaxBodyBytes = 65536;
        private int _RetentionDays = 30;
        private double _DataPlaneSampleRate = 1.0;
        private int _QueueCapacity = 10000;
        private int _PruneIntervalMinutes = 60;
    }
}
