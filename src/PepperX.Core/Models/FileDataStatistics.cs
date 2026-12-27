namespace PepperX.Core.Models
{
    /// <summary>
    /// Counters of one controller's file data path since it started (archive/FILE_PROTOCOLS_PLAN.md FP2): what clients wrote, what the
    /// write-back buffer holds and flushed, and what went to new data extents. Write amplification is
    /// <see cref="ExtentBytesWritten"/> over <see cref="ClientBytes"/>.
    /// </summary>
    public class FileDataStatistics
    {
        #region Public-Members

        /// <summary>
        /// Bytes file clients wrote.
        /// </summary>
        public long ClientBytes { get; set; } = 0;

        /// <summary>
        /// Dirty bytes in the write-back buffer now.
        /// </summary>
        public long BufferedBytes { get; set; } = 0;

        /// <summary>
        /// Objects with dirty bytes now.
        /// </summary>
        public int BufferedObjects { get; set; } = 0;

        /// <summary>
        /// Flushes made (each one commit).
        /// </summary>
        public long Flushes { get; set; } = 0;

        /// <summary>
        /// Dirty bytes the flushes wrote.
        /// </summary>
        public long FlushedBytes { get; set; } = 0;

        /// <summary>
        /// Bytes written to new data extents by this controller's file commits (flushes and stable writes).
        /// </summary>
        public long ExtentBytesWritten { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileDataStatistics()
        {
        }

        #endregion
    }
}
