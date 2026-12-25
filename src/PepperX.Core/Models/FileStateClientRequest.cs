namespace PepperX.Core.Models
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Register a protocol client record (<c>POST .../fs/state/clients</c>, internal: Warden hosts NFS and SMB and keeps their state
    /// in the cluster's).
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class FileStateClientRequest
    {
        #region Public-Members

        /// <summary>
        /// Client identifier, unique per protocol server, 1 to 256 characters.
        /// </summary>
        public string ClientId { get; set; } = String.Empty;

        /// <summary>
        /// Client identity (for example the NFS client owner string), or null for ClientId.
        /// </summary>
        public string? Owner { get; set; } = null;

        /// <summary>
        /// Protocol of the client, for example Nfs or Smb.
        /// </summary>
        public string Protocol { get; set; } = "Nfs";

        /// <summary>
        /// Lease length in seconds, or null for <c>Files.LockLeaseSeconds</c>.
        /// </summary>
        public int? LeaseSeconds { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileStateClientRequest()
        {
        }

        #endregion
    }
}
