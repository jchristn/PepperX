namespace PepperX.Core.Requests
{
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;

    /// <summary>
    /// Create or replace an NFS export (<c>POST /v1.0/admin/nfs/exports</c>, <c>PUT /v1.0/admin/nfs/exports/{id}</c>).
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class NfsExportRequest
    {
        #region Public-Members

        /// <summary>
        /// Export name, 1 to 64 of letters, digits, <c>.</c>, <c>_</c>, <c>-</c>, with single <c>/</c> between parts. Unique
        /// ignoring case. Required.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Container name. Required.
        /// </summary>
        public string? ContainerName { get; set; } = null;

        /// <summary>
        /// Folder in the container, empty or null for the root.
        /// </summary>
        public string? Path { get; set; } = null;

        /// <summary>
        /// 1 to 64 CIDR ranges, IPv4 or IPv6; a bare address means one host. Required.
        /// </summary>
        public List<string>? ClientNetworks { get; set; } = null;

        /// <summary>
        /// Read-only export. Default false.
        /// </summary>
        public bool ReadOnly { get; set; } = false;

        /// <summary>
        /// Squash. Default Root.
        /// </summary>
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public NfsSquashEnum Squash { get; set; } = NfsSquashEnum.Root;

        /// <summary>
        /// Anonymous uid, 0 to 4294967294. Default 65534.
        /// </summary>
        public long AnonymousUid { get; set; } = PepperX.Core.Models.NfsExport.DefaultAnonymousId;

        /// <summary>
        /// Anonymous gid, 0 to 4294967294. Default 65534.
        /// </summary>
        public long AnonymousGid { get; set; } = PepperX.Core.Models.NfsExport.DefaultAnonymousId;

        /// <summary>
        /// Refuse clients that do not use RPC-with-TLS; needs an <c>Nfs.Tls</c> certificate. Default false.
        /// </summary>
        public bool RequireTls { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public NfsExportRequest()
        {
        }

        #endregion
    }
}
