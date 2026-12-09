namespace PepperX.Warden.Core.Database.Postgresql.Queries
{
    /// <summary>
    /// PostgreSQL SQL for <c>containerrespindexes</c>. Parameters are named after columns.
    /// </summary>
    public static class PostgresqlContainerRespIndexQueries
    {
        /// <summary>
        /// Every column, in model order.
        /// </summary>
        public const string Columns = "guid, tenantguid, respindex, containerguid, active, createdutc, lastupdateutc";

        /// <summary>
        /// Insert.
        /// </summary>
        public const string Insert = "INSERT INTO containerrespindexes (guid, tenantguid, respindex, containerguid, active, createdutc, lastupdateutc) VALUES (@guid, @tenantguid, @respindex, @containerguid, @active, @createdutc, @lastupdateutc)";

        /// <summary>
        /// Read the mapping of an index.
        /// </summary>
        public const string SelectByIndex = "SELECT guid, tenantguid, respindex, containerguid, active, createdutc, lastupdateutc FROM containerrespindexes WHERE tenantguid = @tenantguid AND respindex = @respindex";

        /// <summary>
        /// Read the mapping of a container.
        /// </summary>
        public const string SelectByContainer = "SELECT guid, tenantguid, respindex, containerguid, active, createdutc, lastupdateutc FROM containerrespindexes WHERE tenantguid = @tenantguid AND containerguid = @containerguid";

        /// <summary>
        /// Delete the mapping of a container.
        /// </summary>
        public const string DeleteByContainer = "DELETE FROM containerrespindexes WHERE tenantguid = @tenantguid AND containerguid = @containerguid";

        /// <summary>
        /// Every mapping in a tenant, by index.
        /// </summary>
        public const string List = "SELECT guid, tenantguid, respindex, containerguid, active, createdutc, lastupdateutc FROM containerrespindexes WHERE tenantguid = @tenantguid ORDER BY respindex";
    }
}
