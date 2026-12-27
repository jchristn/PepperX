namespace PepperX.Warden.Core.Database.SqlServer.Queries
{
    /// <summary>
    /// SQL Server SQL for <c>kerberosrealms</c> and <c>kerberosprincipalmaps</c> (archive/FILE_PROTOCOLS_PLAN.md FP9). Parameters are named after columns.
    /// </summary>
    public static class SqlServerKerberosRealmQueries
    {
        /// <summary>
        /// Every realm column.
        /// </summary>
        public const string Columns = "guid, tenantguid, realm, kdcs, mappingrule, mappingdomain, keytabencrypted, keytabentries, keytabuploadedutc, active, createdutc, lastupdateutc";

        /// <summary>
        /// Insert a realm.
        /// </summary>
        public const string Insert = "INSERT INTO kerberosrealms (guid, tenantguid, realm, kdcs, mappingrule, mappingdomain, keytabencrypted, keytabentries, keytabuploadedutc, active, createdutc, lastupdateutc) VALUES (@guid, @tenantguid, @realm, @kdcs, @mappingrule, @mappingdomain, @keytabencrypted, @keytabentries, @keytabuploadedutc, @active, @createdutc, @lastupdateutc)";

        /// <summary>
        /// One realm of a tenant.
        /// </summary>
        public const string Select = "SELECT guid, tenantguid, realm, kdcs, mappingrule, mappingdomain, keytabencrypted, keytabentries, keytabuploadedutc, active, createdutc, lastupdateutc FROM kerberosrealms WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// A realm by name.
        /// </summary>
        public const string ReadByRealm = "SELECT guid, tenantguid, realm, kdcs, mappingrule, mappingdomain, keytabencrypted, keytabentries, keytabuploadedutc, active, createdutc, lastupdateutc FROM kerberosrealms WHERE realm = @realm";

        /// <summary>
        /// Active realms with a keytab.
        /// </summary>
        public const string ReadAccepting = "SELECT guid, tenantguid, realm, kdcs, mappingrule, mappingdomain, keytabencrypted, keytabentries, keytabuploadedutc, active, createdutc, lastupdateutc FROM kerberosrealms WHERE active = @active AND keytabencrypted IS NOT NULL";

        /// <summary>
        /// Replace a realm's fields.
        /// </summary>
        public const string Update = "UPDATE kerberosrealms SET realm = @realm, kdcs = @kdcs, mappingrule = @mappingrule, mappingdomain = @mappingdomain, keytabencrypted = @keytabencrypted, keytabentries = @keytabentries, keytabuploadedutc = @keytabuploadedutc, active = @active, lastupdateutc = @lastupdateutc WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Delete a realm.
        /// </summary>
        public const string Delete = "DELETE FROM kerberosrealms WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Delete a realm's mappings.
        /// </summary>
        public const string DeleteMaps = "DELETE FROM kerberosprincipalmaps WHERE tenantguid = @tenantguid AND realmguid = @guid";

        /// <summary>
        /// Every mapping column.
        /// </summary>
        public const string MapColumns = "guid, tenantguid, realmguid, principal, userguid, createdutc, lastupdateutc";

        /// <summary>
        /// Insert a mapping.
        /// </summary>
        public const string MapInsert = "INSERT INTO kerberosprincipalmaps (guid, tenantguid, realmguid, principal, userguid, createdutc, lastupdateutc) VALUES (@guid, @tenantguid, @realmguid, @principal, @userguid, @createdutc, @lastupdateutc)";

        /// <summary>
        /// One mapping of a tenant.
        /// </summary>
        public const string MapSelect = "SELECT guid, tenantguid, realmguid, principal, userguid, createdutc, lastupdateutc FROM kerberosprincipalmaps WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// The mapping of a principal in a realm.
        /// </summary>
        public const string MapByPrincipal = "SELECT guid, tenantguid, realmguid, principal, userguid, createdutc, lastupdateutc FROM kerberosprincipalmaps WHERE realmguid = @realmguid AND principal = @principal";

        /// <summary>
        /// Delete a mapping.
        /// </summary>
        public const string MapDelete = "DELETE FROM kerberosprincipalmaps WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Paging clause for enumerations.
        /// </summary>
        public const string Paging = "OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY";
    }
}
