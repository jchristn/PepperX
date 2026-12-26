namespace PepperX.Sdk.Warden
{
    using System;

    /// <summary>
    /// A tenant's file-protocol settings (<c>/v1.0/tenants/{tenantGuid}/file-protocols</c>): whether it offers NFS and
    /// SMB and how their clients authenticate, with the limits the system sets.
    /// </summary>
    public class WardenTenantFileProtocols
    {
        #region Public-Members

        /// <summary>
        /// Tenant ID.
        /// </summary>
        public string TenantId { get; set; } = String.Empty;

        /// <summary>
        /// NFS settings. Never null.
        /// </summary>
        public WardenNfsTenantSettings Nfs
        {
            get
            {
                return _Nfs;
            }
            set
            {
                _Nfs = value ?? new WardenNfsTenantSettings();
            }
        }

        /// <summary>
        /// SMB settings. Never null.
        /// </summary>
        public WardenSmbTenantSettings Smb
        {
            get
            {
                return _Smb;
            }
            set
            {
                _Smb = value ?? new WardenSmbTenantSettings();
            }
        }

        /// <summary>
        /// What the system allows (read only), or null when Warden did not report it.
        /// </summary>
        public WardenFileProtocolLimits? System { get; set; } = null;

        /// <summary>
        /// Creation time, UTC.
        /// </summary>
        public DateTime? CreatedUtc { get; set; } = null;

        /// <summary>
        /// Last update time, UTC.
        /// </summary>
        public DateTime? LastUpdateUtc { get; set; } = null;

        #endregion

        #region Private-Members

        private WardenNfsTenantSettings _Nfs = new WardenNfsTenantSettings();
        private WardenSmbTenantSettings _Smb = new WardenSmbTenantSettings();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenTenantFileProtocols()
        {
        }

        #endregion
    }
}
