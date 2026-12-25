namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// An SMB share: a container, or a folder in it, offered to SMB clients on given networks. The share holds the
    /// folder's object ID, so it follows a rename of the folder.
    /// </summary>
    public class SmbShare
    {
        #region Public-Members

        /// <summary>
        /// Identifier, prefixed <c>shr_</c>.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// Share name clients connect to (<c>\\server\Name</c>), unique on the controller ignoring case.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Container name.
        /// </summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>
        /// Container identifier.
        /// </summary>
        public string ContainerId { get; set; } = String.Empty;

        /// <summary>
        /// The folder's current path relative to the container root; empty for the root.
        /// </summary>
        public string Path { get; set; } = String.Empty;

        /// <summary>
        /// Object ID of the shared folder.
        /// </summary>
        public long FolderObjectId { get; set; } = 0;

        /// <summary>
        /// CIDR ranges, IPv4 or IPv6, that may connect.
        /// </summary>
        public List<string> ClientNetworks
        {
            get
            {
                return _ClientNetworks;
            }
            set
            {
                _ClientNetworks = value ?? new List<string>();
            }
        }

        /// <summary>
        /// Whether clients can only read.
        /// </summary>
        public bool ReadOnly { get; set; } = false;

        /// <summary>
        /// Accounts that may connect, or null for every account.
        /// </summary>
        public List<string>? Accounts { get; set; } = null;

        /// <summary>
        /// What guest sessions may do.
        /// </summary>
        public SmbGuestAccessEnum GuestAccess { get; set; } = SmbGuestAccessEnum.None;

        /// <summary>
        /// Encryption the share asks for.
        /// </summary>
        public SmbEncryptionEnum Encryption { get; set; } = SmbEncryptionEnum.Preferred;

        /// <summary>
        /// Whether every write is made durable before it is acknowledged, as if the client asked for write-through.
        /// </summary>
        public bool WriteThroughAlways { get; set; } = false;

        /// <summary>
        /// Address of the last client that connected, or null.
        /// </summary>
        public string? LastClientAddress { get; set; } = null;

        /// <summary>
        /// When the last client connected, UTC, or null.
        /// </summary>
        public DateTime? LastClientUtc { get; set; } = null;

        /// <summary>
        /// When the share was created, UTC.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// When the share last changed, UTC.
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// On create and update only: why clients cannot connect yet (SMB off, guests off), or why the share is lost on
        /// restart (Memory mode). Null otherwise.
        /// </summary>
        public List<string>? Warnings { get; set; } = null;

        #endregion

        #region Private-Members

        private List<string> _ClientNetworks = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SmbShare()
        {
        }

        #endregion
    }
}
