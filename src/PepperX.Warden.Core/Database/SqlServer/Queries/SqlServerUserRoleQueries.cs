namespace PepperX.Warden.Core.Database.SqlServer.Queries
{
    /// <summary>
    /// SQL Server SQL for <c>userroles</c>. Parameters are named after columns.
    /// </summary>
    public static class SqlServerUserRoleQueries
    {
        /// <summary>
        /// Every column, in model order.
        /// </summary>
        public const string Columns = "guid, tenantguid, name, description, isbuiltin, isprotected, active, createdutc, lastupdateutc";

        /// <summary>
        /// Insert.
        /// </summary>
        public const string Insert = "INSERT INTO userroles (guid, tenantguid, name, description, isbuiltin, isprotected, active, createdutc, lastupdateutc) VALUES (@guid, @tenantguid, @name, @description, @isbuiltin, @isprotected, @active, @createdutc, @lastupdateutc)";

        /// <summary>
        /// Update.
        /// </summary>
        public const string Update = "UPDATE userroles SET name = @name, description = @description, isbuiltin = @isbuiltin, isprotected = @isprotected, active = @active, lastupdateutc = @lastupdateutc WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Select.
        /// </summary>
        public const string Select = "SELECT guid, tenantguid, name, description, isbuiltin, isprotected, active, createdutc, lastupdateutc FROM userroles WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Delete.
        /// </summary>
        public const string Delete = "DELETE FROM userroles WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// UpdateBuiltIn.
        /// </summary>
        public const string UpdateBuiltIn = "UPDATE userroles SET name = @name, description = @description, isbuiltin = @isbuiltin, isprotected = @isprotected, active = @active, lastupdateutc = @lastupdateutc WHERE tenantguid IS NULL AND guid = @guid";

        /// <summary>
        /// SelectBuiltIn.
        /// </summary>
        public const string SelectBuiltIn = "SELECT guid, tenantguid, name, description, isbuiltin, isprotected, active, createdutc, lastupdateutc FROM userroles WHERE tenantguid IS NULL AND guid = @guid";

        /// <summary>
        /// DeleteBuiltIn.
        /// </summary>
        public const string DeleteBuiltIn = "DELETE FROM userroles WHERE tenantguid IS NULL AND guid = @guid";

        /// <summary>
        /// ReadByName.
        /// </summary>
        public const string ReadByName = "SELECT guid, tenantguid, name, description, isbuiltin, isprotected, active, createdutc, lastupdateutc FROM userroles WHERE tenantguid = @tenantguid AND name = @name";

        /// <summary>
        /// ReadBuiltInByName.
        /// </summary>
        public const string ReadBuiltInByName = "SELECT guid, tenantguid, name, description, isbuiltin, isprotected, active, createdutc, lastupdateutc FROM userroles WHERE tenantguid IS NULL AND name = @name";

        /// <summary>
        /// Cascade step 0 of a delete (children before parents).
        /// </summary>
        public const string Cascade0 = "DELETE FROM rolepermissionmaps WHERE tenantguid = @tenantguid AND roleguid = @guid";

        /// <summary>
        /// Cascade step 1 of a delete (children before parents).
        /// </summary>
        public const string Cascade1 = "DELETE FROM userroleassignments WHERE tenantguid = @tenantguid AND roleguid = @guid";

        /// <summary>
        /// Cascade step 2 of a delete (children before parents).
        /// </summary>
        public const string Cascade2 = "DELETE FROM userrolemaps WHERE tenantguid = @tenantguid AND roleguid = @guid";

        /// <summary>
        /// Cascade step 3 of a delete (children before parents).
        /// </summary>
        public const string Cascade3 = "DELETE FROM credentialscopeoperations WHERE tenantguid = @tenantguid AND assignmentguid IN (SELECT guid FROM credentialscopeassignments WHERE tenantguid = @tenantguid AND roleguid = @guid)";

        /// <summary>
        /// Cascade step 4 of a delete (children before parents).
        /// </summary>
        public const string Cascade4 = "DELETE FROM credentialscoperesourcetypes WHERE tenantguid = @tenantguid AND assignmentguid IN (SELECT guid FROM credentialscopeassignments WHERE tenantguid = @tenantguid AND roleguid = @guid)";

        /// <summary>
        /// Cascade step 5 of a delete (children before parents).
        /// </summary>
        public const string Cascade5 = "DELETE FROM credentialscopeassignments WHERE tenantguid = @tenantguid AND roleguid = @guid";

        /// <summary>
        /// Cascade step BuiltIn0 of a delete (children before parents).
        /// </summary>
        public const string CascadeBuiltIn0 = "DELETE FROM rolepermissionmaps WHERE tenantguid IS NULL AND roleguid = @guid";

        /// <summary>
        /// Paging clause for enumerations.
        /// </summary>
        public const string Paging = "OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY";
    }
}
