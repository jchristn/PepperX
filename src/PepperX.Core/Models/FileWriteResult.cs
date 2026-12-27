namespace PepperX.Core.Models
{
    using System;

    /// <summary>
    /// The answer to a file write (archive/FILE_PROTOCOLS_PLAN.md FP2): where it landed, the object's size as this controller sees it,
    /// whether it is committed, and the write verifier a client compares to know a restart did not lose its uncommitted
    /// writes.
    /// </summary>
    public class FileWriteResult
    {
        #region Public-Members

        /// <summary>
        /// Object ID.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// Offset of the first byte written.
        /// </summary>
        public long Offset { get; set; } = 0;

        /// <summary>
        /// Bytes written.
        /// </summary>
        public long BytesWritten { get; set; } = 0;

        /// <summary>
        /// The object's size after the write, counting this controller's uncommitted writes.
        /// </summary>
        public long SizeBytes { get; set; } = 0;

        /// <summary>
        /// Whether the write is committed (in the database and the extent store). False: it is in this controller's write-back
        /// buffer until a commit, a close, buffer pressure, or <c>Files.WriteBackMaxAgeMs</c>.
        /// </summary>
        public bool Committed { get; set; } = false;

        /// <summary>
        /// This controller's write verifier, 16 hexadecimal digits. It changes when the controller restarts.
        /// </summary>
        public string WriteVerifier { get; set; } = String.Empty;

        /// <summary>
        /// The object's change counter after the commit, or the committed one when the write is buffered.
        /// </summary>
        public long ChangeCounter { get; set; } = 0;

        /// <summary>
        /// The object's current version ID.
        /// </summary>
        public string VersionId { get; set; } = Constants.NullVersionId;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileWriteResult()
        {
        }

        #endregion
    }
}
