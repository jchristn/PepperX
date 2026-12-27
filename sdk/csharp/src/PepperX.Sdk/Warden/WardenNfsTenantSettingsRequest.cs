namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// Change a tenant's NFS settings. Properties left null keep their values. Enabling NFS needs TLS or Kerberos to
    /// be on, and a method the system does not allow cannot be turned on (400).
    /// </summary>
    public class WardenNfsTenantSettingsRequest
    {
        #region Public-Members

        /// <summary>
        /// Whether the tenant offers NFS, or null.
        /// </summary>
        public bool? Enabled { get; set; } = null;

        /// <summary>
        /// Mutual TLS mode, or null.
        /// </summary>
        public WardenFileAuthModeEnum? Tls { get; set; } = null;

        /// <summary>
        /// Kerberos mode, or null.
        /// </summary>
        public WardenFileAuthModeEnum? Kerberos { get; set; } = null;

        /// <summary>
        /// The weakest Kerberos flavor accepted, or null.
        /// </summary>
        public WardenKerberosFlavorEnum? KerberosMinimumFlavor { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenNfsTenantSettingsRequest()
        {
        }

        #endregion
    }
}
