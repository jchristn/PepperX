namespace PepperX.Core.Settings
{
    using System;

    /// <summary>
    /// The unified job framework (archive/FILE_PROTOCOLS_PLAN.md F27): leases, polling, retries with backoff, retention of finished jobs,
    /// and how often schedules are looked at. How many jobs of a kind a controller runs at once is the kind's own setting (for
    /// example <c>Files.RenameWorkers</c>). Every field is clamped on assignment and read live.
    /// </summary>
    public class JobsSettings
    {
        #region Public-Members

        /// <summary>
        /// Smallest value <see cref="LeaseSeconds"/> accepts.
        /// </summary>
        public const int MinLeaseSeconds = 5;

        /// <summary>
        /// Largest value <see cref="LeaseSeconds"/> accepts.
        /// </summary>
        public const int MaxLeaseSeconds = 600;

        /// <summary>
        /// Smallest value <see cref="PollMs"/> accepts.
        /// </summary>
        public const int MinPollMs = 100;

        /// <summary>
        /// Largest value <see cref="PollMs"/> accepts.
        /// </summary>
        public const int MaxPollMs = 60000;

        /// <summary>
        /// Smallest value <see cref="MaxAttempts"/> accepts.
        /// </summary>
        public const int MinMaxAttempts = 1;

        /// <summary>
        /// Largest value <see cref="MaxAttempts"/> accepts.
        /// </summary>
        public const int MaxMaxAttempts = 100;

        /// <summary>
        /// Smallest value <see cref="BackoffBaseSeconds"/> accepts.
        /// </summary>
        public const int MinBackoffBaseSeconds = 1;

        /// <summary>
        /// Largest value <see cref="BackoffBaseSeconds"/> accepts.
        /// </summary>
        public const int MaxBackoffBaseSeconds = 3600;

        /// <summary>
        /// Smallest value <see cref="BackoffMaxSeconds"/> accepts.
        /// </summary>
        public const int MinBackoffMaxSeconds = 1;

        /// <summary>
        /// Largest value <see cref="BackoffMaxSeconds"/> accepts.
        /// </summary>
        public const int MaxBackoffMaxSeconds = 86400;

        /// <summary>
        /// Smallest value <see cref="RetentionHours"/> accepts.
        /// </summary>
        public const int MinRetentionHours = 1;

        /// <summary>
        /// Largest value <see cref="RetentionHours"/> accepts.
        /// </summary>
        public const int MaxRetentionHours = 8760;

        /// <summary>
        /// Smallest value <see cref="SchedulerIntervalMs"/> accepts.
        /// </summary>
        public const int MinSchedulerIntervalMs = 250;

        /// <summary>
        /// Largest value <see cref="SchedulerIntervalMs"/> accepts.
        /// </summary>
        public const int MaxSchedulerIntervalMs = 60000;

        /// <summary>
        /// Smallest value <see cref="SummaryIntervalSeconds"/> accepts.
        /// </summary>
        public const int MinSummaryIntervalSeconds = 1;

        /// <summary>
        /// Largest value <see cref="SummaryIntervalSeconds"/> accepts.
        /// </summary>
        public const int MaxSummaryIntervalSeconds = 3600;

        /// <summary>
        /// Seconds a controller holds a job's lease between renewals before another controller may take the job over (archive/FILE_PROTOCOLS_PLAN.md F27). A worker renews it after every batch and, during a long batch, every third of it. 5 to 600, default 30. Live (next claim). Environment: <c>PEPPERX_JOBS_LEASE_SECONDS</c>.
        /// </summary>
        public int LeaseSeconds
        {
            get
            {
                return _LeaseSeconds;
            }
            set
            {
                _LeaseSeconds = Math.Clamp(value, MinLeaseSeconds, MaxLeaseSeconds);
            }
        }

        /// <summary>
        /// Milliseconds an idle worker waits before it looks for a job of its kind again (a job created on this controller wakes it at once). 100 to 60000, default 1000. Live. Environment: <c>PEPPERX_JOBS_POLL_MS</c>.
        /// </summary>
        public int PollMs
        {
            get
            {
                return _PollMs;
            }
            set
            {
                _PollMs = Math.Clamp(value, MinPollMs, MaxPollMs);
            }
        }

        /// <summary>
        /// Failed attempts after which a job is Failed and waits for a retry. 1 to 100, default 10. Live. Environment: <c>PEPPERX_JOBS_MAX_ATTEMPTS</c>.
        /// </summary>
        public int MaxAttempts
        {
            get
            {
                return _MaxAttempts;
            }
            set
            {
                _MaxAttempts = Math.Clamp(value, MinMaxAttempts, MaxMaxAttempts);
            }
        }

        /// <summary>
        /// Seconds before a job's first retry after a failed attempt; each further failure doubles it, up to BackoffMaxSeconds. 1 to 3600, default 5. Live. Environment: <c>PEPPERX_JOBS_BACKOFF_BASE_SECONDS</c>.
        /// </summary>
        public int BackoffBaseSeconds
        {
            get
            {
                return _BackoffBaseSeconds;
            }
            set
            {
                _BackoffBaseSeconds = Math.Clamp(value, MinBackoffBaseSeconds, MaxBackoffBaseSeconds);
            }
        }

        /// <summary>
        /// Longest wait between attempts, in seconds. 1 to 86400, default 300. Live. Environment: <c>PEPPERX_JOBS_BACKOFF_MAX_SECONDS</c>.
        /// </summary>
        public int BackoffMaxSeconds
        {
            get
            {
                return _BackoffMaxSeconds;
            }
            set
            {
                _BackoffMaxSeconds = Math.Clamp(value, MinBackoffMaxSeconds, MaxBackoffMaxSeconds);
            }
        }

        /// <summary>
        /// Hours a completed or cancelled job stays listed before it is removed. 1 to 8760, default 168 (a week). Live. Environment: <c>PEPPERX_JOBS_RETENTION_HOURS</c>.
        /// </summary>
        public int RetentionHours
        {
            get
            {
                return _RetentionHours;
            }
            set
            {
                _RetentionHours = Math.Clamp(value, MinRetentionHours, MaxRetentionHours);
            }
        }

        /// <summary>
        /// Milliseconds between this controller's looks for due schedules (a schedule fires once for the cluster, whichever controller looks first). 250 to 60000, default 1000. Live. Environment: <c>PEPPERX_JOBS_SCHEDULER_INTERVAL_MS</c>.
        /// </summary>
        public int SchedulerIntervalMs
        {
            get
            {
                return _SchedulerIntervalMs;
            }
            set
            {
                _SchedulerIntervalMs = Math.Clamp(value, MinSchedulerIntervalMs, MaxSchedulerIntervalMs);
            }
        }

        /// <summary>
        /// Seconds between this controller's readings of the job summary for telemetry, and its removal of finished jobs past their retention. 1 to 3600, default 5. Live. Environment: <c>PEPPERX_JOBS_SUMMARY_INTERVAL_SECONDS</c>.
        /// </summary>
        public int SummaryIntervalSeconds
        {
            get
            {
                return _SummaryIntervalSeconds;
            }
            set
            {
                _SummaryIntervalSeconds = Math.Clamp(value, MinSummaryIntervalSeconds, MaxSummaryIntervalSeconds);
            }
        }

        #endregion

        #region Private-Members

        private int _LeaseSeconds = 30;
        private int _PollMs = 1000;
        private int _MaxAttempts = 10;
        private int _BackoffBaseSeconds = 5;
        private int _BackoffMaxSeconds = 300;
        private int _RetentionHours = 168;
        private int _SchedulerIntervalMs = 1000;
        private int _SummaryIntervalSeconds = 5;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with defaults.
        /// </summary>
        public JobsSettings()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Validate the section: the backoff's base may not exceed its maximum.
        /// </summary>
        /// <param name="error">One-line reason naming the field, when the result is false.</param>
        /// <returns>True when valid.</returns>
        public bool Validate(out string? error)
        {
            if (_BackoffBaseSeconds > _BackoffMaxSeconds)
            {
                error = "Jobs.BackoffBaseSeconds (" + _BackoffBaseSeconds + ") may not exceed Jobs.BackoffMaxSeconds (" + _BackoffMaxSeconds + ").";
                return false;
            }
            error = null;
            return true;
        }

        /// <summary>
        /// Copy the section.
        /// </summary>
        /// <returns>A copy.</returns>
        public JobsSettings Clone()
        {
            return new JobsSettings
            {
                LeaseSeconds = _LeaseSeconds,
                PollMs = _PollMs,
                MaxAttempts = _MaxAttempts,
                BackoffBaseSeconds = _BackoffBaseSeconds,
                BackoffMaxSeconds = _BackoffMaxSeconds,
                RetentionHours = _RetentionHours,
                SchedulerIntervalMs = _SchedulerIntervalMs,
                SummaryIntervalSeconds = _SummaryIntervalSeconds
            };
        }

        #endregion
    }
}
