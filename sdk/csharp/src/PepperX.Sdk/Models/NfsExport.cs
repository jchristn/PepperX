namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// An NFS export: a folder of a container that NFS clients in the given networks mount as <c>host:/{Name}</c>.
    /// </summary>
    public class NfsExport
    {
        #region Public-Members

        /// <summary>
        /// Identifier, prefixed <c>nfx_</c>.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// Export name, unique on the controller ignoring case. Clients mount <c>host:/{Name}</c>.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Name of the container the export belongs to.
        /// </summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>
        /// Identifier of the container the export belongs to.
        /// </summary>
        public string ContainerId { get; set; } = String.Empty;

        /// <summary>
        /// The exported folder's current path in the container, empty for the container root. Read-only: the export
        /// holds <see cref="ObjectId"/>, so it follows a later rename of the folder.
        /// </summary>
        public string Path { get; set; } = String.Empty;

        /// <summary>
        /// Object ID of the exported folder, 0 for the container root.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// CIDR ranges, IPv4 or IPv6, whose clients may mount the export.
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
        /// When true, clients can read but not change anything.
        /// </summary>
        public bool ReadOnly { get; set; } = false;

        /// <summary>
        /// Which client users map to the anonymous user. Default <see cref="NfsSquashEnum.Root"/>.
        /// </summary>
        public NfsSquashEnum Squash { get; set; } = NfsSquashEnum.Root;

        /// <summary>
        /// User ID that squashed users act as. 0 to 4294967294, default 65534.
        /// </summary>
        public long AnonymousUid { get; set; } = 65534;

        /// <summary>
        /// Group ID that squashed users act as. 0 to 4294967294, default 65534.
        /// </summary>
        public long AnonymousGid { get; set; } = 65534;

        /// <summary>
        /// When true, clients must mount over TLS.
        /// </summary>
        public bool RequireTls { get; set; } = false;

        /// <summary>
        /// Address of the last client that mounted the export, or null when none has. Read-only.
        /// </summary>
        public string? LastClientAddress { get; set; } = null;

        /// <summary>
        /// When the last client mounted the export, UTC, or null when none has. Read-only.
        /// </summary>
        public DateTime? LastClientUtc { get; set; } = null;

        /// <summary>
        /// When the export was created, UTC.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// When the export last changed, UTC.
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Warnings about the saved export, for example that NFS is off on the controller, that any address can mount
        /// it, or that root is not squashed. Set only on the answers to create and update; null otherwise.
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
        public NfsExport()
        {
        }

        #endregion
    }
}
