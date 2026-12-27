namespace PepperX.Warden.Core.Database.Postgresql.Queries
{
    using System.Collections.Generic;

    /// <summary>
    /// Postgresql schema for Warden: the <c>schema_migrations</c> table and every migration, as handwritten SQL.
    /// Tables and columns follow <c>AUTHENTICATION.md</c> (Database Schema Summary) and <c>archive/WARDEN_PLAN.md</c> W2.4.
    /// </summary>
    public static class PostgresqlSchemaQueries
    {
        /// <summary>
        /// Creates <c>schema_migrations</c> when it does not exist.
        /// </summary>
        public const string CreateMigrationsTable = "CREATE TABLE IF NOT EXISTS schema_migrations (version INTEGER NOT NULL PRIMARY KEY, description VARCHAR(256) NOT NULL, appliedutc TIMESTAMP NOT NULL)";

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
                "ALTER TABLE containers ADD COLUMN IF NOT EXISTS filenfs BOOLEAN NOT NULL DEFAULT TRUE",
                "ALTER TABLE containers ADD COLUMN IF NOT EXISTS filesmb BOOLEAN NOT NULL DEFAULT TRUE",
                "ALTER TABLE containers ADD COLUMN IF NOT EXISTS filereadonly BOOLEAN NOT NULL DEFAULT FALSE"
            };
        }

        private static List<string> Version7()
        {
            return new List<string>
            {
                "CREATE TABLE IF NOT EXISTS fileinstances (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    guid VARCHAR(64) NOT NULL,\n    hostkey VARCHAR(320) NULL,\n    secretencrypted VARCHAR(512) NOT NULL,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_fileinstances_guid ON fileinstances (guid)"
            };
        }

        private static List<string> Version6()
        {
            return new List<string>
            {
                "ALTER TABLE tenantfileprotocols ADD COLUMN IF NOT EXISTS smbenabled BOOLEAN NOT NULL DEFAULT FALSE",
                "ALTER TABLE tenantfileprotocols ADD COLUMN IF NOT EXISTS smbaccesskey BOOLEAN NOT NULL DEFAULT FALSE",
                "ALTER TABLE tenantfileprotocols ADD COLUMN IF NOT EXISTS smbpassword BOOLEAN NOT NULL DEFAULT FALSE",
                "ALTER TABLE tenantfileprotocols ADD COLUMN IF NOT EXISTS smbkerberos BOOLEAN NOT NULL DEFAULT FALSE",
                "ALTER TABLE tenantfileprotocols ADD COLUMN IF NOT EXISTS smbencryption VARCHAR(16) NOT NULL DEFAULT 'Preferred'",
                "ALTER TABLE users ADD COLUMN IF NOT EXISTS smbpasswordencrypted VARCHAR(512) NULL",
                "ALTER TABLE users ADD COLUMN IF NOT EXISTS smbpasswordsetutc TIMESTAMP NULL"
            };
        }

        private static List<string> Version5()
        {
            return new List<string>
            {
                "CREATE TABLE IF NOT EXISTS tenantfileprotocols (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    tenantguid VARCHAR(64) NOT NULL,\n    nfsenabled BOOLEAN NOT NULL DEFAULT FALSE,\n    nfstls VARCHAR(16) NOT NULL,\n    nfskerberos VARCHAR(16) NOT NULL,\n    nfskerberosminimum VARCHAR(16) NOT NULL,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_tenantfileprotocols_tenant ON tenantfileprotocols (tenantguid)",
                "CREATE TABLE IF NOT EXISTS posixidcounters (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    tenantguid VARCHAR(64) NOT NULL,\n    nextid BIGINT NOT NULL,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_posixidcounters_tenant ON posixidcounters (tenantguid)",
                "CREATE TABLE IF NOT EXISTS clientcertificates (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    guid VARCHAR(64) NOT NULL,\n    tenantguid VARCHAR(64) NOT NULL,\n    credentialguid VARCHAR(64) NOT NULL,\n    userguid VARCHAR(64) NOT NULL,\n    name VARCHAR(256) NOT NULL,\n    thumbprint VARCHAR(64) NOT NULL,\n    subject VARCHAR(1024) NULL,\n    issuer VARCHAR(1024) NULL,\n    serialnumber VARCHAR(128) NULL,\n    notbeforeutc TIMESTAMP NOT NULL,\n    notafterutc TIMESTAMP NOT NULL,\n    certificatepem TEXT NULL,\n    active BOOLEAN NOT NULL DEFAULT TRUE,\n    lastusedutc TIMESTAMP NULL,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_clientcertificates_guid ON clientcertificates (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_clientcertificates_thumbprint ON clientcertificates (thumbprint)",
                "CREATE INDEX IF NOT EXISTS ix_clientcertificates_tenant_created ON clientcertificates (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_clientcertificates_credential ON clientcertificates (tenantguid, credentialguid, createdutc, id)",
                "CREATE TABLE IF NOT EXISTS kerberosrealms (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    guid VARCHAR(64) NOT NULL,\n    tenantguid VARCHAR(64) NOT NULL,\n    realm VARCHAR(255) NOT NULL,\n    kdcs TEXT NULL,\n    mappingrule VARCHAR(32) NOT NULL,\n    mappingdomain VARCHAR(255) NULL,\n    keytabencrypted TEXT NULL,\n    keytabentries TEXT NULL,\n    keytabuploadedutc TIMESTAMP NULL,\n    active BOOLEAN NOT NULL DEFAULT TRUE,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_kerberosrealms_guid ON kerberosrealms (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_kerberosrealms_realm ON kerberosrealms (realm)",
                "CREATE INDEX IF NOT EXISTS ix_kerberosrealms_tenant_created ON kerberosrealms (tenantguid, createdutc, id)",
                "CREATE TABLE IF NOT EXISTS kerberosprincipalmaps (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    guid VARCHAR(64) NOT NULL,\n    tenantguid VARCHAR(64) NOT NULL,\n    realmguid VARCHAR(64) NOT NULL,\n    principal VARCHAR(512) NOT NULL,\n    userguid VARCHAR(64) NOT NULL,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_kerberosprincipalmaps_guid ON kerberosprincipalmaps (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_kerberosprincipalmaps_principal ON kerberosprincipalmaps (realmguid, principal)",
                "CREATE INDEX IF NOT EXISTS ix_kerberosprincipalmaps_realm_created ON kerberosprincipalmaps (tenantguid, realmguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_kerberosprincipalmaps_user ON kerberosprincipalmaps (tenantguid, userguid)",
                "ALTER TABLE users ADD COLUMN IF NOT EXISTS posixuid BIGINT NULL",
                "ALTER TABLE users ADD COLUMN IF NOT EXISTS posixgid BIGINT NULL",
                "CREATE INDEX IF NOT EXISTS ix_users_tenant_posixuid ON users (tenantguid, posixuid)",
                "ALTER TABLE credentials ADD COLUMN IF NOT EXISTS posixuid BIGINT NULL",
                "ALTER TABLE credentials ADD COLUMN IF NOT EXISTS posixgid BIGINT NULL",
                "CREATE INDEX IF NOT EXISTS ix_credentials_tenant_posixuid ON credentials (tenantguid, posixuid)"
            };
        }

        private static List<string> Version4()
        {
            // backupownership was created by version 1 and never written, so it is replaced rather than altered.
            return new List<string>
            {
                "DROP TABLE IF EXISTS backupownership",
                "CREATE TABLE IF NOT EXISTS backupownership (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    guid VARCHAR(64) NOT NULL,\n    backupid VARCHAR(64) NOT NULL,\n    tenantguid VARCHAR(64) NOT NULL,\n    containerguid VARCHAR(64) NULL,\n    containername VARCHAR(64) NULL,\n    backendname VARCHAR(64) NULL,\n    active BOOLEAN NOT NULL DEFAULT TRUE,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_backupownership_guid ON backupownership (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_backupownership_backup ON backupownership (backupid)",
                "CREATE INDEX IF NOT EXISTS ix_backupownership_tenant_created ON backupownership (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_backupownership_tenant_container ON backupownership (tenantguid, containername)",
                "CREATE TABLE IF NOT EXISTS snapshotownership (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    guid VARCHAR(64) NOT NULL,\n    snapshotid VARCHAR(64) NOT NULL,\n    tenantguid VARCHAR(64) NOT NULL,\n    containerguid VARCHAR(64) NULL,\n    containername VARCHAR(64) NULL,\n    backendname VARCHAR(64) NULL,\n    active BOOLEAN NOT NULL DEFAULT TRUE,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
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
                "CREATE TABLE IF NOT EXISTS protectionpolicypublications (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    guid VARCHAR(64) NOT NULL,\n    policyguid VARCHAR(64) NOT NULL,\n    tenantguid VARCHAR(64) NOT NULL,\n    active BOOLEAN NOT NULL DEFAULT TRUE,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_ppp_guid ON protectionpolicypublications (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_ppp_policy_tenant ON protectionpolicypublications (policyguid, tenantguid)",
                "CREATE INDEX IF NOT EXISTS ix_ppp_tenant ON protectionpolicypublications (tenantguid, policyguid)"
            };
        }

        private static List<string> Version2()
        {
            return new List<string>
            {
                "ALTER TABLE auditrecords ADD COLUMN IF NOT EXISTS details TEXT NULL"
            };
        }

        private static List<string> Version1()
        {
            return new List<string>
            {
                "CREATE TABLE IF NOT EXISTS accounts (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    guid VARCHAR(64) NOT NULL,\n    name VARCHAR(256) NOT NULL,\n    isprotected BOOLEAN NOT NULL DEFAULT FALSE,\n    active BOOLEAN NOT NULL DEFAULT TRUE,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_accounts_guid ON accounts (guid)",
                "CREATE INDEX IF NOT EXISTS ix_accounts_created ON accounts (createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_accounts_name ON accounts (name, id)",
                "CREATE TABLE IF NOT EXISTS tenants (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    guid VARCHAR(64) NOT NULL,\n    accountguid VARCHAR(64) NULL,\n    parentguid VARCHAR(64) NULL,\n    name VARCHAR(256) NOT NULL,\n    region VARCHAR(64) NULL,\n    s3basedomain VARCHAR(256) NULL,\n    restbasedomain VARCHAR(256) NULL,\n    isprotected BOOLEAN NOT NULL DEFAULT FALSE,\n    active BOOLEAN NOT NULL DEFAULT TRUE,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_tenants_guid ON tenants (guid)",
                "CREATE INDEX IF NOT EXISTS ix_tenants_created ON tenants (createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_tenants_name ON tenants (name, id)",
                "CREATE INDEX IF NOT EXISTS ix_tenants_account ON tenants (accountguid)",
                "CREATE TABLE IF NOT EXISTS admins (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    guid VARCHAR(64) NOT NULL,\n    accountguid VARCHAR(64) NULL,\n    firstname VARCHAR(128) NOT NULL,\n    lastname VARCHAR(128) NOT NULL,\n    email VARCHAR(256) NOT NULL,\n    passwordsha256 VARCHAR(128) NOT NULL,\n    passwordsalt VARCHAR(64) NOT NULL,\n    passwordalgorithm VARCHAR(32) NOT NULL,\n    telephone VARCHAR(64) NULL,\n    additionaldata TEXT NULL,\n    isprotected BOOLEAN NOT NULL DEFAULT FALSE,\n    active BOOLEAN NOT NULL DEFAULT TRUE,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_admins_guid ON admins (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_admins_email ON admins (email)",
                "CREATE INDEX IF NOT EXISTS ix_admins_created ON admins (createdutc, id)",
                "CREATE TABLE IF NOT EXISTS users (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    guid VARCHAR(64) NOT NULL,\n    tenantguid VARCHAR(64) NOT NULL,\n    firstname VARCHAR(128) NOT NULL,\n    lastname VARCHAR(128) NOT NULL,\n    email VARCHAR(256) NOT NULL,\n    passwordsha256 VARCHAR(128) NOT NULL,\n    passwordsalt VARCHAR(64) NOT NULL,\n    passwordalgorithm VARCHAR(32) NOT NULL,\n    isadmin BOOLEAN NOT NULL DEFAULT FALSE,\n    istenantadmin BOOLEAN NOT NULL DEFAULT FALSE,\n    isprotected BOOLEAN NOT NULL DEFAULT FALSE,\n    active BOOLEAN NOT NULL DEFAULT TRUE,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_users_guid ON users (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_users_tenant_email ON users (tenantguid, email)",
                "CREATE INDEX IF NOT EXISTS ix_users_tenant_created ON users (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_users_tenant_email ON users (tenantguid, email, id)",
                "CREATE TABLE IF NOT EXISTS credentials (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    guid VARCHAR(64) NOT NULL,\n    tenantguid VARCHAR(64) NOT NULL,\n    userguid VARCHAR(64) NULL,\n    name VARCHAR(256) NOT NULL,\n    accesskey VARCHAR(64) NOT NULL,\n    secretkeyencrypted TEXT NOT NULL,\n    secretkeylast4 VARCHAR(8) NOT NULL,\n    authmode VARCHAR(32) NOT NULL,\n    lastusedutc TIMESTAMP NULL,\n    expiresutc TIMESTAMP NULL,\n    isprotected BOOLEAN NOT NULL DEFAULT FALSE,\n    active BOOLEAN NOT NULL DEFAULT TRUE,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_credentials_guid ON credentials (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_credentials_accesskey ON credentials (accesskey)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_credentials_tenant_accesskey ON credentials (tenantguid, accesskey)",
                "CREATE INDEX IF NOT EXISTS ix_credentials_tenant_created ON credentials (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_credentials_tenant_name ON credentials (tenantguid, name, id)",
                "CREATE INDEX IF NOT EXISTS ix_credentials_tenant_user ON credentials (tenantguid, userguid)",
                "CREATE TABLE IF NOT EXISTS authsessions (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    guid VARCHAR(64) NOT NULL,\n    tenantguid VARCHAR(64) NULL,\n    accountguid VARCHAR(64) NULL,\n    administratorguid VARCHAR(64) NULL,\n    userguid VARCHAR(64) NULL,\n    credentialguid VARCHAR(64) NULL,\n    principaltype VARCHAR(32) NOT NULL,\n    authscheme VARCHAR(32) NOT NULL,\n    tokenid VARCHAR(64) NOT NULL,\n    sourceip VARCHAR(64) NULL,\n    useragent VARCHAR(512) NULL,\n    expiresutc TIMESTAMP NOT NULL,\n    lastusedutc TIMESTAMP NULL,\n    revokedutc TIMESTAMP NULL,\n    revocationreason VARCHAR(512) NULL,\n    isprotected BOOLEAN NOT NULL DEFAULT FALSE,\n    active BOOLEAN NOT NULL DEFAULT TRUE,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_authsessions_guid ON authsessions (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_authsessions_tokenid ON authsessions (tokenid)",
                "CREATE INDEX IF NOT EXISTS ix_authsessions_tenant_created ON authsessions (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_authsessions_user ON authsessions (tenantguid, userguid)",
                "CREATE INDEX IF NOT EXISTS ix_authsessions_credential ON authsessions (tenantguid, credentialguid)",
                "CREATE INDEX IF NOT EXISTS ix_authsessions_expires ON authsessions (expiresutc)",
                "CREATE TABLE IF NOT EXISTS userroles (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    guid VARCHAR(64) NOT NULL,\n    tenantguid VARCHAR(64) NULL,\n    name VARCHAR(128) NOT NULL,\n    description VARCHAR(512) NULL,\n    isbuiltin BOOLEAN NOT NULL DEFAULT FALSE,\n    isprotected BOOLEAN NOT NULL DEFAULT FALSE,\n    active BOOLEAN NOT NULL DEFAULT TRUE,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_userroles_guid ON userroles (guid)",
                "CREATE INDEX IF NOT EXISTS ix_userroles_tenant_created ON userroles (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_userroles_tenant_name ON userroles (tenantguid, name, id)",
                "CREATE TABLE IF NOT EXISTS userroleassignments (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    guid VARCHAR(64) NOT NULL,\n    tenantguid VARCHAR(64) NOT NULL,\n    userguid VARCHAR(64) NOT NULL,\n    roleguid VARCHAR(64) NULL,\n    rolename VARCHAR(128) NULL,\n    resourcescope VARCHAR(32) NOT NULL,\n    resourceguid VARCHAR(64) NULL,\n    inheritstochildren BOOLEAN NOT NULL DEFAULT TRUE,\n    isprotected BOOLEAN NOT NULL DEFAULT FALSE,\n    active BOOLEAN NOT NULL DEFAULT TRUE,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_userroleassignments_guid ON userroleassignments (guid)",
                "CREATE INDEX IF NOT EXISTS ix_ura_tenant_created ON userroleassignments (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_ura_tenant_user ON userroleassignments (tenantguid, userguid)",
                "CREATE INDEX IF NOT EXISTS ix_ura_tenant_role ON userroleassignments (tenantguid, roleguid)",
                "CREATE INDEX IF NOT EXISTS ix_ura_tenant_resource ON userroleassignments (tenantguid, resourceguid)",
                "CREATE TABLE IF NOT EXISTS userrolemaps (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    guid VARCHAR(64) NOT NULL,\n    tenantguid VARCHAR(64) NOT NULL,\n    userguid VARCHAR(64) NOT NULL,\n    roleguid VARCHAR(64) NOT NULL,\n    isprotected BOOLEAN NOT NULL DEFAULT FALSE,\n    active BOOLEAN NOT NULL DEFAULT TRUE,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_userrolemaps_guid ON userrolemaps (guid)",
                "CREATE INDEX IF NOT EXISTS ix_urm_tenant_created ON userrolemaps (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_urm_tenant_user ON userrolemaps (tenantguid, userguid)",
                "CREATE INDEX IF NOT EXISTS ix_urm_tenant_role ON userrolemaps (tenantguid, roleguid)",
                "CREATE TABLE IF NOT EXISTS credentialscopeassignments (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    guid VARCHAR(64) NOT NULL,\n    tenantguid VARCHAR(64) NOT NULL,\n    credentialguid VARCHAR(64) NOT NULL,\n    roleguid VARCHAR(64) NULL,\n    rolename VARCHAR(128) NULL,\n    resourcescope VARCHAR(32) NOT NULL,\n    resourceguid VARCHAR(64) NULL,\n    isprotected BOOLEAN NOT NULL DEFAULT FALSE,\n    active BOOLEAN NOT NULL DEFAULT TRUE,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_credentialscopeassignments_guid ON credentialscopeassignments (guid)",
                "CREATE INDEX IF NOT EXISTS ix_csa_tenant_created ON credentialscopeassignments (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_csa_tenant_credential ON credentialscopeassignments (tenantguid, credentialguid)",
                "CREATE INDEX IF NOT EXISTS ix_csa_tenant_resource ON credentialscopeassignments (tenantguid, resourceguid)",
                "CREATE TABLE IF NOT EXISTS credentialscopeoperations (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    guid VARCHAR(64) NOT NULL,\n    tenantguid VARCHAR(64) NOT NULL,\n    assignmentguid VARCHAR(64) NOT NULL,\n    operationtype VARCHAR(32) NOT NULL,\n    isprotected BOOLEAN NOT NULL DEFAULT FALSE,\n    active BOOLEAN NOT NULL DEFAULT TRUE,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_credentialscopeoperations_guid ON credentialscopeoperations (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_cso ON credentialscopeoperations (tenantguid, assignmentguid, operationtype)",
                "CREATE TABLE IF NOT EXISTS credentialscoperesourcetypes (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    guid VARCHAR(64) NOT NULL,\n    tenantguid VARCHAR(64) NOT NULL,\n    assignmentguid VARCHAR(64) NOT NULL,\n    resourcetype VARCHAR(64) NOT NULL,\n    isprotected BOOLEAN NOT NULL DEFAULT FALSE,\n    active BOOLEAN NOT NULL DEFAULT TRUE,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_credentialscoperesourcetypes_guid ON credentialscoperesourcetypes (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_csr ON credentialscoperesourcetypes (tenantguid, assignmentguid, resourcetype)",
                "CREATE TABLE IF NOT EXISTS permissions (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    guid VARCHAR(64) NOT NULL,\n    tenantguid VARCHAR(64) NULL,\n    name VARCHAR(256) NOT NULL,\n    permissiontype VARCHAR(16) NOT NULL,\n    isprotected BOOLEAN NOT NULL DEFAULT FALSE,\n    active BOOLEAN NOT NULL DEFAULT TRUE,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_permissions_guid ON permissions (guid)",
                "CREATE INDEX IF NOT EXISTS ix_permissions_tenant_created ON permissions (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_permissions_tenant_name ON permissions (tenantguid, name, id)",
                "CREATE TABLE IF NOT EXISTS permissionresourcetypes (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    guid VARCHAR(64) NOT NULL,\n    tenantguid VARCHAR(64) NULL,\n    permissionguid VARCHAR(64) NOT NULL,\n    resourcetype VARCHAR(64) NOT NULL,\n    isprotected BOOLEAN NOT NULL DEFAULT FALSE,\n    active BOOLEAN NOT NULL DEFAULT TRUE,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_permissionresourcetypes_guid ON permissionresourcetypes (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_prt ON permissionresourcetypes (permissionguid, resourcetype)",
                "CREATE INDEX IF NOT EXISTS ix_prt_tenant ON permissionresourcetypes (tenantguid, permissionguid)",
                "CREATE TABLE IF NOT EXISTS permissionoperationtypes (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    guid VARCHAR(64) NOT NULL,\n    tenantguid VARCHAR(64) NULL,\n    permissionguid VARCHAR(64) NOT NULL,\n    operationtype VARCHAR(32) NOT NULL,\n    isprotected BOOLEAN NOT NULL DEFAULT FALSE,\n    active BOOLEAN NOT NULL DEFAULT TRUE,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_permissionoperationtypes_guid ON permissionoperationtypes (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_pot ON permissionoperationtypes (permissionguid, operationtype)",
                "CREATE INDEX IF NOT EXISTS ix_pot_tenant ON permissionoperationtypes (tenantguid, permissionguid)",
                "CREATE TABLE IF NOT EXISTS rolepermissionmaps (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    guid VARCHAR(64) NOT NULL,\n    tenantguid VARCHAR(64) NULL,\n    roleguid VARCHAR(64) NOT NULL,\n    permissionguid VARCHAR(64) NOT NULL,\n    isprotected BOOLEAN NOT NULL DEFAULT FALSE,\n    active BOOLEAN NOT NULL DEFAULT TRUE,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_rolepermissionmaps_guid ON rolepermissionmaps (guid)",
                "CREATE INDEX IF NOT EXISTS ix_rpm_tenant_created ON rolepermissionmaps (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_rpm_role ON rolepermissionmaps (roleguid)",
                "CREATE INDEX IF NOT EXISTS ix_rpm_permission ON rolepermissionmaps (permissionguid)",
                "CREATE TABLE IF NOT EXISTS auditrecords (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    guid VARCHAR(64) NOT NULL,\n    eventtype VARCHAR(64) NOT NULL,\n    requestid VARCHAR(64) NULL,\n    correlationid VARCHAR(128) NULL,\n    traceid VARCHAR(64) NULL,\n    protocol VARCHAR(16) NULL,\n    authscheme VARCHAR(32) NULL,\n    principaltype VARCHAR(32) NULL,\n    principalguid VARCHAR(64) NULL,\n    sessionguid VARCHAR(64) NULL,\n    tenantguid VARCHAR(64) NULL,\n    resourceguid VARCHAR(64) NULL,\n    userguid VARCHAR(64) NULL,\n    credentialguid VARCHAR(64) NULL,\n    requesttype VARCHAR(64) NULL,\n    httpmethod VARCHAR(16) NULL,\n    urlpath VARCHAR(2048) NULL,\n    sourceip VARCHAR(64) NULL,\n    authenticationresult VARCHAR(32) NULL,\n    authorizationresult VARCHAR(32) NULL,\n    denialreason VARCHAR(1024) NULL,\n    bypassreason VARCHAR(1024) NULL,\n    requiredpermission VARCHAR(64) NULL,\n    resourcetype VARCHAR(64) NULL,\n    statuscode INTEGER NULL,\n    statusdescription VARCHAR(256) NULL,\n    active BOOLEAN NOT NULL DEFAULT TRUE,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_auditrecords_guid ON auditrecords (guid)",
                "CREATE INDEX IF NOT EXISTS ix_audit_tenant_created ON auditrecords (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_audit_created ON auditrecords (createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_audit_tenant_event ON auditrecords (tenantguid, eventtype, createdutc)",
                "CREATE INDEX IF NOT EXISTS ix_audit_principal ON auditrecords (tenantguid, principalguid)",
                "CREATE TABLE IF NOT EXISTS requesthistory (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    guid VARCHAR(64) NOT NULL,\n    tenantguid VARCHAR(64) NULL,\n    userguid VARCHAR(64) NULL,\n    principalname VARCHAR(256) NULL,\n    protocol VARCHAR(16) NOT NULL,\n    method VARCHAR(16) NOT NULL,\n    path VARCHAR(2048) NOT NULL,\n    url TEXT NOT NULL,\n    statuscode INTEGER NOT NULL DEFAULT 0,\n    durationms DOUBLE PRECISION NOT NULL DEFAULT 0,\n    sourceip VARCHAR(64) NULL,\n    requestbody TEXT NULL,\n    requestbodybytes BIGINT NOT NULL DEFAULT 0,\n    requestbodytruncated BOOLEAN NOT NULL DEFAULT FALSE,\n    responsebody TEXT NULL,\n    responsebodybytes BIGINT NOT NULL DEFAULT 0,\n    responsebodytruncated BOOLEAN NOT NULL DEFAULT FALSE,\n    completedutc TIMESTAMP NULL,\n    active BOOLEAN NOT NULL DEFAULT TRUE,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_requesthistory_guid ON requesthistory (guid)",
                "CREATE INDEX IF NOT EXISTS ix_rh_tenant_created ON requesthistory (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_rh_created ON requesthistory (createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_rh_tenant_status ON requesthistory (tenantguid, statuscode, createdutc)",
                "CREATE TABLE IF NOT EXISTS requesthistoryheaders (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    requestguid VARCHAR(64) NOT NULL,\n    tenantguid VARCHAR(64) NULL,\n    direction VARCHAR(16) NOT NULL,\n    name VARCHAR(256) NOT NULL,\n    value TEXT NULL,\n    createdutc TIMESTAMP NOT NULL\n)",
                "CREATE INDEX IF NOT EXISTS ix_rhh_request ON requesthistoryheaders (requestguid)",
                "CREATE TABLE IF NOT EXISTS requestnonces (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    tenantguid VARCHAR(64) NOT NULL,\n    accesskey VARCHAR(64) NOT NULL,\n    nonce VARCHAR(128) NOT NULL,\n    expiresutc TIMESTAMP NOT NULL,\n    createdutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_nonces ON requestnonces (tenantguid, accesskey, nonce)",
                "CREATE INDEX IF NOT EXISTS ix_nonces_expires ON requestnonces (expiresutc)",
                "CREATE TABLE IF NOT EXISTS containers (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    guid VARCHAR(64) NOT NULL,\n    tenantguid VARCHAR(64) NOT NULL,\n    name VARCHAR(64) NOT NULL,\n    backendname VARCHAR(64) NOT NULL,\n    createdbyguid VARCHAR(64) NULL,\n    state VARCHAR(16) NOT NULL,\n    active BOOLEAN NOT NULL DEFAULT TRUE,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_containers_guid ON containers (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_containers_tenant_name ON containers (tenantguid, name)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_containers_backend ON containers (backendname)",
                "CREATE INDEX IF NOT EXISTS ix_containers_tenant_created ON containers (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_containers_tenant_name ON containers (tenantguid, name, id)",
                "CREATE TABLE IF NOT EXISTS containerrespindexes (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    guid VARCHAR(64) NOT NULL,\n    tenantguid VARCHAR(64) NOT NULL,\n    respindex INTEGER NOT NULL,\n    containerguid VARCHAR(64) NOT NULL,\n    active BOOLEAN NOT NULL DEFAULT TRUE,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_containerrespindexes_guid ON containerrespindexes (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_cri_tenant_index ON containerrespindexes (tenantguid, respindex)",
                "CREATE INDEX IF NOT EXISTS ix_cri_container ON containerrespindexes (tenantguid, containerguid)",
                "CREATE TABLE IF NOT EXISTS backupownership (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    guid VARCHAR(64) NOT NULL,\n    backupid VARCHAR(64) NOT NULL,\n    tenantguid VARCHAR(64) NOT NULL,\n    containerguid VARCHAR(64) NULL,\n    active BOOLEAN NOT NULL DEFAULT TRUE,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_backupownership_guid ON backupownership (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_backupownership_backup ON backupownership (backupid)",
                "CREATE INDEX IF NOT EXISTS ix_backupownership_tenant_created ON backupownership (tenantguid, createdutc, id)",
                "CREATE TABLE IF NOT EXISTS mcpsessions (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    guid VARCHAR(64) NOT NULL,\n    mcpsessionid VARCHAR(128) NOT NULL,\n    tenantguid VARCHAR(64) NOT NULL,\n    principaltype VARCHAR(32) NOT NULL,\n    principalguid VARCHAR(64) NOT NULL,\n    sessionguid VARCHAR(64) NULL,\n    expiresutc TIMESTAMP NOT NULL,\n    active BOOLEAN NOT NULL DEFAULT TRUE,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_mcpsessions_guid ON mcpsessions (guid)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_mcpsessions_id ON mcpsessions (mcpsessionid)",
                "CREATE INDEX IF NOT EXISTS ix_mcpsessions_tenant ON mcpsessions (tenantguid, createdutc, id)",
                "CREATE INDEX IF NOT EXISTS ix_mcpsessions_expires ON mcpsessions (expiresutc)",
                "CREATE TABLE IF NOT EXISTS leases (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    name VARCHAR(64) NOT NULL,\n    holder VARCHAR(128) NOT NULL,\n    expiresutc TIMESTAMP NOT NULL,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_leases_name ON leases (name)",
                "CREATE TABLE IF NOT EXISTS authzversion (\n    id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    scope VARCHAR(64) NOT NULL,\n    version BIGINT NOT NULL DEFAULT 0,\n    createdutc TIMESTAMP NOT NULL,\n    lastupdateutc TIMESTAMP NOT NULL\n)",
                "CREATE UNIQUE INDEX IF NOT EXISTS ux_authzversion_scope ON authzversion (scope)"
            };
        }
    }
}
