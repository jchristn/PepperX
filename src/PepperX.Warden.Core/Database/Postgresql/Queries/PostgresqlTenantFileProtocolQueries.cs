namespace PepperX.Warden.Core.Database.Postgresql.Queries
{
    /// <summary>
    /// Postgresql SQL for <c>tenantfileprotocols</c> (FILE_PROTOCOLS_PLAN.md FP9). Parameters are named after columns.
    /// </summary>
    public static class PostgresqlTenantFileProtocolQueries
    {
        /// <summary>
        /// A tenant's settings.
        /// </summary>
        public const string Select = "SELECT tenantguid, nfsenabled, nfstls, nfskerberos, nfskerberosminimum, createdutc, lastupdateutc FROM tenantfileprotocols WHERE tenantguid = @tenantguid";

        /// <summary>
        /// Create or replace a tenant's settings.
        /// </summary>
        public const string Upsert = "INSERT INTO tenantfileprotocols (tenantguid, nfsenabled, nfstls, nfskerberos, nfskerberosminimum, createdutc, lastupdateutc) VALUES (@tenantguid, @nfsenabled, @nfstls, @nfskerberos, @nfskerberosminimum, @createdutc, @lastupdateutc) ON CONFLICT (tenantguid) DO UPDATE SET nfsenabled = excluded.nfsenabled, nfstls = excluded.nfstls, nfskerberos = excluded.nfskerberos, nfskerberosminimum = excluded.nfskerberosminimum, lastupdateutc = excluded.lastupdateutc";
    }
}
