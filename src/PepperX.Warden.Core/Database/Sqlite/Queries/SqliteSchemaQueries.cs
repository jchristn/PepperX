namespace PepperX.Warden.Core.Database.Sqlite.Queries
{
    using System.Collections.Generic;

    /// <summary>
    /// Sqlite schema for Warden: the <c>schema_migrations</c> table and every migration, as handwritten SQL.
    /// Tables and columns follow <c>AUTHENTICATION.md</c> (Database Schema Summary) and <c>archive/WARDEN_PLAN.md</c> W2.4.
    /// </summary>
    public static class SqliteSchemaQueries
    {
        /// <summary>
        /// Creates <c>schema_migrations</c> when it does not exist.
        /// </summary>
        public const string CreateMigrationsTable = "CREATE TABLE IF NOT EXISTS schema_migrations (version INTEGER NOT NULL PRIMARY KEY, description TEXT NOT NULL, appliedutc TEXT NOT NULL)";

        /// <summary>
        /// Every migration, in ascending version order.
        /// </summary>
        /// <returns>The migrations. Never null.</returns>
        public static List<SchemaMigration> Migrations()
        {
            return new List<SchemaMigration>
            {
                new SchemaMigration(1, "Initial schema: identity, RBAC, audit, request history, containers, sessions, leases", Version1()),
                new SchemaMigration(2, "Audit details: the source of loaded function libraries", Version2()),
                new SchemaMigration(3, "Protection policies published to tenants", Version3()),
                new SchemaMigration(4, "Snapshot ownership, and backup ownership with the container's names (S10)", Version4()),
                new SchemaMigration(5, "File protocols through Warden: tenant file-protocol settings, client certificates, Kerberos realms and principal maps, POSIX ids (FP9)", Version5()),
                new SchemaMigration(6, "SMB through Warden: tenant SMB settings and SMB passwords of users (FP10)", Version6()),
                new SchemaMigration(7, "Names of Warden's NFS servers on the nodes, with their secrets (FP9.8)", Version7()),
                new SchemaMigration(8, "Whether NFS and SMB clients may use a container (FP29.2)", Version8())
            };
        }

        private static List<string> Version8()
        {
            return new List<string>
            {
                "ALTER TABLE containers ADD COLUMN filenfs INTEGER NOT NULL DEFAULT 1",
                "ALTER TABLE containers ADD COLUMN filesmb INTEGER NOT NULL DEFAULT 1",
                "ALTER TABLE containers ADD COLUMN filereadonly INTEGER NOT NULL DEFAULT 0"
            };
        }

        private static List<string> Version7()
        {
            return new List<string>
            {
                "CREATE TABLE IF NOT EXISTS fileinstances (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guid TEXT NOT NULL,\n    hostkey TEXT NULL,\n    secretencrypted TEXT NOT NULL,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_fileinstances_guid ON fileinstances (guid)"
            };
        }

        private static List<string> Version6()
        {
            return new List<string>
            {
                "ALTER TABLE tenantfileprotocols ADD COLUMN smbenabled INTEGER NOT NULL DEFAULT 0",
                "ALTER TABLE tenantfileprotocols ADD COLUMN smbaccesskey INTEGER NOT NULL DEFAULT 0",
                "ALTER TABLE tenantfileprotocols ADD COLUMN smbpassword INTEGER NOT NULL DEFAULT 0",
                "ALTER TABLE tenantfileprotocols ADD COLUMN smbkerberos INTEGER NOT NULL DEFAULT 0",
                "ALTER TABLE tenantfileprotocols ADD COLUMN smbencryption TEXT NOT NULL DEFAULT 'Preferred'",
                "ALTER TABLE users ADD COLUMN smbpasswordencrypted TEXT NULL",
                "ALTER TABLE users ADD COLUMN smbpasswordsetutc TEXT NULL"
            };
        }

        private static List<string> Version5()
        {
            return new List<string>
            {
                "CREATE TABLE IF NOT EXISTS tenantfileprotocols (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    tenantguid TEXT NOT NULL,\n    nfsenabled INTEGER NOT NULL DEFAULT 0,\n    nfstls TEXT NOT NULL,\n    nfskerberos TEXT NOT NULL,\n    nfskerberosminimum TEXT NOT NULL,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_tenantfileprotocols_tenant ON tenantfileprotocols (tenantguid)",
                "CREATE TABLE IF NOT EXISTS posixidcounters (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    tenantguid TEXT NOT NULL,\n    nextid INTEGER NOT NULL,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_posixidcounters_tenant ON posixidcounters (tenantguid)",
                "CREATE TABLE IF NOT EXISTS clientcertificates (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guid TEXT NOT NULL,\n    tenantguid TEXT NOT NULL,\n    credentialguid TEXT NOT NULL,\n    userguid TEXT NOT NULL,\n    name TEXT NOT NULL,\n    thumbprint TEXT NOT NULL,\n    subject TEXT NULL,\n    issuer TEXT NULL,\n    serialnumber TEXT NULL,\n    notbeforeutc TEXT NOT NULL,\n    notafterutc TEXT NOT NULL,\n    certificatepem TEXT NULL,\n    active INTEGER NOT NULL DEFAULT 1,\n    lastusedutc TEXT NULL,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_clientcertificates_guid ON clientcertificates (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_clientcertificates_thumbprint ON clientcertificates (thumbprint)",
                "CREATE INDEX IF NOT EXISTS ix_clientcertificates_tenant_created ON clientcertificates (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_clientcertificates_credential ON clientcertificates (tenantguid, credentialguid, createdutc, id)",
                "CREATE TABLE IF NOT EXISTS kerberosrealms (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guid TEXT NOT NULL,\n    tenantguid TEXT NOT NULL,\n    realm TEXT NOT NULL,\n    kdcs TEXT NULL,\n    mappingrule TEXT NOT NULL,\n    mappingdomain TEXT NULL,\n    keytabencrypted TEXT NULL,\n    keytabentries TEXT NULL,\n    keytabuploadedutc TEXT NULL,\n    active INTEGER NOT NULL DEFAULT 1,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_kerberosrealms_guid ON kerberosrealms (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_kerberosrealms_realm ON kerberosrealms (realm)",
                "CREATE INDEX IF NOT EXISTS ix_kerberosrealms_tenant_created ON kerberosrealms (tenantguid, createdutc, id)",
                "CREATE TABLE IF NOT EXISTS kerberosprincipalmaps (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guid TEXT NOT NULL,\n    tenantguid TEXT NOT NULL,\n    realmguid TEXT NOT NULL,\n    principal TEXT NOT NULL,\n    userguid TEXT NOT NULL,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_kerberosprincipalmaps_guid ON kerberosprincipalmaps (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_kerberosprincipalmaps_principal ON kerberosprincipalmaps (realmguid, principal)",
                "CREATE INDEX IF NOT EXISTS ix_kerberosprincipalmaps_realm_created ON kerberosprincipalmaps (tenantguid, realmguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_kerberosprincipalmaps_user ON kerberosprincipalmaps (tenantguid, userguid)",
                "ALTER TABLE users ADD COLUMN posixuid INTEGER NULL",
                "ALTER TABLE users ADD COLUMN posixgid INTEGER NULL",
                "CREATE INDEX IF NOT EXISTS ix_users_tenant_posixuid ON users (tenantguid, posixuid)",
                "ALTER TABLE credentials ADD COLUMN posixuid INTEGER NULL",
                "ALTER TABLE credentials ADD COLUMN posixgid INTEGER NULL",
                "CREATE INDEX IF NOT EXISTS ix_credentials_tenant_posixuid ON credentials (tenantguid, posixuid)"
            };
        }

        private static List<string> Version4()
        {
            // backupownership was created by version 1 and never written, so it is replaced rather than altered.
            return new List<string>
            {
                "DROP TABLE IF EXISTS backupownership",
                "CREATE TABLE IF NOT EXISTS backupownership (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guid TEXT NOT NULL,\n    backupid TEXT NOT NULL,\n    tenantguid TEXT NOT NULL,\n    containerguid TEXT NULL,\n    containername TEXT NULL,\n    backendname TEXT NULL,\n    active INTEGER NOT NULL DEFAULT 1,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_backupownership_guid ON backupownership (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_backupownership_backup ON backupownership (backupid)",
                "CREATE INDEX IF NOT EXISTS ix_backupownership_tenant_created ON backupownership (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_backupownership_tenant_container ON backupownership (tenantguid, containername)",
                "CREATE TABLE IF NOT EXISTS snapshotownership (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guid TEXT NOT NULL,\n    snapshotid TEXT NOT NULL,\n    tenantguid TEXT NOT NULL,\n    containerguid TEXT NULL,\n    containername TEXT NULL,\n    backendname TEXT NULL,\n    active INTEGER NOT NULL DEFAULT 1,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_snapshotownership_guid ON snapshotownership (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_snapshotownership_snapshot ON snapshotownership (snapshotid)",
                "CREATE INDEX IF NOT EXISTS ix_snapshotownership_tenant_created ON snapshotownership (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_snapshotownership_tenant_container ON snapshotownership (tenantguid, containername)"
            };
        }

        private static List<string> Version3()
        {
            return new List<string>
            {
                "CREATE TABLE IF NOT EXISTS protectionpolicypublications (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guid TEXT NOT NULL,\n    policyguid TEXT NOT NULL,\n    tenantguid TEXT NOT NULL,\n    active INTEGER NOT NULL DEFAULT 1,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_ppp_guid ON protectionpolicypublications (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_ppp_policy_tenant ON protectionpolicypublications (policyguid, tenantguid)",
                "CREATE INDEX IF NOT EXISTS ix_ppp_tenant ON protectionpolicypublications (tenantguid, policyguid)"
            };
        }

        private static List<string> Version2()
        {
            return new List<string>
            {
                "ALTER TABLE auditrecords ADD COLUMN details TEXT NULL"
            };
        }

        private static List<string> Version1()
        {
            return new List<string>
            {
                "CREATE TABLE IF NOT EXISTS accounts (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guid TEXT NOT NULL,\n    name TEXT NOT NULL,\n    isprotected INTEGER NOT NULL DEFAULT 0,\n    active INTEGER NOT NULL DEFAULT 1,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_accounts_guid ON accounts (guid)",
                "CREATE INDEX IF NOT EXISTS ix_accounts_created ON accounts (createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_accounts_name ON accounts (name, id)",
                "CREATE TABLE IF NOT EXISTS tenants (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guid TEXT NOT NULL,\n    accountguid TEXT NULL,\n    parentguid TEXT NULL,\n    name TEXT NOT NULL,\n    region TEXT NULL,\n    s3basedomain TEXT NULL,\n    restbasedomain TEXT NULL,\n    isprotected INTEGER NOT NULL DEFAULT 0,\n    active INTEGER NOT NULL DEFAULT 1,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_tenants_guid ON tenants (guid)",
                "CREATE INDEX IF NOT EXISTS ix_tenants_created ON tenants (createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_tenants_name ON tenants (name, id)",
                "CREATE INDEX IF NOT EXISTS ix_tenants_account ON tenants (accountguid)",
                "CREATE TABLE IF NOT EXISTS admins (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guid TEXT NOT NULL,\n    accountguid TEXT NULL,\n    firstname TEXT NOT NULL,\n    lastname TEXT NOT NULL,\n    email TEXT NOT NULL,\n    passwordsha256 TEXT NOT NULL,\n    passwordsalt TEXT NOT NULL,\n    passwordalgorithm TEXT NOT NULL,\n    telephone TEXT NULL,\n    additionaldata TEXT NULL,\n    isprotected INTEGER NOT NULL DEFAULT 0,\n    active INTEGER NOT NULL DEFAULT 1,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_admins_guid ON admins (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_admins_email ON admins (email)",
                "CREATE INDEX IF NOT EXISTS ix_admins_created ON admins (createdutc, id)",
                "CREATE TABLE IF NOT EXISTS users (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guid TEXT NOT NULL,\n    tenantguid TEXT NOT NULL,\n    firstname TEXT NOT NULL,\n    lastname TEXT NOT NULL,\n    email TEXT NOT NULL,\n    passwordsha256 TEXT NOT NULL,\n    passwordsalt TEXT NOT NULL,\n    passwordalgorithm TEXT NOT NULL,\n    isadmin INTEGER NOT NULL DEFAULT 0,\n    istenantadmin INTEGER NOT NULL DEFAULT 0,\n    isprotected INTEGER NOT NULL DEFAULT 0,\n    active INTEGER NOT NULL DEFAULT 1,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_users_guid ON users (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_users_tenant_email ON users (tenantguid, email)",
                "CREATE INDEX IF NOT EXISTS ix_users_tenant_created ON users (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_users_tenant_email ON users (tenantguid, email, id)",
                "CREATE TABLE IF NOT EXISTS credentials (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guid TEXT NOT NULL,\n    tenantguid TEXT NOT NULL,\n    userguid TEXT NULL,\n    name TEXT NOT NULL,\n    accesskey TEXT NOT NULL,\n    secretkeyencrypted TEXT NOT NULL,\n    secretkeylast4 TEXT NOT NULL,\n    authmode TEXT NOT NULL,\n    lastusedutc TEXT NULL,\n    expiresutc TEXT NULL,\n    isprotected INTEGER NOT NULL DEFAULT 0,\n    active INTEGER NOT NULL DEFAULT 1,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_credentials_guid ON credentials (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_credentials_accesskey ON credentials (accesskey)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_credentials_tenant_accesskey ON credentials (tenantguid, accesskey)",
                "CREATE INDEX IF NOT EXISTS ix_credentials_tenant_created ON credentials (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_credentials_tenant_name ON credentials (tenantguid, name, id)",
                "CREATE INDEX IF NOT EXISTS ix_credentials_tenant_user ON credentials (tenantguid, userguid)",
                "CREATE TABLE IF NOT EXISTS authsessions (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guid TEXT NOT NULL,\n    tenantguid TEXT NULL,\n    accountguid TEXT NULL,\n    administratorguid TEXT NULL,\n    userguid TEXT NULL,\n    credentialguid TEXT NULL,\n    principaltype TEXT NOT NULL,\n    authscheme TEXT NOT NULL,\n    tokenid TEXT NOT NULL,\n    sourceip TEXT NULL,\n    useragent TEXT NULL,\n    expiresutc TEXT NOT NULL,\n    lastusedutc TEXT NULL,\n    revokedutc TEXT NULL,\n    revocationreason TEXT NULL,\n    isprotected INTEGER NOT NULL DEFAULT 0,\n    active INTEGER NOT NULL DEFAULT 1,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_authsessions_guid ON authsessions (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_authsessions_tokenid ON authsessions (tokenid)",
                "CREATE INDEX IF NOT EXISTS ix_authsessions_tenant_created ON authsessions (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_authsessions_user ON authsessions (tenantguid, userguid)",
                "CREATE INDEX IF NOT EXISTS ix_authsessions_credential ON authsessions (tenantguid, credentialguid)",
                "CREATE INDEX IF NOT EXISTS ix_authsessions_expires ON authsessions (expiresutc)",
                "CREATE TABLE IF NOT EXISTS userroles (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guid TEXT NOT NULL,\n    tenantguid TEXT NULL,\n    name TEXT NOT NULL,\n    description TEXT NULL,\n    isbuiltin INTEGER NOT NULL DEFAULT 0,\n    isprotected INTEGER NOT NULL DEFAULT 0,\n    active INTEGER NOT NULL DEFAULT 1,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_userroles_guid ON userroles (guid)",
                "CREATE INDEX IF NOT EXISTS ix_userroles_tenant_created ON userroles (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_userroles_tenant_name ON userroles (tenantguid, name, id)",
                "CREATE TABLE IF NOT EXISTS userroleassignments (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guid TEXT NOT NULL,\n    tenantguid TEXT NOT NULL,\n    userguid TEXT NOT NULL,\n    roleguid TEXT NULL,\n    rolename TEXT NULL,\n    resourcescope TEXT NOT NULL,\n    resourceguid TEXT NULL,\n    inheritstochildren INTEGER NOT NULL DEFAULT 1,\n    isprotected INTEGER NOT NULL DEFAULT 0,\n    active INTEGER NOT NULL DEFAULT 1,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_userroleassignments_guid ON userroleassignments (guid)",
                "CREATE INDEX IF NOT EXISTS ix_ura_tenant_created ON userroleassignments (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_ura_tenant_user ON userroleassignments (tenantguid, userguid)",
                "CREATE INDEX IF NOT EXISTS ix_ura_tenant_role ON userroleassignments (tenantguid, roleguid)",
                "CREATE INDEX IF NOT EXISTS ix_ura_tenant_resource ON userroleassignments (tenantguid, resourceguid)",
                "CREATE TABLE IF NOT EXISTS userrolemaps (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guid TEXT NOT NULL,\n    tenantguid TEXT NOT NULL,\n    userguid TEXT NOT NULL,\n    roleguid TEXT NOT NULL,\n    isprotected INTEGER NOT NULL DEFAULT 0,\n    active INTEGER NOT NULL DEFAULT 1,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_userrolemaps_guid ON userrolemaps (guid)",
                "CREATE INDEX IF NOT EXISTS ix_urm_tenant_created ON userrolemaps (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_urm_tenant_user ON userrolemaps (tenantguid, userguid)",
                "CREATE INDEX IF NOT EXISTS ix_urm_tenant_role ON userrolemaps (tenantguid, roleguid)",
                "CREATE TABLE IF NOT EXISTS credentialscopeassignments (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guid TEXT NOT NULL,\n    tenantguid TEXT NOT NULL,\n    credentialguid TEXT NOT NULL,\n    roleguid TEXT NULL,\n    rolename TEXT NULL,\n    resourcescope TEXT NOT NULL,\n    resourceguid TEXT NULL,\n    isprotected INTEGER NOT NULL DEFAULT 0,\n    active INTEGER NOT NULL DEFAULT 1,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_credentialscopeassignments_guid ON credentialscopeassignments (guid)",
                "CREATE INDEX IF NOT EXISTS ix_csa_tenant_created ON credentialscopeassignments (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_csa_tenant_credential ON credentialscopeassignments (tenantguid, credentialguid)",
                "CREATE INDEX IF NOT EXISTS ix_csa_tenant_resource ON credentialscopeassignments (tenantguid, resourceguid)",
                "CREATE TABLE IF NOT EXISTS credentialscopeoperations (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guid TEXT NOT NULL,\n    tenantguid TEXT NOT NULL,\n    assignmentguid TEXT NOT NULL,\n    operationtype TEXT NOT NULL,\n    isprotected INTEGER NOT NULL DEFAULT 0,\n    active INTEGER NOT NULL DEFAULT 1,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_credentialscopeoperations_guid ON credentialscopeoperations (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_cso ON credentialscopeoperations (tenantguid, assignmentguid, operationtype)",
                "CREATE TABLE IF NOT EXISTS credentialscoperesourcetypes (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guid TEXT NOT NULL,\n    tenantguid TEXT NOT NULL,\n    assignmentguid TEXT NOT NULL,\n    resourcetype TEXT NOT NULL,\n    isprotected INTEGER NOT NULL DEFAULT 0,\n    active INTEGER NOT NULL DEFAULT 1,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_credentialscoperesourcetypes_guid ON credentialscoperesourcetypes (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_csr ON credentialscoperesourcetypes (tenantguid, assignmentguid, resourcetype)",
                "CREATE TABLE IF NOT EXISTS permissions (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guid TEXT NOT NULL,\n    tenantguid TEXT NULL,\n    name TEXT NOT NULL,\n    permissiontype TEXT NOT NULL,\n    isprotected INTEGER NOT NULL DEFAULT 0,\n    active INTEGER NOT NULL DEFAULT 1,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_permissions_guid ON permissions (guid)",
                "CREATE INDEX IF NOT EXISTS ix_permissions_tenant_created ON permissions (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_permissions_tenant_name ON permissions (tenantguid, name, id)",
                "CREATE TABLE IF NOT EXISTS permissionresourcetypes (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guid TEXT NOT NULL,\n    tenantguid TEXT NULL,\n    permissionguid TEXT NOT NULL,\n    resourcetype TEXT NOT NULL,\n    isprotected INTEGER NOT NULL DEFAULT 0,\n    active INTEGER NOT NULL DEFAULT 1,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_permissionresourcetypes_guid ON permissionresourcetypes (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_prt ON permissionresourcetypes (permissionguid, resourcetype)",
                "CREATE INDEX IF NOT EXISTS ix_prt_tenant ON permissionresourcetypes (tenantguid, permissionguid)",
                "CREATE TABLE IF NOT EXISTS permissionoperationtypes (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guid TEXT NOT NULL,\n    tenantguid TEXT NULL,\n    permissionguid TEXT NOT NULL,\n    operationtype TEXT NOT NULL,\n    isprotected INTEGER NOT NULL DEFAULT 0,\n    active INTEGER NOT NULL DEFAULT 1,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_permissionoperationtypes_guid ON permissionoperationtypes (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_pot ON permissionoperationtypes (permissionguid, operationtype)",
                "CREATE INDEX IF NOT EXISTS ix_pot_tenant ON permissionoperationtypes (tenantguid, permissionguid)",
                "CREATE TABLE IF NOT EXISTS rolepermissionmaps (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guid TEXT NOT NULL,\n    tenantguid TEXT NULL,\n    roleguid TEXT NOT NULL,\n    permissionguid TEXT NOT NULL,\n    isprotected INTEGER NOT NULL DEFAULT 0,\n    active INTEGER NOT NULL DEFAULT 1,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_rolepermissionmaps_guid ON rolepermissionmaps (guid)",
                "CREATE INDEX IF NOT EXISTS ix_rpm_tenant_created ON rolepermissionmaps (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_rpm_role ON rolepermissionmaps (roleguid)",
                "CREATE INDEX IF NOT EXISTS ix_rpm_permission ON rolepermissionmaps (permissionguid)",
                "CREATE TABLE IF NOT EXISTS auditrecords (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guid TEXT NOT NULL,\n    eventtype TEXT NOT NULL,\n    requestid TEXT NULL,\n    correlationid TEXT NULL,\n    traceid TEXT NULL,\n    protocol TEXT NULL,\n    authscheme TEXT NULL,\n    principaltype TEXT NULL,\n    principalguid TEXT NULL,\n    sessionguid TEXT NULL,\n    tenantguid TEXT NULL,\n    resourceguid TEXT NULL,\n    userguid TEXT NULL,\n    credentialguid TEXT NULL,\n    requesttype TEXT NULL,\n    httpmethod TEXT NULL,\n    urlpath TEXT NULL,\n    sourceip TEXT NULL,\n    authenticationresult TEXT NULL,\n    authorizationresult TEXT NULL,\n    denialreason TEXT NULL,\n    bypassreason TEXT NULL,\n    requiredpermission TEXT NULL,\n    resourcetype TEXT NULL,\n    statuscode INTEGER NULL,\n    statusdescription TEXT NULL,\n    active INTEGER NOT NULL DEFAULT 1,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_auditrecords_guid ON auditrecords (guid)",
                "CREATE INDEX IF NOT EXISTS ix_audit_tenant_created ON auditrecords (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_audit_created ON auditrecords (createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_audit_tenant_event ON auditrecords (tenantguid, eventtype, createdutc)",
                "CREATE INDEX IF NOT EXISTS ix_audit_principal ON auditrecords (tenantguid, principalguid)",
                "CREATE TABLE IF NOT EXISTS requesthistory (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guid TEXT NOT NULL,\n    tenantguid TEXT NULL,\n    userguid TEXT NULL,\n    principalname TEXT NULL,\n    protocol TEXT NOT NULL,\n    method TEXT NOT NULL,\n    path TEXT NOT NULL,\n    url TEXT NOT NULL,\n    statuscode INTEGER NOT NULL DEFAULT 0,\n    durationms REAL NOT NULL DEFAULT 0,\n    sourceip TEXT NULL,\n    requestbody TEXT NULL,\n    requestbodybytes INTEGER NOT NULL DEFAULT 0,\n    requestbodytruncated INTEGER NOT NULL DEFAULT 0,\n    responsebody TEXT NULL,\n    responsebodybytes INTEGER NOT NULL DEFAULT 0,\n    responsebodytruncated INTEGER NOT NULL DEFAULT 0,\n    completedutc TEXT NULL,\n    active INTEGER NOT NULL DEFAULT 1,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_requesthistory_guid ON requesthistory (guid)",
                "CREATE INDEX IF NOT EXISTS ix_rh_tenant_created ON requesthistory (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_rh_created ON requesthistory (createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_rh_tenant_status ON requesthistory (tenantguid, statuscode, createdutc)",
                "CREATE TABLE IF NOT EXISTS requesthistoryheaders (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    requestguid TEXT NOT NULL,\n    tenantguid TEXT NULL,\n    direction TEXT NOT NULL,\n    name TEXT NOT NULL,\n    value TEXT NULL,\n    createdutc TEXT NOT NULL\n)",
                "CREATE INDEX IF NOT EXISTS ix_rhh_request ON requesthistoryheaders (requestguid)",
                "CREATE TABLE IF NOT EXISTS requestnonces (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    tenantguid TEXT NOT NULL,\n    accesskey TEXT NOT NULL,\n    nonce TEXT NOT NULL,\n    expiresutc TEXT NOT NULL,\n    createdutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_nonces ON requestnonces (tenantguid, accesskey, nonce)",
                "CREATE INDEX IF NOT EXISTS ix_nonces_expires ON requestnonces (expiresutc)",
                "CREATE TABLE IF NOT EXISTS containers (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guid TEXT NOT NULL,\n    tenantguid TEXT NOT NULL,\n    name TEXT NOT NULL,\n    backendname TEXT NOT NULL,\n    createdbyguid TEXT NULL,\n    state TEXT NOT NULL,\n    active INTEGER NOT NULL DEFAULT 1,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_containers_guid ON containers (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_containers_tenant_name ON containers (tenantguid, name)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_containers_backend ON containers (backendname)",
                "CREATE INDEX IF NOT EXISTS ix_containers_tenant_created ON containers (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_containers_tenant_name ON containers (tenantguid, name, id)",
                "CREATE TABLE IF NOT EXISTS containerrespindexes (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guid TEXT NOT NULL,\n    tenantguid TEXT NOT NULL,\n    respindex INTEGER NOT NULL,\n    containerguid TEXT NOT NULL,\n    active INTEGER NOT NULL DEFAULT 1,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_containerrespindexes_guid ON containerrespindexes (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_cri_tenant_index ON containerrespindexes (tenantguid, respindex)",
                "CREATE INDEX IF NOT EXISTS ix_cri_container ON containerrespindexes (tenantguid, containerguid)",
                "CREATE TABLE IF NOT EXISTS backupownership (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guid TEXT NOT NULL,\n    backupid TEXT NOT NULL,\n    tenantguid TEXT NOT NULL,\n    containerguid TEXT NULL,\n    active INTEGER NOT NULL DEFAULT 1,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_backupownership_guid ON backupownership (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_backupownership_backup ON backupownership (backupid)",
                "CREATE INDEX IF NOT EXISTS ix_backupownership_tenant_created ON backupownership (tenantguid, createdutc, id)",
                "CREATE TABLE IF NOT EXISTS mcpsessions (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guid TEXT NOT NULL,\n    mcpsessionid TEXT NOT NULL,\n    tenantguid TEXT NOT NULL,\n    principaltype TEXT NOT NULL,\n    principalguid TEXT NOT NULL,\n    sessionguid TEXT NULL,\n    expiresutc TEXT NOT NULL,\n    active INTEGER NOT NULL DEFAULT 1,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_mcpsessions_guid ON mcpsessions (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_mcpsessions_id ON mcpsessions (mcpsessionid)",
                "CREATE INDEX IF NOT EXISTS ix_mcpsessions_tenant ON mcpsessions (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_mcpsessions_expires ON mcpsessions (expiresutc)",
                "CREATE TABLE IF NOT EXISTS leases (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    name TEXT NOT NULL,\n    holder TEXT NOT NULL,\n    expiresutc TEXT NOT NULL,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_leases_name ON leases (name)",
                "CREATE TABLE IF NOT EXISTS authzversion (\n    id INTEGER PRIMARY KEY AUTOINCREMENT,\n    scope TEXT NOT NULL,\n    version INTEGER NOT NULL DEFAULT 0,\n    createdutc TEXT NOT NULL,\n    lastupdateutc TEXT NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_authzversion_scope ON authzversion (scope)"
            };
        }
    }
}
