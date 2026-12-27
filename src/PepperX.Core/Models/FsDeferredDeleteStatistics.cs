namespace PepperX.Core.Models
{
    /// <summary>
    /// Counts of unlink-while-open state (archive/FILE_PROTOCOLS_PLAN.md F26), across every controller that shares the database.
    /// </summary>
    public sealed class FsDeferredDeleteStatistics
    {
        #region Public-Members

        /// <summary>
        /// Objects unlinked while open and not yet freed.
        /// </summary>
        public long Pending { get; set; } = 0;

        /// <summary>
        /// Bytes those objects held when their last name went.
        /// </summary>
        public long PendingBytes { get; set; } = 0;

        /// <summary>
        /// Open handles recorded by file protocol hosts (<see cref="FsOpenHandle"/>), live or not yet expired.
        /// </summary>
        public long Handles { get; set; } = 0;

        #endregion
    }
}
