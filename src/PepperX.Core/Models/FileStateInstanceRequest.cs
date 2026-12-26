namespace PepperX.Core.Models
{
    using System;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;

    /// <summary>
    /// Register an instance of a server outside the cluster, or take it over after a restart (<c>PUT /v1.0/fs/state/instances/{id}</c>, internal).
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class FileStateInstanceRequest
    {
        #region Public-Members

        /// <summary>
        /// The protocol it serves.
        /// </summary>
        public FileStateProtocolEnum Protocol { get; set; } = FileStateProtocolEnum.Nfs;

        /// <summary>
        /// A secret only this server knows, 32 to 256 characters. The first registration sets it; later ones must present it.
        /// </summary>
        public string Secret { get; set; } = String.Empty;

        /// <summary>
        /// Lease in seconds, 15 to 600; null uses <c>Files.LockLeaseSeconds</c>.
        /// </summary>
        public int? LeaseSeconds { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileStateInstanceRequest()
        {
        }

        #endregion
    }
}
