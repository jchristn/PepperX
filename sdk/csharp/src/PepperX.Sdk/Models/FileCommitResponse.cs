namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// The outcome of a commit of buffered writes (<c>POST /v1.0/containers/{container}/fs/objects/{id}/commit</c>).
    /// </summary>
    public class FileCommitResponse
    {
        #region Public-Members

        /// <summary>
        /// The object committed.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// True once the writes are committed (also when nothing was buffered).
        /// </summary>
        public bool Committed { get; set; } = true;

        /// <summary>
        /// The controller's write verifier. One that differs from the verifier on the writes means they were lost.
        /// </summary>
        public string WriteVerifier { get; set; } = String.Empty;

        /// <summary>
        /// The object's change counter after the commit.
        /// </summary>
        public long ChangeCounter { get; set; } = 0;

        /// <summary>
        /// The version the commit made, <c>"null"</c> in a container that is not versioned.
        /// </summary>
        public string VersionId { get; set; } = "null";

        /// <summary>
        /// The file's size after the commit.
        /// </summary>
        public long SizeBytes { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the object.
        /// </summary>
        public FileCommitResponse()
        {
        }

        #endregion
    }
}
