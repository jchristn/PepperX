namespace PepperX.Core.FileState
{
    /// <summary>
    /// Counts of the file protocol state a store holds, across every controller that shares it.
    /// </summary>
    public sealed class FileStateStatistics
    {
        #region Public-Members

        /// <summary>
        /// Registered protocol server instances.
        /// </summary>
        public long Instances { get; set; } = 0;

        /// <summary>
        /// Registered instances whose lease has lapsed and whose state is not yet released.
        /// </summary>
        public long LapsedInstances { get; set; } = 0;

        /// <summary>
        /// NFS client records.
        /// </summary>
        public long Clients { get; set; } = 0;

        /// <summary>
        /// Opens (each with its share reservation).
        /// </summary>
        public long Opens { get; set; } = 0;

        /// <summary>
        /// Byte-range locks.
        /// </summary>
        public long Locks { get; set; } = 0;

        /// <summary>
        /// Caching grants: NFS delegations, SMB oplocks, and SMB leases.
        /// </summary>
        public long CachingGrants { get; set; } = 0;

        /// <summary>
        /// NFS reclaim records waiting in the grace period.
        /// </summary>
        public long Reclaims { get; set; } = 0;

        /// <summary>
        /// True while an NFS grace period is active.
        /// </summary>
        public bool GraceActive { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with zeros.
        /// </summary>
        public FileStateStatistics()
        {
        }

        #endregion
    }
}
