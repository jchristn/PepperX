namespace PepperX.Warden.Core.Database.SqlServer.Queries
{
    /// <summary>
    /// SQL Server SQL for <c>rolepermissionmaps</c>. Parameters are named after columns.
    /// </summary>
    public static class SqlServerRolePermissionMapQueries
    {
        /// <summary>
        /// Every column, in model order.
        /// </summary>
        public const string Columns = "guid, tenantguid, roleguid, permissionguid, isprotected, active, createdutc, lastupdateutc";

        /// <summary>
        /// Insert.
        /// </summary>
        public const string Insert = "INSERT INTO rolepermissionmaps (guid, tenantguid, roleguid, permissionguid, isprotected, active, createdutc, lastupdateutc) VALUES (@guid, @tenantguid, @roleguid, @permissionguid, @isprotected, @active, @createdutc, @lastupdateutc)";

        /// <summary>
        /// Update.
        /// </summary>
        public const string Update = "UPDATE rolepermissionmaps SET roleguid = @roleguid, permissionguid = @permissionguid, isprotected = @isprotected, active = @active, lastupdateutc = @lastupdateutc WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Select.
        /// </summary>
        public const string Select = "SELECT guid, tenantguid, roleguid, permissionguid, isprotected, active, createdutc, lastupdateutc FROM rolepermissionmaps WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Delete.
        /// </summary>
        public const string Delete = "DELETE FROM rolepermissionmaps WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// UpdateBuiltIn.
        /// </summary>
        public const string UpdateBuiltIn = "UPDATE rolepermissionmaps SET roleguid = @roleguid, permissionguid = @permissionguid, isprotected = @isprotected, active = @active, lastupdateutc = @lastupdateutc WHERE tenantguid IS NULL AND guid = @guid";

        /// <summary>
        /// SelectBuiltIn.
        /// </summary>
        public const string SelectBuiltIn = "SELECT guid, tenantguid, roleguid, permissionguid, isprotected, active, createdutc, lastupdateutc FROM rolepermissionmaps WHERE tenantguid IS NULL AND guid = @guid";

        /// <summary>
        /// DeleteBuiltIn.
        /// </summary>
        public const string DeleteBuiltIn = "DELETE FROM rolepermissionmaps WHERE tenantguid IS NULL AND guid = @guid";

        /// <summary>
        /// Paging clause for enumerations.
        /// </summary>
        public const string Paging = "OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY";
    }
}
