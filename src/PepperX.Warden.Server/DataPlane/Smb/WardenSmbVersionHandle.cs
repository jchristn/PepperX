namespace PepperX.Warden.Server.DataPlane.Smb
{
    using System;
    using OpenCIFS.Server;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// An open of a previous version: a file or folder of a snapshot (archive/FILE_PROTOCOLS_PLAN.md FP25).
    /// </summary>
    internal sealed class WardenSmbVersionHandle : IOpenCifsFileHandle
    {
        /// <summary>
        /// File ID, never one of a live file.
        /// </summary>
        public ulong FileId { get; }

        /// <summary>
        /// Whether it is a folder.
        /// </summary>
        public bool IsDirectory
        {
            get
            {
                return File.Kind == FileKindEnum.Directory;
            }
        }

        /// <summary>
        /// The snapshot.
        /// </summary>
        public FolderSnapshot Folder { get; }

        /// <summary>
        /// The file or folder.
        /// </summary>
        public SnapshotFile File { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="folder">Snapshot.</param>
        /// <param name="file">File or folder.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public WardenSmbVersionHandle(FolderSnapshot folder, SnapshotFile file)
        {
            Folder = folder ?? throw new ArgumentNullException(nameof(folder));
            File = file ?? throw new ArgumentNullException(nameof(file));
            FileId = SnapshotTreeNode.FileIdOf(folder.SnapshotId, file.ObjectId, file.Path);
        }
    }
}
