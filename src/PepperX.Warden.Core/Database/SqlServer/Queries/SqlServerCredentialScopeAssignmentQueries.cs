namespace PepperX.Warden.Core.Database.SqlServer.Queries
{
    /// <summary>
    /// SQL Server SQL for <c>credentialscopeassignments</c>. Parameters are named after columns.
    /// </summary>
    public static class SqlServerCredentialScopeAssignmentQueries
    {
        /// <summary>
        /// Every column, in model order.
        /// </summary>
        public const string Columns = "guid, tenantguid, credentialguid, roleguid, rolename, resourcescope, resourceguid, isprotected, active, createdutc, lastupdateutc";

        /// <summary>
        /// Insert.
        /// </summary>
        public const string Insert = "INSERT INTO credentialscopeassignments (guid, tenantguid, credentialguid, roleguid, rolename, resourcescope, resourceguid, isprotected, active, createdutc, lastupdateutc) VALUES (@guid, @tenantguid, @credentialguid, @roleguid, @rolename, @resourcescope, @resourceguid, @isprotected, @active, @createdutc, @lastupdateutc)";

        /// <summary>
        /// Update.
        /// </summary>
        public const string Update = "UPDATE credentialscopeassignments SET credentialguid = @credentialguid, roleguid = @roleguid, rolename = @rolename, resourcescope = @resourcescope, resourceguid = @resourceguid, isprotected = @isprotected, active = @active, lastupdateutc = @lastupdateutc WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Select.
        /// </summary>
        public const string Select = "SELECT guid, tenantguid, credentialguid, roleguid, rolename, resourcescope, resourceguid, isprotected, active, createdutc, lastupdateutc FROM credentialscopeassignments WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Delete.
        /// </summary>
        public const string Delete = "DELETE FROM credentialscopeassignments WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// InsertOperationTypes.
        /// </summary>
        public const string InsertOperationTypes = "INSERT INTO credentialscopeoperations (guid, tenantguid, assignmentguid, operationtype, active, createdutc, lastupdateutc) VALUES (@guid, @tenantguid, @parent, @value, @active, @now, @now)";

        /// <summary>
        /// DeleteOperationTypes.
        /// </summary>
        public const string DeleteOperationTypes = "DELETE FROM credentialscopeoperations WHERE assignmentguid = @guid";

        /// <summary>
        /// Children of several parents; <c>{0}</c> is the parameter list.
        /// </summary>
        public const string SelectOperationTypes = "SELECT assignmentguid AS parent, operationtype AS value FROM credentialscopeoperations WHERE assignmentguid IN ({0}) ORDER BY id";

        /// <summary>
        /// InsertResourceTypes.
        /// </summary>
        public const string InsertResourceTypes = "INSERT INTO credentialscoperesourcetypes (guid, tenantguid, assignmentguid, resourcetype, active, createdutc, lastupdateutc) VALUES (@guid, @tenantguid, @parent, @value, @active, @now, @now)";

        /// <summary>
        /// DeleteResourceTypes.
        /// </summary>
        public const string DeleteResourceTypes = "DELETE FROM credentialscoperesourcetypes WHERE assignmentguid = @guid";

        /// <summary>
        /// Children of several parents; <c>{0}</c> is the parameter list.
        /// </summary>
        public const string SelectResourceTypes = "SELECT assignmentguid AS parent, resourcetype AS value FROM credentialscoperesourcetypes WHERE assignmentguid IN ({0}) ORDER BY id";

        /// <summary>
        /// Paging clause for enumerations.
        /// </summary>
        public const string Paging = "OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY";
    }
}
