namespace PepperX.Warden.Core.Database.SqlServer.Queries
{
    /// <summary>
    /// SQL Server SQL for <c>credentials</c>. Parameters are named after columns.
    /// </summary>
    public static class SqlServerCredentialQueries
    {
        /// <summary>
        /// Every column, in model order.
        /// </summary>
        public const string Columns = "guid, tenantguid, userguid, name, accesskey, secretkeyencrypted, secretkeylast4, authmode, lastusedutc, expiresutc, isprotected, active, createdutc, lastupdateutc, posixuid, posixgid";

        /// <summary>
        /// Insert.
        /// </summary>
        public const string Insert = "INSERT INTO credentials (guid, tenantguid, userguid, name, accesskey, secretkeyencrypted, secretkeylast4, authmode, lastusedutc, expiresutc, isprotected, active, createdutc, lastupdateutc, posixuid, posixgid) VALUES (@guid, @tenantguid, @userguid, @name, @accesskey, @secretkeyencrypted, @secretkeylast4, @authmode, @lastusedutc, @expiresutc, @isprotected, @active, @createdutc, @lastupdateutc, @posixuid, @posixgid)";

        /// <summary>
        /// Update.
        /// </summary>
        public const string Update = "UPDATE credentials SET userguid = @userguid, name = @name, accesskey = @accesskey, secretkeyencrypted = @secretkeyencrypted, secretkeylast4 = @secretkeylast4, authmode = @authmode, lastusedutc = @lastusedutc, expiresutc = @expiresutc, isprotected = @isprotected, active = @active, lastupdateutc = @lastupdateutc, posixuid = @posixuid, posixgid = @posixgid WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Select.
        /// </summary>
        public const string Select = "SELECT guid, tenantguid, userguid, name, accesskey, secretkeyencrypted, secretkeylast4, authmode, lastusedutc, expiresutc, isprotected, active, createdutc, lastupdateutc, posixuid, posixgid FROM credentials WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Delete.
        /// </summary>
        public const string Delete = "DELETE FROM credentials WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// ReadByAccessKey.
        /// </summary>
        public const string ReadByAccessKey = "SELECT guid, tenantguid, userguid, name, accesskey, secretkeyencrypted, secretkeylast4, authmode, lastusedutc, expiresutc, isprotected, active, createdutc, lastupdateutc, posixuid, posixgid FROM credentials WHERE accesskey = @accesskey";

        /// <summary>
        /// Touch.
        /// </summary>
        public const string Touch = "UPDATE credentials SET lastusedutc = @lastusedutc WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Cascade step 0 of a delete (children before parents).
        /// </summary>
        public const string Cascade0 = "DELETE FROM credentialscopeoperations WHERE tenantguid = @tenantguid AND assignmentguid IN (SELECT guid FROM credentialscopeassignments WHERE tenantguid = @tenantguid AND credentialguid = @guid)";

        /// <summary>
        /// Cascade step 1 of a delete (children before parents).
        /// </summary>
        public const string Cascade1 = "DELETE FROM credentialscoperesourcetypes WHERE tenantguid = @tenantguid AND assignmentguid IN (SELECT guid FROM credentialscopeassignments WHERE tenantguid = @tenantguid AND credentialguid = @guid)";

        /// <summary>
        /// Cascade step 2 of a delete (children before parents).
        /// </summary>
        public const string Cascade2 = "DELETE FROM credentialscopeassignments WHERE tenantguid = @tenantguid AND credentialguid = @guid";

        /// <summary>
        /// Cascade step 3 of a delete (children before parents).
        /// </summary>
        public const string Cascade3 = "DELETE FROM authsessions WHERE tenantguid = @tenantguid AND credentialguid = @guid";

        /// <summary>
        /// Cascade step 4 of a delete: the credential's client certificates.
        /// </summary>
        public const string Cascade4 = "DELETE FROM clientcertificates WHERE tenantguid = @tenantguid AND credentialguid = @guid";

        /// <summary>
        /// Paging clause for enumerations.
        /// </summary>
        public const string Paging = "OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY";
    }
}
