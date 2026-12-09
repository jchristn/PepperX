namespace PepperX.Warden.Core.Database.SqlServer.Queries
{
    /// <summary>
    /// SQL Server SQL for <c>permissions</c>. Parameters are named after columns.
    /// </summary>
    public static class SqlServerPermissionQueries
    {
        /// <summary>
        /// Every column, in model order.
        /// </summary>
        public const string Columns = "guid, tenantguid, name, permissiontype, isprotected, active, createdutc, lastupdateutc";

        /// <summary>
        /// Insert.
        /// </summary>
        public const string Insert = "INSERT INTO permissions (guid, tenantguid, name, permissiontype, isprotected, active, createdutc, lastupdateutc) VALUES (@guid, @tenantguid, @name, @permissiontype, @isprotected, @active, @createdutc, @lastupdateutc)";

        /// <summary>
        /// Update.
        /// </summary>
        public const string Update = "UPDATE permissions SET name = @name, permissiontype = @permissiontype, isprotected = @isprotected, active = @active, lastupdateutc = @lastupdateutc WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Select.
        /// </summary>
        public const string Select = "SELECT guid, tenantguid, name, permissiontype, isprotected, active, createdutc, lastupdateutc FROM permissions WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Delete.
        /// </summary>
        public const string Delete = "DELETE FROM permissions WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// UpdateBuiltIn.
        /// </summary>
        public const string UpdateBuiltIn = "UPDATE permissions SET name = @name, permissiontype = @permissiontype, isprotected = @isprotected, active = @active, lastupdateutc = @lastupdateutc WHERE tenantguid IS NULL AND guid = @guid";

        /// <summary>
        /// SelectBuiltIn.
        /// </summary>
        public const string SelectBuiltIn = "SELECT guid, tenantguid, name, permissiontype, isprotected, active, createdutc, lastupdateutc FROM permissions WHERE tenantguid IS NULL AND guid = @guid";

        /// <summary>
        /// DeleteBuiltIn.
        /// </summary>
        public const string DeleteBuiltIn = "DELETE FROM permissions WHERE tenantguid IS NULL AND guid = @guid";

        /// <summary>
        /// Cascade step 0 of a delete (children before parents).
        /// </summary>
        public const string Cascade0 = "DELETE FROM rolepermissionmaps WHERE tenantguid = @tenantguid AND permissionguid = @guid";

        /// <summary>
        /// Cascade step BuiltIn0 of a delete (children before parents).
        /// </summary>
        public const string CascadeBuiltIn0 = "DELETE FROM rolepermissionmaps WHERE tenantguid IS NULL AND permissionguid = @guid";

        /// <summary>
        /// InsertResourceTypes.
        /// </summary>
        public const string InsertResourceTypes = "INSERT INTO permissionresourcetypes (guid, tenantguid, permissionguid, resourcetype, active, createdutc, lastupdateutc) VALUES (@guid, @tenantguid, @parent, @value, @active, @now, @now)";

        /// <summary>
        /// DeleteResourceTypes.
        /// </summary>
        public const string DeleteResourceTypes = "DELETE FROM permissionresourcetypes WHERE permissionguid = @guid";

        /// <summary>
        /// Children of several parents; <c>{0}</c> is the parameter list.
        /// </summary>
        public const string SelectResourceTypes = "SELECT permissionguid AS parent, resourcetype AS value FROM permissionresourcetypes WHERE permissionguid IN ({0}) ORDER BY id";

        /// <summary>
        /// InsertOperationTypes.
        /// </summary>
        public const string InsertOperationTypes = "INSERT INTO permissionoperationtypes (guid, tenantguid, permissionguid, operationtype, active, createdutc, lastupdateutc) VALUES (@guid, @tenantguid, @parent, @value, @active, @now, @now)";

        /// <summary>
        /// DeleteOperationTypes.
        /// </summary>
        public const string DeleteOperationTypes = "DELETE FROM permissionoperationtypes WHERE permissionguid = @guid";

        /// <summary>
        /// Children of several parents; <c>{0}</c> is the parameter list.
        /// </summary>
        public const string SelectOperationTypes = "SELECT permissionguid AS parent, operationtype AS value FROM permissionoperationtypes WHERE permissionguid IN ({0}) ORDER BY id";

        /// <summary>
        /// Paging clause for enumerations.
        /// </summary>
        public const string Paging = "OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY";
    }
}
