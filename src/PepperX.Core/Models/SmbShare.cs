namespace PepperX.Core.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;

    /// <summary>
    /// An SMB share on this controller (archive/FILE_PROTOCOLS_PLAN.md FP8.2, design/files/DX.md "SMB shares"): a container, or a folder in
    /// it, offered to SMB clients on given networks. The share holds the folder's object ID, so it follows a later rename of
    /// the folder.
    /// </summary>
    public class SmbShare
    {
        /// <summary>
        /// Identifier, prefixed <c>shr_</c>.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// Share name clients connect to (<c>\\host\Name</c>); unique on the controller ignoring case.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Container name, or empty when the container no longer exists.
        /// </summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>
        /// Container identifier.
        /// </summary>
        public string ContainerId { get; set; } = String.Empty;

        /// <summary>
        /// The shared folder's path in the container (<c>""</c> for the root), as it is now.
        /// </summary>
        public string Path { get; set; } = String.Empty;

        /// <summary>
        /// The shared folder's object ID.
        /// </summary>
        public long FolderObjectId { get; set; } = 0;

        /// <summary>
        /// Networks (CIDR) clients may connect from. Never null.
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
        /// Whether every session is read-only on this share.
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
        /// Commit every write before replying (F22). Off by default: writes are buffered like Windows Server's cache and
        /// committed within <c>Files.WriteBackMaxAgeMs</c>, and a write-through write, FLUSH, and close always commit first.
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
        /// Creation time, UTC.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Last change, UTC.
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Warnings about the share as saved (on create and update only), or null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string>? Warnings { get; set; } = null;

        private List<string> _ClientNetworks = new List<string>();

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SmbShare()
        {
        }

        /// <summary>
        /// Copy the share.
        /// </summary>
        /// <returns>A copy.</returns>
        public SmbShare Clone()
        {
            return new SmbShare
            {
                Id = Id,
                Name = Name,
                ContainerName = ContainerName,
                ContainerId = ContainerId,
                Path = Path,
                FolderObjectId = FolderObjectId,
                ClientNetworks = new List<string>(_ClientNetworks),
                ReadOnly = ReadOnly,
                Accounts = Accounts != null ? new List<string>(Accounts) : null,
                GuestAccess = GuestAccess,
                Encryption = Encryption,
                WriteThroughAlways = WriteThroughAlways,
                LastClientAddress = LastClientAddress,
                LastClientUtc = LastClientUtc,
                CreatedUtc = CreatedUtc,
                LastUpdateUtc = LastUpdateUtc
            };
        }
    }
}
