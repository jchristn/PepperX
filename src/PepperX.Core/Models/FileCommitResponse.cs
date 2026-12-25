namespace PepperX.Core.Models
{
    using System;

    /// <summary>
    /// The answer to a commit (<c>POST .../fs/objects/{id}/commit</c>).
    /// </summary>
    public class FileCommitResponse
    {
        #region Public-Members

        /// <summary>
        /// Object ID.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// True: every write this controller buffered for the object is committed.
        /// </summary>
        public bool Committed { get; set; } = true;

        /// <summary>
        /// This controller's write verifier. A value that differs from the one a write answered means the controller
        /// restarted and that write was lost; send it again.
        /// </summary>
        public string WriteVerifier { get; set; } = String.Empty;

        /// <summary>
        /// Change counter after the commit.
        /// </summary>
        public long ChangeCounter { get; set; } = 0;

        /// <summary>
        /// Version ID after the commit.
        /// </summary>
        public string VersionId { get; set; } = Constants.NullVersionId;

        /// <summary>
        /// Size after the commit.
        /// </summary>
        public long SizeBytes { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileCommitResponse()
        {
        }

        #endregion
    }
}
