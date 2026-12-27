namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// Change a tenant's file-protocol settings. Sections and properties left null keep their values.
    /// </summary>
    public class WardenTenantFileProtocolsRequest
    {
        #region Public-Members

        /// <summary>
        /// NFS settings to change, or null.
        /// </summary>
        public WardenNfsTenantSettingsRequest? Nfs { get; set; } = null;

        /// <summary>
        /// SMB settings, or null to keep them.
        /// </summary>
        public WardenSmbTenantSettingsRequest? Smb { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenTenantFileProtocolsRequest()
        {
        }

        #endregion
    }
}
