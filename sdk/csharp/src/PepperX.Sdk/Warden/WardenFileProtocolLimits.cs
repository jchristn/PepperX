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

        #endregion

        #region Private-Members

        private List<WardenNfsAuthMethodEnum> _AllowedNfsMethods = new List<WardenNfsAuthMethodEnum>();
        private List<string> _NfsHostnames = new List<string>();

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
