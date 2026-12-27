namespace PepperX.Core.Smb
{
    using System;
    using OpenCIFS.Server;

    /// <summary>
    /// One SMB open of a PepperX file or folder. The file ID is the object ID, which survives renames (F11), so the OpenCIFS
    /// shared state of every controller keys the same object the same way. The server never issues two calls on one handle
    /// at once.
    /// </summary>
    public sealed class SmbFileHandle : IOpenCifsFileHandle
    {
        #region Public-Members

        /// <inheritdoc />
        public ulong FileId
        {
            get
            {
                return unchecked((ulong)ObjectId);
            }
        }

        /// <inheritdoc />
        public bool IsDirectory { get; }

        /// <summary>
        /// Object ID.
        /// </summary>
        public long ObjectId { get; }

        /// <summary>
        /// Container path the client opened, or renamed the file to: which of a file's several names (hard links) a delete or a rename
        /// through this handle means.
        /// </summary>
        public string Path { get; set; }

        /// <summary>
        /// Whether the file's write session was opened on the data service (files only).
        /// </summary>
        public bool DataOpened { get; set; } = false;

        /// <summary>
        /// The write time the client froze or set through this open, which its later writes keep; null until such a write asks.
        /// </summary>
        public DateTime? FrozenWriteTimeUtc { get; set; } = null;

        /// <summary>
        /// Whether the file or folder was deleted through this open.
        /// </summary>
        public bool Deleted { get; set; } = false;

        /// <summary>
        /// Whether the handle was closed.
        /// </summary>
        public bool Closed { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <param name="isDirectory">Whether the object is a folder.</param>
        /// <param name="path">Container path the client opened.</param>
        public SmbFileHandle(long objectId, bool isDirectory, string path)
        {
            Path = path ?? throw new ArgumentNullException(nameof(path));
            ObjectId = objectId;
            IsDirectory = isDirectory;
        }

        #endregion
    }
}
