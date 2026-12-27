namespace PepperX.Core.Models
{
    using System;
    using System.Buffers.Binary;
    using System.Globalization;
    using System.Security.Cryptography;
    using System.Text;
    using PepperX.Core.Enums;

    /// <summary>
    /// A file or folder of a snapshot (archive/FILE_PROTOCOLS_PLAN.md FP25). A snapshot never changes, so a node is the same whenever and
    /// wherever it is read.
    /// </summary>
    public sealed class SnapshotTreeNode
    {
        #region Public-Members

        /// <summary>
        /// Characters of a node ID: 16 bytes of hash and 2 of depth, in lower-case hexadecimal.
        /// </summary>
        public const int NodeIdLength = 36;

        /// <summary>
        /// Node ID of the container's root folder in every snapshot.
        /// </summary>
        public const string RootNodeId = "000000000000000000000000000000000000";

        /// <summary>
        /// Names the node in its snapshot: the first 16 bytes of the SHA-256 of the first key at or under it, and how many folders
        /// deep it is. It stays valid across restarts and is the same on every node.
        /// </summary>
        public string NodeId { get; }

        /// <summary>
        /// Path in the snapshot, without a trailing slash; empty for the container's root.
        /// </summary>
        public string Path { get; }

        /// <summary>
        /// Last part of the path.
        /// </summary>
        public string Name
        {
            get
            {
                return Path.Substring(Path.LastIndexOf('/') + 1);
            }
        }

        /// <summary>
        /// What it is.
        /// </summary>
        public FsEntryKindEnum Kind { get; }

        /// <summary>
        /// The object it is, or null for the root and for a folder that is there only because of the names under it.
        /// </summary>
        public BackupObjectRecord? Record { get; }

        /// <summary>
        /// What was set on the container's root folder when the snapshot was taken, for the root.
        /// </summary>
        public FsRootAttributes? Root { get; }

        /// <summary>
        /// Object ID the file or folder has, or had, in the live container; 0 when the snapshot does not record one.
        /// </summary>
        public long ObjectId
        {
            get
            {
                return Record?.ObjectId ?? 0;
            }
        }

        /// <summary>
        /// Size in bytes; 0 for a folder.
        /// </summary>
        public long SizeBytes
        {
            get
            {
                return Kind == FsEntryKindEnum.Directory ? 0 : Math.Max(0, Record?.SizeBytes ?? 0);
            }
        }

        /// <summary>
        /// Names of the object in the snapshot (hard links).
        /// </summary>
        public int LinkCount
        {
            get
            {
                return Math.Max(1, (Record?.Links?.Count ?? 0) + 1);
            }
        }

        #endregion

        #region Private-Members

        private const ulong _SnapshotBit = 1UL << 63;
        private const int _KeyLength = 16;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="nodeId">Node ID.</param>
        /// <param name="path">Path in the snapshot.</param>
        /// <param name="kind">Kind.</param>
        /// <param name="record">The object, or null.</param>
        /// <param name="root">Attributes of the root folder, or null.</param>
        public SnapshotTreeNode(string nodeId, string path, FsEntryKindEnum kind, BackupObjectRecord? record, FsRootAttributes? root = null)
        {
            NodeId = nodeId ?? throw new ArgumentNullException(nameof(nodeId));
            Path = path ?? throw new ArgumentNullException(nameof(path));
            Kind = kind;
            Record = record;
            Root = root;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The file ID clients see for a file or folder of a snapshot: the same for every name of a hard-linked file, different in
        /// every snapshot, and never the ID of a live object (those have the top bit clear).
        /// </summary>
        /// <param name="snapshotId">Snapshot identifier.</param>
        /// <param name="objectId">Object ID the snapshot records, or 0.</param>
        /// <param name="path">Path in the snapshot, which tells it apart when there is no object ID.</param>
        /// <returns>File ID.</returns>
        public static ulong FileIdOf(string snapshotId, long objectId, string path)
        {
            string text = objectId > 0 ? "o:" + objectId.ToString(CultureInfo.InvariantCulture) : "p:" + path;
            return HashOf(snapshotId + "/" + text);
        }

        /// <summary>
        /// The file ID of a folder that lists the snapshots of a live folder.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="folderId">Object ID of the live folder.</param>
        /// <returns>File ID.</returns>
        public static ulong ListFileIdOf(string containerId, long folderId)
        {
            return HashOf("list:" + containerId + "/" + folderId.ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// What NFS servers call a file of a snapshot in the file protocol state (<see cref="FileNfsStateRequest.SnapshotFile"/>). It
        /// follows from a file handle alone, so two names of a hard-linked file have separate state.
        /// </summary>
        /// <param name="snapshotKey">First 64 bits of the SHA-256 hash of the snapshot's ID.</param>
        /// <param name="nodeId">Node ID of the file.</param>
        /// <returns>The name.</returns>
        public static string StateNameOf(ulong snapshotKey, string nodeId)
        {
            if (!IsNodeId(nodeId)) throw new ArgumentException("Not a node ID.", nameof(nodeId));
            return snapshotKey.ToString("x16", CultureInfo.InvariantCulture) + ":" + nodeId;
        }

        /// <summary>
        /// What SMB servers call a file of a snapshot in the file protocol state (<see cref="FileSmbStateRequest.SnapshotFile"/>).
        /// </summary>
        /// <param name="fileId">File ID (<see cref="FileIdOf"/>).</param>
        /// <returns>The name.</returns>
        public static string StateNameOf(ulong fileId)
        {
            return fileId.ToString("x16", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Whether a text is a name from <see cref="StateNameOf(ulong, string)"/>.
        /// </summary>
        /// <param name="name">Text.</param>
        /// <returns>True when it is.</returns>
        public static bool IsNfsStateName(string? name)
        {
            return name != null && name.Length == _KeyLength + 1 + NodeIdLength && name[_KeyLength] == ':' && TryParseKey(name.Substring(0, _KeyLength), out _) && IsNodeId(name.Substring(_KeyLength + 1));
        }

        /// <summary>
        /// The file ID of a name from <see cref="StateNameOf(ulong)"/>.
        /// </summary>
        /// <param name="name">Text.</param>
        /// <param name="fileId">File ID.</param>
        /// <returns>False when it is no such name.</returns>
        public static bool TryParseSmbStateName(string? name, out ulong fileId)
        {
            return TryParseKey(name, out fileId) && (fileId & _SnapshotBit) != 0;
        }

        /// <summary>
        /// Whether a text has the form of a node ID.
        /// </summary>
        /// <param name="nodeId">Text.</param>
        /// <returns>True when it has.</returns>
        public static bool IsNodeId(string? nodeId)
        {
            if (nodeId == null || nodeId.Length != NodeIdLength) return false;
            foreach (char c in nodeId)
            {
                if (!Char.IsAsciiHexDigitLower(c) && !Char.IsAsciiDigit(c)) return false;
            }
            return true;
        }

        #endregion

        #region Private-Methods

        private static bool TryParseKey(string? text, out ulong key)
        {
            key = 0;
            return text != null && text.Length == _KeyLength && UInt64.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out key)
                && String.Equals(text, key.ToString("x16", CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        private static ulong HashOf(string text)
        {
            return BinaryPrimitives.ReadUInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes(text))) | _SnapshotBit;
        }

        #endregion
    }
}
