namespace PepperX.Warden.Core.Database.SqlServer.Queries
{
    /// <summary>
    /// SQL Server SQL for <c>users</c>. Parameters are named after columns.
    /// </summary>
    public static class SqlServerUserQueries
    {
        /// <summary>
        /// Every column, in model order.
        /// </summary>
        public const string Columns = "guid, tenantguid, firstname, lastname, email, passwordsha256, passwordsalt, passwordalgorithm, isadmin, istenantadmin, isprotected, active, createdutc, lastupdateutc, posixuid, posixgid, smbpasswordencrypted, smbpasswordsetutc";

        /// <summary>
        /// Insert.
        /// </summary>
        public const string Insert = "INSERT INTO users (guid, tenantguid, firstname, lastname, email, passwordsha256, passwordsalt, passwordalgorithm, isadmin, istenantadmin, isprotected, active, createdutc, lastupdateutc, posixuid, posixgid, smbpasswordencrypted, smbpasswordsetutc) VALUES (@guid, @tenantguid, @firstname, @lastname, @email, @passwordsha256, @passwordsalt, @passwordalgorithm, @isadmin, @istenantadmin, @isprotected, @active, @createdutc, @lastupdateutc, @posixuid, @posixgid, @smbpasswordencrypted, @smbpasswordsetutc)";

        /// <summary>
        /// Update.
        /// </summary>
        public const string Update = "UPDATE users SET firstname = @firstname, lastname = @lastname, email = @email, passwordsha256 = @passwordsha256, passwordsalt = @passwordsalt, passwordalgorithm = @passwordalgorithm, isadmin = @isadmin, istenantadmin = @istenantadmin, isprotected = @isprotected, active = @active, lastupdateutc = @lastupdateutc, posixuid = @posixuid, posixgid = @posixgid, smbpasswordencrypted = @smbpasswordencrypted, smbpasswordsetutc = @smbpasswordsetutc WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Select.
        /// </summary>
        public const string Select = "SELECT guid, tenantguid, firstname, lastname, email, passwordsha256, passwordsalt, passwordalgorithm, isadmin, istenantadmin, isprotected, active, createdutc, lastupdateutc, posixuid, posixgid, smbpasswordencrypted, smbpasswordsetutc FROM users WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Delete.
        /// </summary>
        public const string Delete = "DELETE FROM users WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Select by ID alone, for a sign-in that names no tenant.
        /// </summary>
        public const string SelectById = "SELECT guid, tenantguid, firstname, lastname, email, passwordsha256, passwordsalt, passwordalgorithm, isadmin, istenantadmin, isprotected, active, createdutc, lastupdateutc, posixuid, posixgid, smbpasswordencrypted, smbpasswordsetutc FROM users WHERE guid = @guid";

        /// <summary>
        /// ReadByEmail.
        /// </summary>
        public const string ReadByEmail = "SELECT guid, tenantguid, firstname, lastname, email, passwordsha256, passwordsalt, passwordalgorithm, isadmin, istenantadmin, isprotected, active, createdutc, lastupdateutc, posixuid, posixgid, smbpasswordencrypted, smbpasswordsetutc FROM users WHERE tenantguid = @tenantguid AND email = @email";

        /// <summary>
        /// Cascade step 0 of a delete (children before parents).
        /// </summary>
        public const string Cascade0 = "DELETE FROM credentialscopeoperations WHERE tenantguid = @tenantguid AND assignmentguid IN (SELECT guid FROM credentialscopeassignments WHERE tenantguid = @tenantguid AND credentialguid IN (SELECT guid FROM credentials WHERE tenantguid = @tenantguid AND userguid = @guid))";

        /// <summary>
        /// Cascade step 1 of a delete (children before parents).
        /// </summary>
        public const string Cascade1 = "DELETE FROM credentialscoperesourcetypes WHERE tenantguid = @tenantguid AND assignmentguid IN (SELECT guid FROM credentialscopeassignments WHERE tenantguid = @tenantguid AND credentialguid IN (SELECT guid FROM credentials WHERE tenantguid = @tenantguid AND userguid = @guid))";

        /// <summary>
        /// Cascade step 2 of a delete (children before parents).
        /// </summary>
        public const string Cascade2 = "DELETE FROM credentialscopeassignments WHERE tenantguid = @tenantguid AND credentialguid IN (SELECT guid FROM credentials WHERE tenantguid = @tenantguid AND userguid = @guid)";

        /// <summary>
        /// Cascade step 3 of a delete (children before parents).
        /// </summary>
        public const string Cascade3 = "DELETE FROM authsessions WHERE tenantguid = @tenantguid AND credentialguid IN (SELECT guid FROM credentials WHERE tenantguid = @tenantguid AND userguid = @guid)";

        /// <summary>
        /// Cascade step 4 of a delete (children before parents).
        /// </summary>
        public const string Cascade4 = "DELETE FROM credentials WHERE tenantguid = @tenantguid AND userguid = @guid";

        /// <summary>
        /// Cascade step 5 of a delete (children before parents).
        /// </summary>
        public const string Cascade5 = "DELETE FROM userroleassignments WHERE tenantguid = @tenantguid AND userguid = @guid";

        /// <summary>
        /// Cascade step 6 of a delete (children before parents).
        /// </summary>
        public const string Cascade6 = "DELETE FROM userrolemaps WHERE tenantguid = @tenantguid AND userguid = @guid";

        /// <summary>
        /// Cascade step 7 of a delete (children before parents).
        /// </summary>
        public const string Cascade7 = "DELETE FROM authsessions WHERE tenantguid = @tenantguid AND userguid = @guid";

        /// <summary>
        /// Cascade step 8 of a delete: client certificates of the user's credentials.
        /// </summary>
        public const string Cascade8 = "DELETE FROM clientcertificates WHERE tenantguid = @tenantguid AND userguid = @guid";

        /// <summary>
        /// Cascade step 9 of a delete: Kerberos principals mapped to the user.
        /// </summary>
        public const string Cascade9 = "DELETE FROM kerberosprincipalmaps WHERE tenantguid = @tenantguid AND userguid = @guid";

        /// <summary>
        /// Paging clause for enumerations.
        /// </summary>
        public const string Paging = "OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY";
    }
}
