namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// An NFS export to create, or the whole new state of one to replace (update is a full replace: a field left at
    /// its default is saved as that default).
    /// </summary>
    public class NfsExportRequest
    {
        #region Public-Members

        /// <summary>
        /// Export name. Required. 1 to 64 of letters, digits, '.', '_', and '-', with a single '/' between parts and
        /// none at either end. Unique on the controller ignoring case (409 Conflict). Clients mount
        /// <c>host:/{Name}</c>.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Name of the container to export. Required; must exist (404 NotFound).
        /// </summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>
        /// A folder in the container to export. Default empty: the container root. A missing folder is 404 NotFound;
        /// a file is 409 NotADirectory. Null is sent as empty.
        /// </summary>
        public string Path
        {
            get
            {
                return _Path;
            }
            set
            {
                _Path = value ?? String.Empty;
            }
        }

        /// <summary>
        /// CIDR ranges whose clients may mount the export. Required: 1 to 64 ranges, IPv4 or IPv6; a bare address means
        /// /32 or /128. Empty or invalid is 400 BadRequest with <c>Context.Field</c>. <c>0.0.0.0/0</c> or <c>::/0</c>
        /// adds a warning.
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
        /// When true, clients can read but not change anything. Default false.
        /// </summary>
        public bool ReadOnly { get; set; } = false;

        /// <summary>
        /// Which client users map to the anonymous user. Default <see cref="NfsSquashEnum.Root"/>;
        /// <see cref="NfsSquashEnum.None"/> adds a warning.
        /// </summary>
        public NfsSquashEnum Squash { get; set; } = NfsSquashEnum.Root;

        /// <summary>
        /// User ID that squashed users act as. Minimum 0, maximum 4294967294, default 65534.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 0 to 4294967294.</exception>
        public long AnonymousUid
        {
            get
            {
                return _AnonymousUid;
            }
            set
            {
                _AnonymousUid = CheckId(value, nameof(AnonymousUid));
            }
        }

        /// <summary>
        /// Group ID that squashed users act as. Minimum 0, maximum 4294967294, default 65534.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 0 to 4294967294.</exception>
        public long AnonymousGid
        {
            get
            {
                return _AnonymousGid;
            }
            set
            {
                _AnonymousGid = CheckId(value, nameof(AnonymousGid));
            }
        }

        /// <summary>
        /// When true, clients must mount over TLS. Default false. True while the controller has no <c>Nfs.Tls</c>
        /// certificate is 409 Conflict.
        /// </summary>
        public bool RequireTls { get; set; } = false;

        /// <summary>
        /// Largest user or group ID the node accepts: 4294967294.
        /// </summary>
        public const long MaxId = 4294967294L;

        #endregion

        #region Private-Members

        private string _Path = String.Empty;
        private List<string> _ClientNetworks = new List<string>();
        private long _AnonymousUid = 65534;
        private long _AnonymousGid = 65534;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public NfsExportRequest()
        {
        }

        /// <summary>
        /// The request that replaces an export with its own current state, to change a few fields and send back with
        /// <see cref="PepperXRestClient.UpdateNfsExportAsync"/>.
        /// </summary>
        /// <param name="export">The export, as read.</param>
        /// <returns>A request with every writable field of the export.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="export"/> is null.</exception>
        public static NfsExportRequest FromExport(NfsExport export)
        {
            if (export == null) throw new ArgumentNullException(nameof(export));
            return new NfsExportRequest
            {
                Name = export.Name,
                ContainerName = export.ContainerName,
                Path = export.Path,
                ClientNetworks = new List<string>(export.ClientNetworks),
                ReadOnly = export.ReadOnly,
                Squash = export.Squash,
                AnonymousUid = export.AnonymousUid,
                AnonymousGid = export.AnonymousGid,
                RequireTls = export.RequireTls
            };
        }

        #endregion

        #region Private-Methods

        private static long CheckId(long value, string name)
        {
            if (value < 0 || value > MaxId) throw new ArgumentOutOfRangeException(name, value, name + " must be 0 to " + MaxId + ".");
            return value;
        }

        #endregion
    }
}
