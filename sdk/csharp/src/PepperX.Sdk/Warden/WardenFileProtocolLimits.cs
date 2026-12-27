namespace PepperX.Sdk.Warden
{
    using System.Collections.Generic;

    /// <summary>
    /// What the system allows for file protocols (read only), as reported with a tenant's file-protocol settings.
    /// </summary>
    public class WardenFileProtocolLimits
    {
        #region Public-Members

        /// <summary>
        /// Whether Warden's NFS listener is enabled (<c>dataPlane.nfs.enabled</c>).
        /// </summary>
        public bool NfsListening { get; set; } = false;

        /// <summary>
        /// The NFS methods a tenant may turn on (<c>files.allowedNfsMethods</c>). Never null.
        /// </summary>
        public List<WardenNfsAuthMethodEnum> AllowedNfsMethods
        {
            get
            {
                return _AllowedNfsMethods;
            }
            set
            {
                _AllowedNfsMethods = value ?? new List<WardenNfsAuthMethodEnum>();
            }
        }

        /// <summary>
        /// The host names NFS clients mount. Never null.
        /// </summary>
        public List<string> NfsHostnames
        {
            get
            {
                return _NfsHostnames;
            }
            set
            {
                _NfsHostnames = value ?? new List<string>();
            }
        }

        /// <summary>
        /// The NFS port.
        /// </summary>
        public int NfsPort { get; set; } = 0;

        /// <summary>
        /// Whether Warden's SMB listener is enabled (<c>dataPlane.smb.enabled</c>).
        /// </summary>
        public bool SmbListening { get; set; } = false;

        /// <summary>
        /// The SMB sign-in methods a tenant may turn on (<c>files.allowedSmbMethods</c>). Never null.
        /// </summary>
        public List<WardenSmbAuthMethodEnum> AllowedSmbMethods
        {
            get
            {
                return _AllowedSmbMethods;
            }
            set
            {
                _AllowedSmbMethods = value ?? new List<WardenSmbAuthMethodEnum>();
            }
        }

        /// <summary>
        /// Whether this version of Warden can accept Kerberos over SMB.
        /// </summary>
        public bool SmbKerberosAvailable { get; set; } = false;

        /// <summary>
        /// The host names SMB clients connect to. Never null.
        /// </summary>
        public List<string> SmbHostnames
        {
            get
            {
                return _SmbHostnames;
            }
            set
            {
                _SmbHostnames = value ?? new List<string>();
            }
        }

        /// <summary>
        /// The SMB port.
        /// </summary>
        public int SmbPort { get; set; } = 0;

        /// <summary>
        /// The lowest SMB dialect accepted (<c>dataPlane.smb.minDialect</c>), or null when Warden did not report it.
        /// </summary>
        public string? SmbMinDialect { get; set; } = null;

        #endregion

        #region Private-Members

        private List<WardenNfsAuthMethodEnum> _AllowedNfsMethods = new List<WardenNfsAuthMethodEnum>();
        private List<string> _NfsHostnames = new List<string>();
        private List<WardenSmbAuthMethodEnum> _AllowedSmbMethods = new List<WardenSmbAuthMethodEnum>();
        private List<string> _SmbHostnames = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenFileProtocolLimits()
        {
        }

        #endregion
    }
}
