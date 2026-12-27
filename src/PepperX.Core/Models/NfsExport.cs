namespace PepperX.Core.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;

    /// <summary>
    /// An NFS export (FP7.2): a folder of a container that NFS clients in the export's networks mount as
    /// <c>host:/{Name}</c>. Stored in the metadata database, so every controller of a cluster serves the same exports.
    /// </summary>
    public class NfsExport
    {
        #region Public-Members

        /// <summary>
        /// Identifier, prefix <c>nfx_</c>.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// Export name: clients mount <c>host:/{Name}</c>.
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
        /// The exported folder's current path in the container, empty for the root. Read-only: the export follows the folder
        /// by its object ID when the folder is renamed.
        /// </summary>
        public string Path { get; set; } = String.Empty;

        /// <summary>
        /// The exported folder's object ID, 0 for the container's root folder.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// CIDR ranges of the clients that may mount the export, IPv4 or IPv6.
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
        /// Clients may read but not change anything.
        /// </summary>
        public bool ReadOnly { get; set; } = false;

        /// <summary>
        /// How client ids are mapped.
        /// </summary>
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public NfsSquashEnum Squash { get; set; } = NfsSquashEnum.Root;

        /// <summary>
        /// The uid squashed callers act as, 0 to 4294967294.
        /// </summary>
        public long AnonymousUid { get; set; } = DefaultAnonymousId;

        /// <summary>
        /// The gid squashed callers act as, 0 to 4294967294.
        /// </summary>
        public long AnonymousGid { get; set; } = DefaultAnonymousId;

        /// <summary>
        /// Refuse clients that do not use RPC-with-TLS.
        /// </summary>
        public bool RequireTls { get; set; } = false;

        /// <summary>
        /// Address of the last client that mounted the export, or null.
        /// </summary>
        public string? LastClientAddress { get; set; } = null;

        /// <summary>
        /// When the last client mounted the export, or null.
        /// </summary>
        public DateTime? LastClientUtc { get; set; } = null;

        /// <summary>
        /// When the export was created.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// When the export was last changed.
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Notices about the saved export, only in create and update answers.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string>? Warnings { get; set; } = null;

        /// <summary>
        /// Default anonymous uid and gid (nobody).
        /// </summary>
        public const long DefaultAnonymousId = 65534;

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

        #region Public-Methods

        /// <summary>
        /// Copy the export.
        /// </summary>
        /// <returns>A copy.</returns>
        public NfsExport Clone()
        {
            return new NfsExport
            {
                Id = Id,
                Name = Name,
                ContainerName = ContainerName,
                ContainerId = ContainerId,
                Path = Path,
                ObjectId = ObjectId,
                ClientNetworks = new List<string>(_ClientNetworks),
                ReadOnly = ReadOnly,
                Squash = Squash,
                AnonymousUid = AnonymousUid,
                AnonymousGid = AnonymousGid,
                RequireTls = RequireTls,
                LastClientAddress = LastClientAddress,
                LastClientUtc = LastClientUtc,
                CreatedUtc = CreatedUtc,
                LastUpdateUtc = LastUpdateUtc,
                Warnings = Warnings != null ? new List<string>(Warnings) : null
            };
        }

        #endregion
    }
}
