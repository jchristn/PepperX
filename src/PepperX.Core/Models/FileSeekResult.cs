namespace PepperX.Core.Models
{
    /// <summary>
    /// The answer to a seek for data or a hole (archive/FILE_PROTOCOLS_PLAN.md FP2.4), as NFSv4.2 <c>SEEK</c> reports it.
    /// </summary>
    public class FileSeekResult
    {
        #region Public-Members

        /// <summary>
        /// Whether something was found. False when the offset is at or past the end, or (for data) no data follows it: NFS
        /// answers <c>NFS4ERR_NXIO</c>.
        /// </summary>
        public bool Found { get; set; } = false;

        /// <summary>
        /// The offset found, or the object's size when nothing was found.
        /// </summary>
        public long Offset { get; set; } = 0;

        /// <summary>
        /// Whether the offset found is the end of the object or nothing follows it (<c>sr_eof</c>).
        /// </summary>
        public bool Eof { get; set; } = false;

        /// <summary>
        /// The object's size as this controller sees it.
        /// </summary>
        public long SizeBytes { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileSeekResult()
        {
        }

        #endregion
    }
}
