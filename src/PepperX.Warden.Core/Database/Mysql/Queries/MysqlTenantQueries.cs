namespace PepperX.Warden.Core.Database.Mysql.Queries
{
    /// <summary>
    /// MySQL SQL for <c>tenants</c>. Parameters are named after columns.
    /// </summary>
    public static class MysqlTenantQueries
    {
        /// <summary>
        /// Every column, in model order.
        /// </summary>
        public const string Columns = "guid, accountguid, parentguid, name, region, s3basedomain, restbasedomain, isprotected, active, createdutc, lastupdateutc";

        /// <summary>
        /// Insert.
        /// </summary>
        public const string Insert = "INSERT INTO tenants (guid, accountguid, parentguid, name, region, s3basedomain, restbasedomain, isprotected, active, createdutc, lastupdateutc) VALUES (@guid, @accountguid, @parentguid, @name, @region, @s3basedomain, @restbasedomain, @isprotected, @active, @createdutc, @lastupdateutc)";

        /// <summary>
        /// Update.
        /// </summary>
        public const string Update = "UPDATE tenants SET accountguid = @accountguid, parentguid = @parentguid, name = @name, region = @region, s3basedomain = @s3basedomain, restbasedomain = @restbasedomain, isprotected = @isprotected, active = @active, lastupdateutc = @lastupdateutc WHERE guid = @guid";

        /// <summary>
        /// Select.
        /// </summary>
        public const string Select = "SELECT guid, accountguid, parentguid, name, region, s3basedomain, restbasedomain, isprotected, active, createdutc, lastupdateutc FROM tenants WHERE guid = @guid";

        /// <summary>
        /// Delete.
        /// </summary>
        public const string Delete = "DELETE FROM tenants WHERE guid = @guid";

        /// <summary>
        /// ReadByDomain.
        /// </summary>
        public const string ReadByDomain = "SELECT guid, accountguid, parentguid, name, region, s3basedomain, restbasedomain, isprotected, active, createdutc, lastupdateutc FROM tenants WHERE (restbasedomain = @host OR s3basedomain = @host)";

        /// <summary>
        /// Every tenant whose name equals <c>@name</c> ignoring case (UT-11).
        /// </summary>
        public const string ReadByName = "SELECT guid, accountguid, parentguid, name, region, s3basedomain, restbasedomain, isprotected, active, createdutc, lastupdateutc FROM tenants WHERE LOWER(name) = LOWER(@name) ORDER BY createdutc, id";

        /// <summary>
        /// Every tenant whose name, ignoring case, is shared with another tenant (UT-11), in name order.
        /// Grouped in a derived table: MySQL rewrites IN over a GROUP BY into a form only_full_group_by refuses.
        /// </summary>
        public const string ReadDuplicateNames = "SELECT guid, accountguid, parentguid, name, region, s3basedomain, restbasedomain, isprotected, active, createdutc, lastupdateutc FROM tenants WHERE LOWER(name) IN (SELECT d.lowername FROM (SELECT LOWER(name) AS lowername, COUNT(*) AS total FROM tenants GROUP BY LOWER(name)) d WHERE d.total > 1) ORDER BY LOWER(name), createdutc, id";

        /// <summary>
        /// Cascade step 0 of a delete (children before parents).
        /// </summary>
        public const string Cascade0 = "DELETE FROM credentialscopeoperations WHERE tenantguid = @guid";

        /// <summary>
        /// Cascade step 1 of a delete (children before parents).
        /// </summary>
        public const string Cascade1 = "DELETE FROM credentialscoperesourcetypes WHERE tenantguid = @guid";

        /// <summary>
        /// Cascade step 2 of a delete (children before parents).
        /// </summary>
        public const string Cascade2 = "DELETE FROM credentialscopeassignments WHERE tenantguid = @guid";

        /// <summary>
        /// Cascade step 3 of a delete (children before parents).
        /// </summary>
        public const string Cascade3 = "DELETE FROM rolepermissionmaps WHERE tenantguid = @guid";

        /// <summary>
        /// Cascade step 4 of a delete (children before parents).
        /// </summary>
        public const string Cascade4 = "DELETE FROM permissionresourcetypes WHERE tenantguid = @guid";

        /// <summary>
        /// Cascade step 5 of a delete (children before parents).
        /// </summary>
        public const string Cascade5 = "DELETE FROM permissionoperationtypes WHERE tenantguid = @guid";

        /// <summary>
        /// Cascade step 6 of a delete (children before parents).
        /// </summary>
        public const string Cascade6 = "DELETE FROM permissions WHERE tenantguid = @guid";

        /// <summary>
        /// Cascade step 7 of a delete (children before parents).
        /// </summary>
        public const string Cascade7 = "DELETE FROM userroleassignments WHERE tenantguid = @guid";

        /// <summary>
        /// Cascade step 8 of a delete (children before parents).
        /// </summary>
        public const string Cascade8 = "DELETE FROM userrolemaps WHERE tenantguid = @guid";

        /// <summary>
        /// Cascade step 9 of a delete (children before parents).
        /// </summary>
        public const string Cascade9 = "DELETE FROM authsessions WHERE tenantguid = @guid";

        /// <summary>
        /// Cascade step 10 of a delete (children before parents).
        /// </summary>
        public const string Cascade10 = "DELETE FROM credentials WHERE tenantguid = @guid";

        /// <summary>
        /// Cascade step 11 of a delete (children before parents).
        /// </summary>
        public const string Cascade11 = "DELETE FROM userroles WHERE tenantguid = @guid";

        /// <summary>
        /// Cascade step 12 of a delete (children before parents).
        /// </summary>
        public const string Cascade12 = "DELETE FROM users WHERE tenantguid = @guid";

        /// <summary>
        /// Cascade step 13 of a delete: clientcertificates (FP9).
        /// </summary>
        public const string Cascade13 = "DELETE FROM clientcertificates WHERE tenantguid = @guid";

        /// <summary>
        /// Cascade step 14 of a delete: kerberosprincipalmaps (FP9).
        /// </summary>
        public const string Cascade14 = "DELETE FROM kerberosprincipalmaps WHERE tenantguid = @guid";

        /// <summary>
        /// Cascade step 15 of a delete: kerberosrealms (FP9).
        /// </summary>
        public const string Cascade15 = "DELETE FROM kerberosrealms WHERE tenantguid = @guid";

        /// <summary>
        /// Cascade step 16 of a delete: tenantfileprotocols (FP9).
        /// </summary>
        public const string Cascade16 = "DELETE FROM tenantfileprotocols WHERE tenantguid = @guid";

        /// <summary>
        /// Cascade step 17 of a delete: posixidcounters (FP9).
        /// </summary>
        public const string Cascade17 = "DELETE FROM posixidcounters WHERE tenantguid = @guid";

        /// <summary>
        /// Purge step 0 (tables outside the identity cascade): RESP index mappings.
        /// </summary>
        public const string Purge0 = "DELETE FROM containerrespindexes WHERE tenantguid = @guid";

        /// <summary>
        /// Purge step 1: backup ownership.
        /// </summary>
        public const string Purge1 = "DELETE FROM backupownership WHERE tenantguid = @guid";

        /// <summary>
        /// Purge step 2: MCP sessions.
        /// </summary>
        public const string Purge2 = "DELETE FROM mcpsessions WHERE tenantguid = @guid";

        /// <summary>
        /// Purge step 3: signed-request nonces.
        /// </summary>
        public const string Purge3 = "DELETE FROM requestnonces WHERE tenantguid = @guid";

        /// <summary>
        /// Purge step 4: protection policies published to the tenant.
        /// </summary>
        public const string Purge4 = "DELETE FROM protectionpolicypublications WHERE tenantguid = @guid";

        /// <summary>
        /// Purge step 5: snapshot ownership.
        /// </summary>
        public const string Purge5 = "DELETE FROM snapshotownership WHERE tenantguid = @guid";

        /// <summary>
        /// Paging clause for enumerations.
        /// </summary>
        public const string Paging = "LIMIT @take OFFSET @skip";
    }
}
