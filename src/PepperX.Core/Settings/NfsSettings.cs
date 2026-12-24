namespace PepperX.Core.Settings
{
    using System;

    /// <summary>
    /// NFS on a controller (FILE_PROTOCOLS_PLAN.md "Settings"). FP5 adds the grace period that follows the failure of a controller
    /// holding NFS state; the listener settings arrive with FP7. Every field is clamped on assignment and read live.
    /// </summary>
    public class NfsSettings
    {
        #region Public-Members

        /// <summary>
        /// Smallest <see cref="GracePeriodSeconds"/>, in seconds.
        /// </summary>
        public const int MinGracePeriodSeconds = 15;

        /// <summary>
        /// Largest <see cref="GracePeriodSeconds"/>, in seconds.
        /// </summary>
        public const int MaxGracePeriodSeconds = 600;

        /// <summary>
        /// How long the cluster stays in an NFS grace period after a controller holding NFS state fails (its lease of
        /// <c>Files.LockLeaseSeconds</c> lapsed), in seconds. During it every controller refuses new opens and locks
        /// (<c>NFS4ERR_GRACE</c>) and accepts reclaims of exactly the state the failed controller's clients held (RFC 7530 9.6.2,
        /// RFC 8881 8.4.2); afterwards whatever was not reclaimed is released. RFC 7530 asks for at least the NFS lease time.
        /// 15 to 600, default 90. Live (grace periods begun afterwards).
        /// </summary>
        public int GracePeriodSeconds
        {
            get
            {
                return _GracePeriodSeconds;
            }
            set
            {
                _GracePeriodSeconds = Math.Clamp(value, MinGracePeriodSeconds, MaxGracePeriodSeconds);
            }
        }

        #endregion

        #region Private-Members

        private int _GracePeriodSeconds = 90;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with defaults.
        /// </summary>
        public NfsSettings()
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
        public NfsSettings Clone()
        {
            return new NfsSettings
            {
                GracePeriodSeconds = _GracePeriodSeconds
            };
        }

        #endregion
    }
}
