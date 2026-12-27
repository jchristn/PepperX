namespace PepperX.Core.Models
{
    using System;

    /// <summary>
    /// The answer to a file commit (archive/FILE_PROTOCOLS_PLAN.md FP2): NFS <c>COMMIT</c>, SMB <c>FLUSH</c>, a close, or a flush the
    /// write-back buffer made on its own.
    /// </summary>
    public class FileCommitResult
    {
        #region Public-Members

        /// <summary>
        /// Object ID.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// The object's committed size.
        /// </summary>
        public long SizeBytes { get; set; } = 0;

        /// <summary>
        /// The object's change counter after the commit.
        /// </summary>
        public long ChangeCounter { get; set; } = 0;

        /// <summary>
        /// The object's current version ID.
        /// </summary>
        public string VersionId { get; set; } = Constants.NullVersionId;

        /// <summary>
        /// This controller's write verifier, 16 hexadecimal digits.
        /// </summary>
        public string WriteVerifier { get; set; } = String.Empty;

        /// <summary>
        /// Buffered bytes this commit wrote; 0 when nothing was buffered (the commit only confirms earlier commits).
        /// </summary>
        public long BytesFlushed { get; set; } = 0;

        /// <summary>
        /// Bytes written to new data extents by this commit.
        /// </summary>
        public long DataBytesWritten { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileCommitResult()
        {
        }

        #endregion
    }
}
