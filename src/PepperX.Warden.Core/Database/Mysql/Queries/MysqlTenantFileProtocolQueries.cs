namespace PepperX.Warden.Core.Database.Mysql.Queries
{
    /// <summary>
    /// Mysql SQL for <c>tenantfileprotocols</c> (archive/FILE_PROTOCOLS_PLAN.md FP9). Parameters are named after columns.
    /// </summary>
    public static class MysqlTenantFileProtocolQueries
    {
        /// <summary>
        /// A tenant's settings.
        /// </summary>
        public const string Select = "SELECT tenantguid, nfsenabled, nfstls, nfskerberos, nfskerberosminimum, smbenabled, smbaccesskey, smbpassword, smbkerberos, smbencryption, createdutc, lastupdateutc FROM tenantfileprotocols WHERE tenantguid = @tenantguid";

        /// <summary>
        /// Create or replace a tenant's settings.
        /// </summary>
        public const string Upsert = "INSERT INTO tenantfileprotocols (tenantguid, nfsenabled, nfstls, nfskerberos, nfskerberosminimum, smbenabled, smbaccesskey, smbpassword, smbkerberos, smbencryption, createdutc, lastupdateutc) VALUES (@tenantguid, @nfsenabled, @nfstls, @nfskerberos, @nfskerberosminimum, @smbenabled, @smbaccesskey, @smbpassword, @smbkerberos, @smbencryption, @createdutc, @lastupdateutc) AS incoming ON DUPLICATE KEY UPDATE nfsenabled = incoming.nfsenabled, nfstls = incoming.nfstls, nfskerberos = incoming.nfskerberos, nfskerberosminimum = incoming.nfskerberosminimum, smbenabled = incoming.smbenabled, smbaccesskey = incoming.smbaccesskey, smbpassword = incoming.smbpassword, smbkerberos = incoming.smbkerberos, smbencryption = incoming.smbencryption, lastupdateutc = incoming.lastupdateutc";
    }
}
