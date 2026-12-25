namespace PepperX.Sdk.Warden
{
    using System.Collections.Generic;

    /// <summary>
    /// A tenant's NFS settings. AUTH_SYS alone is never accepted: an enabled tenant accepts mutual TLS, Kerberos, or both.
    /// </summary>
    public class WardenNfsTenantSettings
    {
        #region Public-Members

        /// <summary>
        /// Whether the tenant offers NFS. Default false.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Mutual TLS with a client certificate registered on a credential.
        /// </summary>
        public WardenFileAuthModeEnum Tls { get; set; } = WardenFileAuthModeEnum.Off;

        /// <summary>
        /// Kerberos (RPCSEC_GSS) with a principal of one of the tenant's realms.
        /// </summary>
        public WardenFileAuthModeEnum Kerberos { get; set; } = WardenFileAuthModeEnum.Off;

        /// <summary>
        /// The weakest Kerberos flavor accepted.
        /// </summary>
        public WardenKerberosFlavorEnum KerberosMinimumFlavor { get; set; } = WardenKerberosFlavorEnum.Krb5;

        /// <summary>
        /// The Kerberos flavors accepted, from the minimum up (read only); empty when Kerberos is off. Never null.
        /// </summary>
        public List<WardenKerberosFlavorEnum> KerberosFlavors
        {
            get
            {
                return _KerberosFlavors;
            }
            set
            {
                _KerberosFlavors = value ?? new List<WardenKerberosFlavorEnum>();
            }
        }

        #endregion

        #region Private-Members

        private List<WardenKerberosFlavorEnum> _KerberosFlavors = new List<WardenKerberosFlavorEnum>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenNfsTenantSettings()
        {
        }

        #endregion
    }
}
