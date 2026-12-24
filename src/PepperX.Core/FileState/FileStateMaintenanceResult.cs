namespace PepperX.Core.FileState
{
    /// <summary>
    /// What one janitor pass over the file protocol state did.
    /// </summary>
    public sealed class FileStateMaintenanceResult
    {
        #region Public-Members

        /// <summary>
        /// NFS instances whose lease lapsed and whose state was handed to a grace period.
        /// </summary>
        public int NfsInstancesFailed { get; set; } = 0;

        /// <summary>
        /// True when this pass ended a grace period whose time was up, discarding what was not reclaimed.
        /// </summary>
        public bool GraceEnded { get; set; } = false;

        /// <summary>
        /// NFS clients whose own lease ended and that were removed with their state.
        /// </summary>
        public int NfsClientsExpired { get; set; } = 0;

        /// <summary>
        /// SMB instances whose lease lapsed and whose opens and locks were released.
        /// </summary>
        public int SmbInstancesExpired { get; set; } = 0;

        /// <summary>
        /// Stale SMB break requests removed.
        /// </summary>
        public int BreakRequestsPurged { get; set; } = 0;

        /// <summary>
        /// Total items handled, for janitor telemetry.
        /// </summary>
        public int Total
        {
            get
            {
                return NfsInstancesFailed + (GraceEnded ? 1 : 0) + NfsClientsExpired + SmbInstancesExpired + BreakRequestsPurged;
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with nothing done.
        /// </summary>
        public FileStateMaintenanceResult()
        {
        }

        #endregion
    }
}
