namespace PepperX.Core.Nfs
{
    using System;
    using System.Globalization;
    using PepperX.Core.Models;

    /// <summary>
    /// Source identifier of what is under a live folder's <c>.snapshot</c> (archive/FILE_PROTOCOLS_PLAN.md FP25): the folder that lists the
    /// snapshots (<c>s:{exportId}:{folderId}</c>), or a file or folder of one (<c>s:{exportId}:{folderId}:{snapshotId}:{nodeId}</c>).
    /// It names the live folder it was reached through, so that access follows that folder and its export.
    /// </summary>
    internal sealed class NfsSnapshotSourceId
    {
        #region Internal-Members

        /// <summary>
        /// What every such identifier starts with.
        /// </summary>
        internal const string Prefix = "s:";

        /// <summary>
        /// Export identifier.
        /// </summary>
        internal string ExportId { get; }

        /// <summary>
        /// Object ID of the live folder whose <c>.snapshot</c> it is.
        /// </summary>
        internal long FolderId { get; }

        /// <summary>
        /// Snapshot identifier, or empty for the folder that lists the snapshots.
        /// </summary>
        internal string SnapshotId { get; }

        /// <summary>
        /// Node ID in the snapshot, or empty for the folder that lists the snapshots.
        /// </summary>
        internal string NodeId { get; }

        /// <summary>
        /// Whether it is the folder that lists the snapshots.
        /// </summary>
        internal bool IsList
        {
            get
            {
                return SnapshotId.Length == 0;
            }
        }

        /// <summary>
        /// Source identifier of the live folder.
        /// </summary>
        internal string FolderSourceId
        {
            get
            {
                return NfsSourceId.ForObject(ExportId, FolderId);
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="exportId">Export identifier.</param>
        /// <param name="folderId">Object ID of the live folder.</param>
        /// <param name="snapshotId">Snapshot identifier, or empty.</param>
        /// <param name="nodeId">Node ID, or empty.</param>
        internal NfsSnapshotSourceId(string exportId, long folderId, string snapshotId = "", string nodeId = "")
        {
            ExportId = exportId ?? throw new ArgumentNullException(nameof(exportId));
            FolderId = folderId;
            SnapshotId = snapshotId ?? throw new ArgumentNullException(nameof(snapshotId));
            NodeId = nodeId ?? throw new ArgumentNullException(nameof(nodeId));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Whether a source identifier is under a <c>.snapshot</c>.
        /// </summary>
        /// <param name="text">Source identifier.</param>
        /// <returns>True when it is.</returns>
        internal static bool Is(string? text)
        {
            return text != null && text.StartsWith(Prefix, StringComparison.Ordinal);
        }

        /// <summary>
        /// Parse a source identifier.
        /// </summary>
        /// <param name="text">Source identifier.</param>
        /// <param name="id">Parsed identifier.</param>
        /// <returns>True when it is one of these.</returns>
        internal static bool TryParse(string? text, out NfsSnapshotSourceId id)
        {
            id = new NfsSnapshotSourceId(String.Empty, 0);
            if (!Is(text)) return false;
            string[] parts = text!.Substring(Prefix.Length).Split(':');
            if ((parts.Length != 2 && parts.Length != 4) || parts[0].Length == 0) return false;
            if (!Int64.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out long folderId) || folderId <= 0) return false;
            if (parts.Length == 4 && (parts[2].Length == 0 || !SnapshotTreeNode.IsNodeId(parts[3]))) return false;
            id = parts.Length == 2 ? new NfsSnapshotSourceId(parts[0], folderId) : new NfsSnapshotSourceId(parts[0], folderId, parts[2], parts[3]);
            return true;
        }

        /// <inheritdoc />
        public override string ToString()
        {
            string list = Prefix + ExportId + ":" + FolderId.ToString(CultureInfo.InvariantCulture);
            return IsList ? list : list + ":" + SnapshotId + ":" + NodeId;
        }

        #endregion
    }
}
