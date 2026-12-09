namespace PepperX.Warden.Core.Database.SqlServer.Queries
{
    /// <summary>
    /// SQL Server SQL for <c>accounts</c>. Parameters are named after columns.
    /// </summary>
    public static class SqlServerAccountQueries
    {
        /// <summary>
        /// Every column, in model order.
        /// </summary>
        public const string Columns = "guid, name, isprotected, active, createdutc, lastupdateutc";

        /// <summary>
        /// Insert.
        /// </summary>
        public const string Insert = "INSERT INTO accounts (guid, name, isprotected, active, createdutc, lastupdateutc) VALUES (@guid, @name, @isprotected, @active, @createdutc, @lastupdateutc)";

        /// <summary>
        /// Update.
        /// </summary>
        public const string Update = "UPDATE accounts SET name = @name, isprotected = @isprotected, active = @active, lastupdateutc = @lastupdateutc WHERE guid = @guid";

        /// <summary>
        /// Select.
        /// </summary>
        public const string Select = "SELECT guid, name, isprotected, active, createdutc, lastupdateutc FROM accounts WHERE guid = @guid";

        /// <summary>
        /// Delete.
        /// </summary>
        public const string Delete = "DELETE FROM accounts WHERE guid = @guid";

        /// <summary>
        /// Cascade step 0 of a delete (children before parents).
        /// </summary>
        public const string Cascade0 = "DELETE FROM credentialscopeoperations WHERE tenantguid IN (SELECT guid FROM tenants WHERE accountguid = @guid)";

        /// <summary>
        /// Cascade step 1 of a delete (children before parents).
        /// </summary>
        public const string Cascade1 = "DELETE FROM credentialscoperesourcetypes WHERE tenantguid IN (SELECT guid FROM tenants WHERE accountguid = @guid)";

        /// <summary>
        /// Cascade step 2 of a delete (children before parents).
        /// </summary>
        public const string Cascade2 = "DELETE FROM credentialscopeassignments WHERE tenantguid IN (SELECT guid FROM tenants WHERE accountguid = @guid)";

        /// <summary>
        /// Cascade step 3 of a delete (children before parents).
        /// </summary>
        public const string Cascade3 = "DELETE FROM rolepermissionmaps WHERE tenantguid IN (SELECT guid FROM tenants WHERE accountguid = @guid)";

        /// <summary>
        /// Cascade step 4 of a delete (children before parents).
        /// </summary>
        public const string Cascade4 = "DELETE FROM permissionresourcetypes WHERE tenantguid IN (SELECT guid FROM tenants WHERE accountguid = @guid)";

        /// <summary>
        /// Cascade step 5 of a delete (children before parents).
        /// </summary>
        public const string Cascade5 = "DELETE FROM permissionoperationtypes WHERE tenantguid IN (SELECT guid FROM tenants WHERE accountguid = @guid)";

        /// <summary>
        /// Cascade step 6 of a delete (children before parents).
        /// </summary>
        public const string Cascade6 = "DELETE FROM permissions WHERE tenantguid IN (SELECT guid FROM tenants WHERE accountguid = @guid)";

        /// <summary>
        /// Cascade step 7 of a delete (children before parents).
        /// </summary>
        public const string Cascade7 = "DELETE FROM userroleassignments WHERE tenantguid IN (SELECT guid FROM tenants WHERE accountguid = @guid)";

        /// <summary>
        /// Cascade step 8 of a delete (children before parents).
        /// </summary>
        public const string Cascade8 = "DELETE FROM userrolemaps WHERE tenantguid IN (SELECT guid FROM tenants WHERE accountguid = @guid)";

        /// <summary>
        /// Cascade step 9 of a delete (children before parents).
        /// </summary>
        public const string Cascade9 = "DELETE FROM authsessions WHERE tenantguid IN (SELECT guid FROM tenants WHERE accountguid = @guid)";

        /// <summary>
        /// Cascade step 10 of a delete (children before parents).
        /// </summary>
        public const string Cascade10 = "DELETE FROM credentials WHERE tenantguid IN (SELECT guid FROM tenants WHERE accountguid = @guid)";

        /// <summary>
        /// Cascade step 11 of a delete (children before parents).
        /// </summary>
        public const string Cascade11 = "DELETE FROM userroles WHERE tenantguid IN (SELECT guid FROM tenants WHERE accountguid = @guid)";

        /// <summary>
        /// Cascade step 12 of a delete (children before parents).
        /// </summary>
        public const string Cascade12 = "DELETE FROM users WHERE tenantguid IN (SELECT guid FROM tenants WHERE accountguid = @guid)";

        /// <summary>
        /// Cascade step 13 of a delete (children before parents).
        /// </summary>
        public const string Cascade13 = "DELETE FROM authsessions WHERE accountguid = @guid";

        /// <summary>
        /// Cascade step 14 of a delete (children before parents).
        /// </summary>
        public const string Cascade14 = "DELETE FROM authsessions WHERE administratorguid IN (SELECT guid FROM admins WHERE accountguid = @guid)";

        /// <summary>
        /// Cascade step 15 of a delete (children before parents).
        /// </summary>
        public const string Cascade15 = "DELETE FROM admins WHERE accountguid = @guid";

        /// <summary>
        /// Cascade step 16 of a delete (children before parents).
        /// </summary>
        public const string Cascade16 = "DELETE FROM tenants WHERE accountguid = @guid";

        /// <summary>
        /// Paging clause for enumerations.
        /// </summary>
        public const string Paging = "OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY";
    }
}
