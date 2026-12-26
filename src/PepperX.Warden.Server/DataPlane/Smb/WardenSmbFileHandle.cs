namespace PepperX.Warden.Server.DataPlane.Smb
{
    using System;
    using OpenCIFS.Server;

    /// <summary>
    /// A file or folder open over SMB through Warden, by object ID, so it follows renames.
    /// </summary>
    public sealed class WardenSmbFileHandle : IOpenCifsFileHandle
    {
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
        /// Object ID on the node.
        /// </summary>
        public long ObjectId { get; }

        /// <summary>
        /// Whether this handle wrote bytes the node has not committed.
        /// </summary>
        public bool Dirty { get; set; } = false;

        /// <summary>
        /// The node's write verifier when this handle's uncommitted writes began. Another one means the node restarted, or calls
        /// moved to another node, and the bytes are lost.
        /// </summary>
        public string Verifier { get; set; } = String.Empty;

        /// <summary>
        /// Whether the handle is closed.
        /// </summary>
        public bool Closed { get; set; } = false;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <param name="isDirectory">Whether it is a folder.</param>
        public WardenSmbFileHandle(long objectId, bool isDirectory)
        {
            ObjectId = objectId;
            IsDirectory = isDirectory;
        }
    }
}
