namespace PepperX.Warden.Core.Responses
{
    using System;

    /// <summary>
    /// What anyone of a tenant needs to connect over NFS and SMB (FP29.4): the settings in force, which are the tenant's within
    /// what the system allows. The tenant's saved choices and the system's limits stay with administrators.
    /// </summary>
    public class FileProtocolsConnect
    {
        /// <summary>
        /// Tenant.
        /// </summary>
        public string TenantId { get; set; } = String.Empty;

        /// <summary>
        /// NFS.
        /// </summary>
        public NfsConnect Nfs { get; set; } = new NfsConnect();

        /// <summary>
        /// SMB.
        /// </summary>
        public SmbConnect Smb { get; set; } = new SmbConnect();
    }
}
