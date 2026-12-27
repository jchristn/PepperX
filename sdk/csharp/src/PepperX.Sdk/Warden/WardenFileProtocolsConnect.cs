namespace PepperX.Sdk.Warden
{
    using System;

    /// <summary>
    /// What anyone of a tenant needs to connect over NFS and SMB: the settings in force, which are the tenant's within
    /// what the system allows.
    /// </summary>
    public class WardenFileProtocolsConnect
    {
        #region Public-Members

        /// <summary>
        /// Tenant ID.
        /// </summary>
        public string TenantId { get; set; } = String.Empty;

        /// <summary>
        /// NFS.
        /// </summary>
        public WardenNfsConnect Nfs { get; set; } = new WardenNfsConnect();

        /// <summary>
        /// SMB.
        /// </summary>
        public WardenSmbConnect Smb { get; set; } = new WardenSmbConnect();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenFileProtocolsConnect()
        {
        }

        #endregion
    }
}
