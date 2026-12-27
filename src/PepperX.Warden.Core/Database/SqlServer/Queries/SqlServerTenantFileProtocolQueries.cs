namespace PepperX.Warden.Core.Database.SqlServer.Queries
{
    /// <summary>
    /// SQL Server SQL for <c>tenantfileprotocols</c> (archive/FILE_PROTOCOLS_PLAN.md FP9). Parameters are named after columns.
    /// </summary>
    public static class SqlServerTenantFileProtocolQueries
    {
        /// <summary>
        /// A tenant's settings.
        /// </summary>
        public const string Select = "SELECT tenantguid, nfsenabled, nfstls, nfskerberos, nfskerberosminimum, smbenabled, smbaccesskey, smbpassword, smbkerberos, smbencryption, createdutc, lastupdateutc FROM tenantfileprotocols WHERE tenantguid = @tenantguid";

        /// <summary>
        /// Create or replace a tenant's settings.
        /// </summary>
        public const string Upsert = "MERGE tenantfileprotocols WITH (HOLDLOCK) AS t USING (SELECT @tenantguid AS tenantguid) AS s ON t.tenantguid = s.tenantguid WHEN MATCHED THEN UPDATE SET nfsenabled = @nfsenabled, nfstls = @nfstls, nfskerberos = @nfskerberos, nfskerberosminimum = @nfskerberosminimum, smbenabled = @smbenabled, smbaccesskey = @smbaccesskey, smbpassword = @smbpassword, smbkerberos = @smbkerberos, smbencryption = @smbencryption, lastupdateutc = @lastupdateutc WHEN NOT MATCHED THEN INSERT (tenantguid, nfsenabled, nfstls, nfskerberos, nfskerberosminimum, smbenabled, smbaccesskey, smbpassword, smbkerberos, smbencryption, createdutc, lastupdateutc) VALUES (@tenantguid, @nfsenabled, @nfstls, @nfskerberos, @nfskerberosminimum, @smbenabled, @smbaccesskey, @smbpassword, @smbkerberos, @smbencryption, @createdutc, @lastupdateutc);";
    }
}
