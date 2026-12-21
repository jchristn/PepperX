namespace PepperX.Core.Settings
{
    using System;

    /// <summary>
    /// Container snapshots and clones (archive/SNAPSHOTS_AND_CLONES_PLAN.md). Every field is clamped on assignment and read live:
    /// a change applies to the next capture, clone, or maintenance pass.
    /// </summary>
    public class SnapshotSettings
    {
        #region Public-Members

        /// <summary>
        /// Whether snapshots can be taken. False refuses new snapshots and clones with 409 <c>SnapshotsDisabled</c>; existing
        /// snapshots stay readable and deletable, and schedules do not run. Default true.
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// Most snapshots one container keeps, manual and scheduled together (implicit and safety snapshots are not counted).
        /// 1 to 10000, default 256.
        /// </summary>
        public int MaxPerContainer
        {
            get
            {
                return _MaxPerContainer;
            }
            set
            {
                _MaxPerContainer = Math.Clamp(value, 1, 10000);
            }
        }

        /// <summary>
        /// Longest that writers to a container wait while a capture fixes its point in time, in milliseconds. A capture that cannot
        /// fence the container within it gives up and tries again. 10 to 10000, default 200.
        /// </summary>
        public int MaxCaptureStallMs
        {
            get
            {
                return _MaxCaptureStallMs;
            }
            set
            {
                _MaxCaptureStallMs = Math.Clamp(value, 10, 10000);
            }
        }

        /// <summary>
        /// Attempts at a capture before it fails: a fence not taken in time, or a conflict with a concurrent change, starts it over.
        /// 1 to 10, default 3.
        /// </summary>
        public int CaptureAttempts
        {
            get
            {
                return _CaptureAttempts;
            }
            set
            {
                _CaptureAttempts = Math.Clamp(value, 1, 10);
            }
        }

        /// <summary>
        /// Objects a clone, rollback, or restore job copies per batch before it records its progress. 10 to 10000, default 500.
        /// </summary>
        public int CloneCopyBatchSize
        {
            get
            {
                return _CloneCopyBatchSize;
            }
            set
            {
                _CloneCopyBatchSize = Math.Clamp(value, 10, 10000);
            }
        }

        /// <summary>
        /// How often the bytes only each snapshot holds (what deleting it would free) are computed again, in seconds. 60 to 86400,
        /// default 3600.
        /// </summary>
        public int ExclusiveBytesIntervalSeconds
        {
            get
            {
                return _ExclusiveBytesIntervalSeconds;
            }
            set
            {
                _ExclusiveBytesIntervalSeconds = Math.Clamp(value, 60, 86400);
            }
        }

        /// <summary>
        /// Seconds without progress after which a capture or clone whose node stopped is marked failed. 60 to 86400, default 900.
        /// </summary>
        public int StaleJobSeconds
        {
            get
            {
                return _StaleJobSeconds;
            }
            set
            {
                _StaleJobSeconds = Math.Clamp(value, 60, 86400);
            }
        }

        #endregion

        #region Private-Members

        private int _MaxPerContainer = 256;
        private int _MaxCaptureStallMs = 200;
        private int _CaptureAttempts = 3;
        private int _CloneCopyBatchSize = 500;
        private int _ExclusiveBytesIntervalSeconds = 3600;
        private int _StaleJobSeconds = 900;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with defaults.
        /// </summary>
        public SnapshotSettings()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Validate the section. Every field is clamped on assignment, so there is nothing that cannot work.
        /// </summary>
        /// <param name="error">One-line reason naming the field, when the result is false.</param>
        /// <returns>True when valid.</returns>
        public bool Validate(out string? error)
        {
            error = null;
            return true;
        }

        /// <summary>
        /// Copy the section.
        /// </summary>
        /// <returns>A copy.</returns>
        public SnapshotSettings Clone()
        {
            return new SnapshotSettings
            {
                Enabled = Enabled,
                MaxPerContainer = _MaxPerContainer,
                MaxCaptureStallMs = _MaxCaptureStallMs,
                CaptureAttempts = _CaptureAttempts,
                CloneCopyBatchSize = _CloneCopyBatchSize,
                ExclusiveBytesIntervalSeconds = _ExclusiveBytesIntervalSeconds,
                StaleJobSeconds = _StaleJobSeconds
            };
        }

        #endregion
    }
}
