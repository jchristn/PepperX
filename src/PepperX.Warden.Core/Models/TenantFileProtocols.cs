namespace PepperX.Warden.Core.Models
{
    using System;

    /// <summary>
    /// A tenant's file-protocol settings (archive/FILE_PROTOCOLS_PLAN.md F7, F8): which of NFS and SMB the tenant offers through
    /// Warden and how its clients authenticate, decided by the tenant's administrator within the system's limits. A tenant
    /// with no record has every protocol off.
    /// </summary>
    public class TenantFileProtocols
    {
        /// <summary>
        /// Tenant.
        /// </summary>
        public string TenantId { get; set; } = String.Empty;

        /// <summary>
        /// NFS settings.
        /// </summary>
        public NfsTenantSettings Nfs
        {
            get
            {
                return _Nfs;
            }
            set
            {
                _Nfs = value ?? new NfsTenantSettings();
            }
        }

        /// <summary>
        /// SMB settings.
        /// </summary>
        public SmbTenantSettings Smb
        {
            get
            {
                return _Smb;
            }
            set
            {
                _Smb = value ?? new SmbTenantSettings();
            }
        }

        /// <summary>
        /// What the system lets tenants enable, for the dashboard and SDKs. Filled in answers; never stored.
        /// </summary>
        public FileProtocolLimits? System { get; set; } = null;

        /// <summary>
        /// Creation time, UTC. Equal to <see cref="LastUpdateUtc"/> for a tenant that has never saved settings.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Last change, UTC.
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;

        private NfsTenantSettings _Nfs = new NfsTenantSettings();
        private SmbTenantSettings _Smb = new SmbTenantSettings();

        /// <summary>
        /// The settings of a tenant that has saved none: everything off.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <returns>Settings.</returns>
        public static TenantFileProtocols Defaults(string tenantId)
        {
            DateTime now = DateTime.UtcNow;
            return new TenantFileProtocols { TenantId = tenantId, CreatedUtc = now, LastUpdateUtc = now };
        }
    }
}
