namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// Change a tenant's SMB settings. Properties left null keep their values. Enabling SMB needs a sign-in method to be on,
    /// and a method the system does not allow cannot be turned on (400).
    /// </summary>
    public class WardenSmbTenantSettingsRequest
    {
        #region Public-Members

        /// <summary>
        /// Whether the tenant offers SMB, or null.
        /// </summary>
        public bool? Enabled { get; set; } = null;

        /// <summary>
        /// Accept access keys, or null.
        /// </summary>
        public bool? AccessKey { get; set; } = null;

        /// <summary>
        /// Accept SMB passwords, or null.
        /// </summary>
        public bool? Password { get; set; } = null;

        /// <summary>
        /// Accept Kerberos, or null. This version of Warden refuses true.
        /// </summary>
        public bool? Kerberos { get; set; } = null;

        /// <summary>
        /// The encryption policy, or null.
        /// </summary>
        public WardenSmbEncryptionEnum? Encryption { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenSmbTenantSettingsRequest()
        {
        }

        #endregion
    }
}
