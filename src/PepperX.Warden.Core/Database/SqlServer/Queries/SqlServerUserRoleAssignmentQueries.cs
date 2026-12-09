namespace PepperX.Warden.Core.Database.SqlServer.Queries
{
    /// <summary>
    /// SQL Server SQL for <c>userroleassignments</c>. Parameters are named after columns.
    /// </summary>
    public static class SqlServerUserRoleAssignmentQueries
    {
        /// <summary>
        /// Every column, in model order.
        /// </summary>
        public const string Columns = "guid, tenantguid, userguid, roleguid, rolename, resourcescope, resourceguid, inheritstochildren, isprotected, active, createdutc, lastupdateutc";

        /// <summary>
        /// Insert.
        /// </summary>
        public const string Insert = "INSERT INTO userroleassignments (guid, tenantguid, userguid, roleguid, rolename, resourcescope, resourceguid, inheritstochildren, isprotected, active, createdutc, lastupdateutc) VALUES (@guid, @tenantguid, @userguid, @roleguid, @rolename, @resourcescope, @resourceguid, @inheritstochildren, @isprotected, @active, @createdutc, @lastupdateutc)";

        /// <summary>
        /// Update.
        /// </summary>
        public const string Update = "UPDATE userroleassignments SET userguid = @userguid, roleguid = @roleguid, rolename = @rolename, resourcescope = @resourcescope, resourceguid = @resourceguid, inheritstochildren = @inheritstochildren, isprotected = @isprotected, active = @active, lastupdateutc = @lastupdateutc WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Select.
        /// </summary>
        public const string Select = "SELECT guid, tenantguid, userguid, roleguid, rolename, resourcescope, resourceguid, inheritstochildren, isprotected, active, createdutc, lastupdateutc FROM userroleassignments WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Delete.
        /// </summary>
        public const string Delete = "DELETE FROM userroleassignments WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Paging clause for enumerations.
        /// </summary>
        public const string Paging = "OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY";
    }
}
