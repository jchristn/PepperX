namespace PepperX.Core.Settings
{
    using System;

    /// <summary>
    /// Configuration for object expiry and the background sweeper that reclaims expired objects. Expired
    /// objects are invisible on every read path as soon as their expiry passes, whether or not the sweeper
    /// is running; the sweeper only reclaims their database rows and storage.
    /// </summary>
    public class ExpirySettings
    {
        #region Public-Members

        /// <summary>
        /// Whether this node runs the expiry sweeper. Default true. Every node may run it: claims use
        /// row-level locking with <c>SKIP LOCKED</c>, so concurrent sweepers never process the same object.
        /// Turning it off on every node leaves expired objects invisible but unreclaimed.
        /// </summary>
        public bool SweeperEnabled { get; set; } = true;

        /// <summary>
        /// Seconds between sweeper passes. Clamped to the range 1 to 3600. Default 10. Shorter intervals
        /// reclaim storage sooner and emit <c>Expired</c> notifications closer to the expiry time.
        /// </summary>
        public int SweepIntervalSeconds
        {
            get
            {
                return _SweepIntervalSeconds;
            }
            set
            {
                _SweepIntervalSeconds = Math.Clamp(value, 1, 3600);
            }
        }

        /// <summary>
        /// Maximum expired objects claimed per database round trip. Clamped to the range 1 to 10000.
        /// Default 500. A pass keeps claiming batches until one comes back short or
        /// <see cref="MaxBatchesPerPass"/> is reached.
        /// </summary>
        public int SweepBatchSize
        {
            get
            {
                return _SweepBatchSize;
            }
            set
            {
                _SweepBatchSize = Math.Clamp(value, 1, 10000);
            }
        }

        /// <summary>
        /// Maximum batches one pass may claim before yielding until the next interval. Clamped to the range 1
        /// to 1000. Default 20. Bounds the work a single pass does when a large backlog expires at once.
        /// </summary>
        public int MaxBatchesPerPass
        {
            get
            {
                return _MaxBatchesPerPass;
            }
            set
            {
                _MaxBatchesPerPass = Math.Clamp(value, 1, 1000);
            }
        }

        #endregion

        #region Private-Members

        private int _SweepIntervalSeconds = 10;
        private int _SweepBatchSize = 500;
        private int _MaxBatchesPerPass = 20;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate expiry settings with defaults.
        /// </summary>
        public ExpirySettings()
        {
        }

        #endregion
    }
}
