namespace PepperX.Core.Nfs
{
    using System;

    /// <summary>
    /// What a file handle under <c>.snapshot</c> carries (archive/FILE_PROTOCOLS_PLAN.md FP25).
    /// </summary>
    internal sealed class NfsSnapshotHandle
    {
        #region Internal-Members

        /// <summary>
        /// Key of the export.
        /// </summary>
        internal ulong ExportKey { get; }

        /// <summary>
        /// Object ID of the live folder.
        /// </summary>
        internal long FolderId { get; }

        /// <summary>
        /// Key of the snapshot, 0 for the folder that lists the snapshots.
        /// </summary>
        internal ulong SnapshotKey { get; }

        /// <summary>
        /// Node ID in the snapshot, empty for the folder that lists the snapshots.
        /// </summary>
        internal string NodeId { get; }

        /// <summary>
        /// Whether it is the folder that lists the snapshots.
        /// </summary>
        internal bool IsList
        {
            get
            {
                return NodeId.Length == 0;
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="exportKey">Key of the export.</param>
        /// <param name="folderId">Object ID of the live folder.</param>
        /// <param name="snapshotKey">Key of the snapshot.</param>
        /// <param name="nodeId">Node ID, or empty.</param>
        internal NfsSnapshotHandle(ulong exportKey, long folderId, ulong snapshotKey, string nodeId)
        {
            ExportKey = exportKey;
            FolderId = folderId;
            SnapshotKey = snapshotKey;
            NodeId = nodeId ?? throw new ArgumentNullException(nameof(nodeId));
        }

        #endregion
    }
}
