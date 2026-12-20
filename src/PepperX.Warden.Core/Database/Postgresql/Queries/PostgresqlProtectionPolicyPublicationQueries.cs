namespace PepperX.Warden.Core.Database.Postgresql.Queries
{
    /// <summary>
    /// PostgreSQL SQL for <c>protectionpolicypublications</c>. Parameters are named after columns.
    /// </summary>
    public static class PostgresqlProtectionPolicyPublicationQueries
    {
        /// <summary>
        /// Every column, in model order.
        /// </summary>
        public const string Columns = "guid, policyguid, tenantguid, active, createdutc, lastupdateutc";

        /// <summary>
        /// Insert.
        /// </summary>
        public const string Insert = "INSERT INTO protectionpolicypublications (guid, policyguid, tenantguid, active, createdutc, lastupdateutc) VALUES (@guid, @policyguid, @tenantguid, @active, @createdutc, @lastupdateutc)";

        /// <summary>
        /// Every record of a policy.
        /// </summary>
        public const string ListByPolicy = "SELECT guid, policyguid, tenantguid, active, createdutc, lastupdateutc FROM protectionpolicypublications WHERE policyguid = @policyguid ORDER BY tenantguid";

        /// <summary>
        /// Every record that applies to a tenant.
        /// </summary>
        public const string ListByTenant = "SELECT guid, policyguid, tenantguid, active, createdutc, lastupdateutc FROM protectionpolicypublications WHERE tenantguid IN (@tenantguid, @everytenant) ORDER BY policyguid";

        /// <summary>
        /// Delete the records of a policy.
        /// </summary>
        public const string DeleteByPolicy = "DELETE FROM protectionpolicypublications WHERE policyguid = @policyguid";
    }
}
