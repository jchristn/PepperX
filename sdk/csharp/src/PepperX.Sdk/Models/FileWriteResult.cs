namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// The outcome of a write at an offset (<c>PUT /v1.0/containers/{container}/fs/objects/{id}/data</c>).
    /// </summary>
    public class FileWriteResult
    {
        #region Public-Members

        /// <summary>
        /// The object written.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// The offset the write started at.
        /// </summary>
        public long Offset { get; set; } = 0;

        /// <summary>
        /// The number of bytes written.
        /// </summary>
        public long BytesWritten { get; set; } = 0;

        /// <summary>
        /// The file's size after the write.
        /// </summary>
        public long SizeBytes { get; set; } = 0;

        /// <summary>
        /// True when the write is committed; false when it is buffered on the controller (a write with
        /// <c>stable: false</c>) until <c>CommitFileAsync</c>.
        /// </summary>
        public bool Committed { get; set; } = false;

        /// <summary>
        /// The controller's write verifier. When a commit reports a different one, the controller restarted and buffered
        /// writes were lost: send them again.
        /// </summary>
        public string WriteVerifier { get; set; } = String.Empty;

        /// <summary>
        /// The object's change counter after the write.
        /// </summary>
        public long ChangeCounter { get; set; } = 0;

        /// <summary>
        /// The version the write made, <c>"null"</c> in a container that is not versioned.
        /// </summary>
        public string VersionId { get; set; } = "null";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the object.
        /// </summary>
        public FileWriteResult()
        {
        }

        #endregion
    }
}
