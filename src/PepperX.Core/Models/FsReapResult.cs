namespace PepperX.Core.Models
{
    /// <summary>
    /// What one pass of the deferred-delete reaper did (archive/FILE_PROTOCOLS_PLAN.md F26).
    /// </summary>
    public sealed class FsReapResult
    {
        #region Public-Members

        /// <summary>
        /// Unlinked objects freed: no open handle on them remained, or the controllers that held them lost their leases.
        /// </summary>
        public int Freed { get; set; } = 0;

        /// <summary>
        /// Bytes those objects held.
        /// </summary>
        public long FreedBytes { get; set; } = 0;

        /// <summary>
        /// Open handles removed because the controller that held them lost its lease.
        /// </summary>
        public int HandlesExpired { get; set; } = 0;

        #endregion
    }
}
