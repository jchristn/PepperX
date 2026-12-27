namespace PepperX.Core.Nfs
{
    using System;
    using PepperX.Core.Models;

    /// <summary>
    /// A file or folder of a snapshot, resolved for a caller (archive/FILE_PROTOCOLS_PLAN.md FP25).
    /// </summary>
    internal sealed class NfsSnapshotTarget
    {
        #region Internal-Members

        /// <summary>
        /// The live folder it was reached through, its export, and the caller.
        /// </summary>
        internal NfsTarget Live { get; }

        /// <summary>
        /// The snapshot, with the path the live folder had in it.
        /// </summary>
        internal SnapshotFolder Folder { get; }

        /// <summary>
        /// The file or folder.
        /// </summary>
        internal SnapshotTreeNode Node { get; }

        /// <summary>
        /// Whether it is the live folder itself, as the snapshot holds it.
        /// </summary>
        internal bool IsTop
        {
            get
            {
                return String.Equals(Node.Path, Folder.Path, StringComparison.Ordinal);
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="live">Live folder.</param>
        /// <param name="folder">Snapshot.</param>
        /// <param name="node">File or folder.</param>
        internal NfsSnapshotTarget(NfsTarget live, SnapshotFolder folder, SnapshotTreeNode node)
        {
            Live = live ?? throw new ArgumentNullException(nameof(live));
            Folder = folder ?? throw new ArgumentNullException(nameof(folder));
            Node = node ?? throw new ArgumentNullException(nameof(node));
        }

        /// <summary>
        /// Another file or folder of the same snapshot, reached the same way.
        /// </summary>
        /// <param name="node">File or folder.</param>
        /// <returns>Target.</returns>
        internal NfsSnapshotTarget With(SnapshotTreeNode node)
        {
            return new NfsSnapshotTarget(Live, Folder, node);
        }

        #endregion
    }
}
