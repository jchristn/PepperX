namespace PepperX.Core.Smb
{
    using System;
    using OpenCIFS.Server;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// An open file or folder of a snapshot (archive/FILE_PROTOCOLS_PLAN.md FP25). It holds nothing: a deleted snapshot takes its files from
    /// under its opens.
    /// </summary>
    public sealed class SmbVersionHandle : IOpenCifsFileHandle
    {
        #region Public-Members

        /// <inheritdoc />
        public ulong FileId { get; }

        /// <inheritdoc />
        public bool IsDirectory
        {
            get
            {
                return Node.Kind == FsEntryKindEnum.Directory;
            }
        }

        /// <summary>
        /// The snapshot, with the path the share's folder had in it.
        /// </summary>
        public SnapshotFolder Folder { get; }

        /// <summary>
        /// The file or folder.
        /// </summary>
        public SnapshotTreeNode Node { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="folder">Snapshot.</param>
        /// <param name="node">File or folder.</param>
        public SmbVersionHandle(SnapshotFolder folder, SnapshotTreeNode node)
        {
            Folder = folder ?? throw new ArgumentNullException(nameof(folder));
            Node = node ?? throw new ArgumentNullException(nameof(node));
            FileId = SnapshotTreeNode.FileIdOf(folder.Snapshot.Id, node.ObjectId, node.Path);
        }

        #endregion
    }
}
