namespace PepperX.Core.Models
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// An open file, or the locks of one lock owner in one file, that a client of a file protocol holds (archive/FILE_PROTOCOLS_PLAN.md FP16.6).
    /// </summary>
    public class FileHold
    {
        #region Public-Members

        /// <summary>
        /// Identifier, to release it with. It stays the same while the client holds the file.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// Open or Lock.
        /// </summary>
        public FileHoldKindEnum Kind { get; set; } = FileHoldKindEnum.Open;

        /// <summary>
        /// Nfs or Smb. State taken through the filesystem state routes counts as Nfs.
        /// </summary>
        public FileStateProtocolEnum Protocol { get; set; } = FileStateProtocolEnum.Nfs;

        /// <summary>
        /// The protocol as the client speaks it: <c>nfs3</c> (its lock manager, NLM), <c>nfs4.0</c>, <c>nfs4.1</c> (also 4.2), <c>smb</c>, or
        /// the name a client of the state routes gave.
        /// </summary>
        public string ClientProtocol { get; set; } = String.Empty;

        /// <summary>
        /// The client, to release everything it holds with. For SMB the client GUID, which a client before SMB 2.1 does not have:
        /// it is all zeros for every one of those.
        /// </summary>
        public string ClientId { get; set; } = String.Empty;

        /// <summary>
        /// What the client calls itself: for NFSv3 its host name, for NFSv4 its owner string, for SMB the user and the address it connected
        /// from. Null when it is not known. A client chooses its own name, so it proves nothing.
        /// </summary>
        public string? ClientName { get; set; } = null;

        /// <summary>
        /// Container name; null when the container no longer exists.
        /// </summary>
        public string? Container { get; set; } = null;

        /// <summary>
        /// Object ID of the file; null for a file in a snapshot.
        /// </summary>
        public long? ObjectId { get; set; } = null;

        /// <summary>
        /// The file's path in the container now; null when the object has no name (it was deleted while open).
        /// </summary>
        public string? Path { get; set; } = null;

        /// <summary>
        /// The lock owner or open owner inside the client: for NFSv3 the number the client gives (on Linux not a process ID).
        /// </summary>
        public string? Owner { get; set; } = null;

        /// <summary>
        /// What an open does with the file; None for an open that only reads or changes attributes, and for a lock.
        /// </summary>
        public FileShareModeEnum Access { get; set; } = FileShareModeEnum.None;

        /// <summary>
        /// What an open does not let others do.
        /// </summary>
        public FileShareModeEnum Deny { get; set; } = FileShareModeEnum.None;

        /// <summary>
        /// The locked ranges, for a lock. A length of 0 is to the end of the file for NFS.
        /// </summary>
        public List<FileStateRange> Ranges
        {
            get
            {
                return _Ranges;
            }
            set
            {
                _Ranges = value ?? new List<FileStateRange>();
            }
        }

        /// <summary>
        /// The server instance that serves the client: a node's ID for NFS, <c>smb-...</c> for a node's SMB server, or
        /// <c>warden-...</c> for a Warden.
        /// </summary>
        public string InstanceId { get; set; } = String.Empty;

        /// <summary>
        /// The node that recorded it. For a client of Warden the node Warden asked.
        /// </summary>
        public string NodeId { get; set; } = String.Empty;

        /// <summary>
        /// Whether that instance's lease is current. State of one whose lease ended is released, or held for reclaim, within a lease.
        /// </summary>
        public bool InstanceLive { get; set; } = true;

        /// <summary>
        /// When the file was opened, or when the client last changed the ranges it has locked in the file.
        /// </summary>
        public DateTime SinceUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Seconds since <see cref="SinceUtc"/>.
        /// </summary>
        public long AgeSeconds { get; set; } = 0;

        /// <summary>
        /// When the client last renewed its lease, for NFSv4. Null for NFSv3 and SMB, where nothing says that a client is still there.
        /// </summary>
        public DateTime? LastSeenUtc { get; set; } = null;

        /// <summary>
        /// When the client's own lease ends unless it renews, for NFSv4; what it holds is released then without an administrator.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>
        /// True for an SMB open whose connection was lost and that is kept for the client to take back.
        /// </summary>
        public bool Detached { get; set; } = false;

        #endregion

        #region Private-Members

        private List<FileStateRange> _Ranges = new List<FileStateRange>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileHold()
        {
        }

        #endregion
    }
}
