namespace PepperX.Core.Models
{
    /// <summary>
    /// The answer to a server-side copy or clone (archive/FILE_PROTOCOLS_PLAN.md FP2.7: NFS <c>COPY</c> and <c>CLONE</c>, SMB copychunk).
    /// </summary>
    public class FileCopyResult
    {
        #region Public-Members

        /// <summary>
        /// Bytes copied (clipped to the source's end).
        /// </summary>
        public long BytesCopied { get; set; } = 0;

        /// <summary>
        /// Whether the copy named the source's data extents instead of copying bytes (both objects in one container).
        /// </summary>
        public bool ByReference { get; set; } = false;

        /// <summary>
        /// Bytes written to new data extents (0 for a copy by reference of a source that is not inline).
        /// </summary>
        public long DataBytesWritten { get; set; } = 0;

        /// <summary>
        /// The destination's committed state after the copy.
        /// </summary>
        public FileCommitResult Destination { get; set; } = new FileCommitResult();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileCopyResult()
        {
        }

        #endregion
    }
}
