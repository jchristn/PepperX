namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using System.Buffers.Binary;
    using System.Globalization;
    using System.Security.Cryptography;
    using System.Text;
    using PepperX.Core.Models;

    /// <summary>
    /// What Warden calls a folder of snapshots, or a file or folder in one, towards OpenNFS (archive/FILE_PROTOCOLS_PLAN.md FP25):
    /// <c>s:{container}:{folder}</c> for the <c>.snapshot</c> of a live folder, and <c>s:{container}:{folder}:{snapshot}:{node}</c>
    /// below it. The container and the snapshot are stood for by 64 bits of a hash, as a file handle has room for no more; they are
    /// looked up among the containers of the caller's tenant and the snapshots of the live folder.
    /// </summary>
    public sealed class WardenNfsSnapshotSourceId
    {
        /// <summary>
        /// How every such identifier starts.
        /// </summary>
        public const string Prefix = "s:";

        /// <summary>
        /// Key of the container (<see cref="KeyOf"/>).
        /// </summary>
        public ulong ContainerKey { get; }

        /// <summary>
        /// Object ID of the live folder; 0 for the container's root.
        /// </summary>
        public long FolderId { get; }

        /// <summary>
        /// Key of the snapshot; 0 for the folder that lists them.
        /// </summary>
        public ulong SnapshotKey { get; }

        /// <summary>
        /// Node ID in the snapshot; empty for the folder that lists them.
        /// </summary>
        public string NodeId { get; }

        /// <summary>
        /// Whether this is the folder that lists the snapshots.
        /// </summary>
        public bool IsList
        {
            get
            {
                return NodeId.Length == 0;
            }
        }

        /// <summary>
        /// Instantiate for the folder that lists the snapshots of a live folder.
        /// </summary>
        /// <param name="containerKey">Key of the container.</param>
        /// <param name="folderId">Object ID of the live folder; 0 for the container's root.</param>
        public WardenNfsSnapshotSourceId(ulong containerKey, long folderId)
        {
            ContainerKey = containerKey;
            FolderId = Math.Max(0, folderId);
            NodeId = String.Empty;
        }

        /// <summary>
        /// Instantiate for a file or folder of a snapshot.
        /// </summary>
        /// <param name="containerKey">Key of the container.</param>
        /// <param name="folderId">Object ID of the live folder; 0 for the container's root.</param>
        /// <param name="snapshotKey">Key of the snapshot.</param>
        /// <param name="nodeId">Node ID.</param>
        /// <exception cref="ArgumentException"><paramref name="nodeId"/> is not a node ID.</exception>
        public WardenNfsSnapshotSourceId(ulong containerKey, long folderId, ulong snapshotKey, string nodeId)
        {
            if (!SnapshotTreeNode.IsNodeId(nodeId)) throw new ArgumentException("Not a node ID.", nameof(nodeId));
            ContainerKey = containerKey;
            FolderId = Math.Max(0, folderId);
            SnapshotKey = snapshotKey;
            NodeId = nodeId;
        }

        /// <summary>
        /// The 64 bits that stand for a container or snapshot identifier.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <returns>Key.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="id"/> is null.</exception>
        public static ulong KeyOf(string id)
        {
            ArgumentNullException.ThrowIfNull(id);
            return BinaryPrimitives.ReadUInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes(id)));
        }

        /// <summary>
        /// Parse an identifier.
        /// </summary>
        /// <param name="text">Text.</param>
        /// <param name="id">Identifier.</param>
        /// <returns>False when the text is none.</returns>
        public static bool TryParse(string? text, out WardenNfsSnapshotSourceId id)
        {
            id = new WardenNfsSnapshotSourceId(0, 0);
            if (text == null || !text.StartsWith(Prefix, StringComparison.Ordinal)) return false;
            string[] parts = text.Split(':');
            if (parts.Length != 3 && parts.Length != 5) return false;
            if (!UInt64.TryParse(parts[1], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong container)) return false;
            if (!Int64.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out long folder)) return false;
            if (parts.Length == 3)
            {
                id = new WardenNfsSnapshotSourceId(container, folder);
                return true;
            }

            if (!UInt64.TryParse(parts[3], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong snapshot) || !SnapshotTreeNode.IsNodeId(parts[4])) return false;
            id = new WardenNfsSnapshotSourceId(container, folder, snapshot, parts[4]);
            return true;
        }

        /// <summary>
        /// The identifier as text.
        /// </summary>
        /// <returns>Text.</returns>
        public override string ToString()
        {
            string text = Prefix + ContainerKey.ToString("x16", CultureInfo.InvariantCulture) + ":" + FolderId.ToString(CultureInfo.InvariantCulture);
            return IsList ? text : text + ":" + SnapshotKey.ToString("x16", CultureInfo.InvariantCulture) + ":" + NodeId;
        }
    }
}
