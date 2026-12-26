namespace PepperX.Warden.Core.Database.SqlServer.Queries
{
    using System.Collections.Generic;

    /// <summary>
    /// SqlServer schema for Warden: the <c>schema_migrations</c> table and every migration, as handwritten SQL.
    /// Tables and columns follow <c>AUTHENTICATION.md</c> (Database Schema Summary) and <c>archive/WARDEN_PLAN.md</c> W2.4.
    /// </summary>
    public static class SqlServerSchemaQueries
    {
        /// <summary>
        /// Creates <c>schema_migrations</c> when it does not exist.
        /// </summary>
        public const string CreateMigrationsTable = "IF OBJECT_ID(N'schema_migrations', N'U') IS NULL CREATE TABLE schema_migrations (version INT NOT NULL PRIMARY KEY, description NVARCHAR(256) NOT NULL, appliedutc DATETIME2(7) NOT NULL)";

        /// <summary>
        /// Every migration, in ascending version order.
        /// </summary>
        /// <returns>The migrations. Never null.</returns>
        public static List<SchemaMigration> Migrations()
        {
            // Unique indexes over nullable columns are filtered (WHERE ... IS NOT NULL) so several NULLs are allowed, as
            // on the other providers.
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
                "IF COL_LENGTH(N'containers', N'filenfs') IS NULL ALTER TABLE containers ADD filenfs BIT NOT NULL DEFAULT 1",
                "IF COL_LENGTH(N'containers', N'filesmb') IS NULL ALTER TABLE containers ADD filesmb BIT NOT NULL DEFAULT 1",
                "IF COL_LENGTH(N'containers', N'filereadonly') IS NULL ALTER TABLE containers ADD filereadonly BIT NOT NULL DEFAULT 0"
            };
        }

        private static List<string> Version7()
        {
            return new List<string>
            {
                "IF OBJECT_ID(N'fileinstances', N'U') IS NULL CREATE TABLE fileinstances (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    guid NVARCHAR(64) NOT NULL,\n    hostkey NVARCHAR(320) NULL,\n    secretencrypted NVARCHAR(512) NOT NULL,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_fileinstances_guid' AND object_id = OBJECT_ID(N'fileinstances')) CREATE UNIQUE INDEX ux_fileinstances_guid ON fileinstances (guid)"
            };
        }

        private static List<string> Version6()
        {
            return new List<string>
            {
                "IF COL_LENGTH(N'tenantfileprotocols', N'smbenabled') IS NULL ALTER TABLE tenantfileprotocols ADD smbenabled BIT NOT NULL DEFAULT 0",
                "IF COL_LENGTH(N'tenantfileprotocols', N'smbaccesskey') IS NULL ALTER TABLE tenantfileprotocols ADD smbaccesskey BIT NOT NULL DEFAULT 0",
                "IF COL_LENGTH(N'tenantfileprotocols', N'smbpassword') IS NULL ALTER TABLE tenantfileprotocols ADD smbpassword BIT NOT NULL DEFAULT 0",
                "IF COL_LENGTH(N'tenantfileprotocols', N'smbkerberos') IS NULL ALTER TABLE tenantfileprotocols ADD smbkerberos BIT NOT NULL DEFAULT 0",
                "IF COL_LENGTH(N'tenantfileprotocols', N'smbencryption') IS NULL ALTER TABLE tenantfileprotocols ADD smbencryption NVARCHAR(16) NOT NULL DEFAULT N'Preferred'",
                "IF COL_LENGTH(N'users', N'smbpasswordencrypted') IS NULL ALTER TABLE users ADD smbpasswordencrypted NVARCHAR(512) NULL",
                "IF COL_LENGTH(N'users', N'smbpasswordsetutc') IS NULL ALTER TABLE users ADD smbpasswordsetutc DATETIME2(7) NULL"
            };
        }

        private static List<string> Version5()
        {
            return new List<string>
            {
                "IF OBJECT_ID(N'tenantfileprotocols', N'U') IS NULL CREATE TABLE tenantfileprotocols (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    tenantguid NVARCHAR(64) NOT NULL,\n    nfsenabled BIT NOT NULL DEFAULT 0,\n    nfstls NVARCHAR(16) NOT NULL,\n    nfskerberos NVARCHAR(16) NOT NULL,\n    nfskerberosminimum NVARCHAR(16) NOT NULL,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_tenantfileprotocols_tenant' AND object_id = OBJECT_ID(N'tenantfileprotocols')) CREATE UNIQUE INDEX ux_tenantfileprotocols_tenant ON tenantfileprotocols (tenantguid)",
                "IF OBJECT_ID(N'posixidcounters', N'U') IS NULL CREATE TABLE posixidcounters (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    tenantguid NVARCHAR(64) NOT NULL,\n    nextid BIGINT NOT NULL,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_posixidcounters_tenant' AND object_id = OBJECT_ID(N'posixidcounters')) CREATE UNIQUE INDEX ux_posixidcounters_tenant ON posixidcounters (tenantguid)",
                "IF OBJECT_ID(N'clientcertificates', N'U') IS NULL CREATE TABLE clientcertificates (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    guid NVARCHAR(64) NOT NULL,\n    tenantguid NVARCHAR(64) NOT NULL,\n    credentialguid NVARCHAR(64) NOT NULL,\n    userguid NVARCHAR(64) NOT NULL,\n    name NVARCHAR(256) NOT NULL,\n    thumbprint NVARCHAR(64) NOT NULL,\n    subject NVARCHAR(1024) NULL,\n    issuer NVARCHAR(1024) NULL,\n    serialnumber NVARCHAR(128) NULL,\n    notbeforeutc DATETIME2(7) NOT NULL,\n    notafterutc DATETIME2(7) NOT NULL,\n    certificatepem NVARCHAR(MAX) NULL,\n    active BIT NOT NULL DEFAULT 1,\n    lastusedutc DATETIME2(7) NULL,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_clientcertificates_guid' AND object_id = OBJECT_ID(N'clientcertificates')) CREATE UNIQUE INDEX ux_clientcertificates_guid ON clientcertificates (guid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_clientcertificates_thumbprint' AND object_id = OBJECT_ID(N'clientcertificates')) CREATE UNIQUE INDEX ux_clientcertificates_thumbprint ON clientcertificates (thumbprint)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_clientcertificates_tenant_created' AND object_id = OBJECT_ID(N'clientcertificates')) CREATE INDEX ix_clientcertificates_tenant_created ON clientcertificates (tenantguid, createdutc, id)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_clientcertificates_credential' AND object_id = OBJECT_ID(N'clientcertificates')) CREATE INDEX ix_clientcertificates_credential ON clientcertificates (tenantguid, credentialguid, createdutc, id)",
                "IF OBJECT_ID(N'kerberosrealms', N'U') IS NULL CREATE TABLE kerberosrealms (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    guid NVARCHAR(64) NOT NULL,\n    tenantguid NVARCHAR(64) NOT NULL,\n    realm NVARCHAR(255) NOT NULL,\n    kdcs NVARCHAR(MAX) NULL,\n    mappingrule NVARCHAR(32) NOT NULL,\n    mappingdomain NVARCHAR(255) NULL,\n    keytabencrypted NVARCHAR(MAX) NULL,\n    keytabentries NVARCHAR(MAX) NULL,\n    keytabuploadedutc DATETIME2(7) NULL,\n    active BIT NOT NULL DEFAULT 1,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_kerberosrealms_guid' AND object_id = OBJECT_ID(N'kerberosrealms')) CREATE UNIQUE INDEX ux_kerberosrealms_guid ON kerberosrealms (guid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_kerberosrealms_realm' AND object_id = OBJECT_ID(N'kerberosrealms')) CREATE UNIQUE INDEX ux_kerberosrealms_realm ON kerberosrealms (realm)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_kerberosrealms_tenant_created' AND object_id = OBJECT_ID(N'kerberosrealms')) CREATE INDEX ix_kerberosrealms_tenant_created ON kerberosrealms (tenantguid, createdutc, id)",
                "IF OBJECT_ID(N'kerberosprincipalmaps', N'U') IS NULL CREATE TABLE kerberosprincipalmaps (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    guid NVARCHAR(64) NOT NULL,\n    tenantguid NVARCHAR(64) NOT NULL,\n    realmguid NVARCHAR(64) NOT NULL,\n    principal NVARCHAR(512) COLLATE Latin1_General_100_BIN2 NOT NULL,\n    userguid NVARCHAR(64) NOT NULL,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_kerberosprincipalmaps_guid' AND object_id = OBJECT_ID(N'kerberosprincipalmaps')) CREATE UNIQUE INDEX ux_kerberosprincipalmaps_guid ON kerberosprincipalmaps (guid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_kerberosprincipalmaps_principal' AND object_id = OBJECT_ID(N'kerberosprincipalmaps')) CREATE UNIQUE INDEX ux_kerberosprincipalmaps_principal ON kerberosprincipalmaps (realmguid, principal)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_kerberosprincipalmaps_realm_created' AND object_id = OBJECT_ID(N'kerberosprincipalmaps')) CREATE INDEX ix_kerberosprincipalmaps_realm_created ON kerberosprincipalmaps (tenantguid, realmguid, createdutc, id)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_kerberosprincipalmaps_user' AND object_id = OBJECT_ID(N'kerberosprincipalmaps')) CREATE INDEX ix_kerberosprincipalmaps_user ON kerberosprincipalmaps (tenantguid, userguid)",
                "IF COL_LENGTH(N'users', N'posixuid') IS NULL ALTER TABLE users ADD posixuid BIGINT NULL",
                "IF COL_LENGTH(N'users', N'posixgid') IS NULL ALTER TABLE users ADD posixgid BIGINT NULL",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_users_tenant_posixuid' AND object_id = OBJECT_ID(N'users')) CREATE INDEX ix_users_tenant_posixuid ON users (tenantguid, posixuid)",
                "IF COL_LENGTH(N'credentials', N'posixuid') IS NULL ALTER TABLE credentials ADD posixuid BIGINT NULL",
                "IF COL_LENGTH(N'credentials', N'posixgid') IS NULL ALTER TABLE credentials ADD posixgid BIGINT NULL",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_credentials_tenant_posixuid' AND object_id = OBJECT_ID(N'credentials')) CREATE INDEX ix_credentials_tenant_posixuid ON credentials (tenantguid, posixuid)"
            };
        }

        private static List<string> Version4()
        {
            // backupownership was created by version 1 and never written, so it is replaced rather than altered.
            return new List<string>
            {
                "IF OBJECT_ID(N'backupownership', N'U') IS NOT NULL DROP TABLE backupownership",
                "IF OBJECT_ID(N'backupownership', N'U') IS NULL CREATE TABLE backupownership (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    guid NVARCHAR(64) NOT NULL,\n    backupid NVARCHAR(64) NOT NULL,\n    tenantguid NVARCHAR(64) NOT NULL,\n    containerguid NVARCHAR(64) NULL,\n    containername NVARCHAR(64) NULL,\n    backendname NVARCHAR(64) NULL,\n    active BIT NOT NULL DEFAULT 1,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_backupownership_guid' AND object_id = OBJECT_ID(N'backupownership')) CREATE UNIQUE INDEX ux_backupownership_guid ON backupownership (guid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_backupownership_backup' AND object_id = OBJECT_ID(N'backupownership')) CREATE UNIQUE INDEX ux_backupownership_backup ON backupownership (backupid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_backupownership_tenant_created' AND object_id = OBJECT_ID(N'backupownership')) CREATE INDEX ix_backupownership_tenant_created ON backupownership (tenantguid, createdutc, id)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_backupownership_tenant_container' AND object_id = OBJECT_ID(N'backupownership')) CREATE INDEX ix_backupownership_tenant_container ON backupownership (tenantguid, containername)",
                "IF OBJECT_ID(N'snapshotownership', N'U') IS NULL CREATE TABLE snapshotownership (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    guid NVARCHAR(64) NOT NULL,\n    snapshotid NVARCHAR(64) NOT NULL,\n    tenantguid NVARCHAR(64) NOT NULL,\n    containerguid NVARCHAR(64) NULL,\n    containername NVARCHAR(64) NULL,\n    backendname NVARCHAR(64) NULL,\n    active BIT NOT NULL DEFAULT 1,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_snapshotownership_guid' AND object_id = OBJECT_ID(N'snapshotownership')) CREATE UNIQUE INDEX ux_snapshotownership_guid ON snapshotownership (guid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_snapshotownership_snapshot' AND object_id = OBJECT_ID(N'snapshotownership')) CREATE UNIQUE INDEX ux_snapshotownership_snapshot ON snapshotownership (snapshotid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_snapshotownership_tenant_created' AND object_id = OBJECT_ID(N'snapshotownership')) CREATE INDEX ix_snapshotownership_tenant_created ON snapshotownership (tenantguid, createdutc, id)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_snapshotownership_tenant_container' AND object_id = OBJECT_ID(N'snapshotownership')) CREATE INDEX ix_snapshotownership_tenant_container ON snapshotownership (tenantguid, containername)"
            };
        }

        private static List<string> Version3()
        {
            return new List<string>
            {
                "IF OBJECT_ID(N'protectionpolicypublications', N'U') IS NULL CREATE TABLE protectionpolicypublications (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    guid NVARCHAR(64) NOT NULL,\n    policyguid NVARCHAR(64) NOT NULL,\n    tenantguid NVARCHAR(64) NOT NULL,\n    active BIT NOT NULL DEFAULT 1,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_ppp_guid' AND object_id = OBJECT_ID(N'protectionpolicypublications')) CREATE UNIQUE INDEX ux_ppp_guid ON protectionpolicypublications (guid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_ppp_policy_tenant' AND object_id = OBJECT_ID(N'protectionpolicypublications')) CREATE UNIQUE INDEX ux_ppp_policy_tenant ON protectionpolicypublications (policyguid, tenantguid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_ppp_tenant' AND object_id = OBJECT_ID(N'protectionpolicypublications')) CREATE INDEX ix_ppp_tenant ON protectionpolicypublications (tenantguid, policyguid)"
            };
        }

        private static List<string> Version2()
        {
            return new List<string>
            {
                "IF COL_LENGTH(N'auditrecords', N'details') IS NULL ALTER TABLE auditrecords ADD details NVARCHAR(MAX) NULL"
            };
        }

        private static List<string> Version1()
        {
            return new List<string>
            {
                "IF OBJECT_ID(N'accounts', N'U') IS NULL CREATE TABLE accounts (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    guid NVARCHAR(64) NOT NULL,\n    name NVARCHAR(256) NOT NULL,\n    isprotected BIT NOT NULL DEFAULT 0,\n    active BIT NOT NULL DEFAULT 1,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_accounts_guid' AND object_id = OBJECT_ID(N'accounts')) CREATE UNIQUE INDEX ux_accounts_guid ON accounts (guid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_accounts_created' AND object_id = OBJECT_ID(N'accounts')) CREATE INDEX ix_accounts_created ON accounts (createdutc, id)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_accounts_name' AND object_id = OBJECT_ID(N'accounts')) CREATE INDEX ix_accounts_name ON accounts (name, id)",
                "IF OBJECT_ID(N'tenants', N'U') IS NULL CREATE TABLE tenants (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    guid NVARCHAR(64) NOT NULL,\n    accountguid NVARCHAR(64) NULL,\n    parentguid NVARCHAR(64) NULL,\n    name NVARCHAR(256) NOT NULL,\n    region NVARCHAR(64) NULL,\n    s3basedomain NVARCHAR(256) NULL,\n    restbasedomain NVARCHAR(256) NULL,\n    isprotected BIT NOT NULL DEFAULT 0,\n    active BIT NOT NULL DEFAULT 1,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_tenants_guid' AND object_id = OBJECT_ID(N'tenants')) CREATE UNIQUE INDEX ux_tenants_guid ON tenants (guid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_tenants_created' AND object_id = OBJECT_ID(N'tenants')) CREATE INDEX ix_tenants_created ON tenants (createdutc, id)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_tenants_name' AND object_id = OBJECT_ID(N'tenants')) CREATE INDEX ix_tenants_name ON tenants (name, id)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_tenants_account' AND object_id = OBJECT_ID(N'tenants')) CREATE INDEX ix_tenants_account ON tenants (accountguid)",
                "IF OBJECT_ID(N'admins', N'U') IS NULL CREATE TABLE admins (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    guid NVARCHAR(64) NOT NULL,\n    accountguid NVARCHAR(64) NULL,\n    firstname NVARCHAR(128) NOT NULL,\n    lastname NVARCHAR(128) NOT NULL,\n    email NVARCHAR(256) NOT NULL,\n    passwordsha256 NVARCHAR(128) NOT NULL,\n    passwordsalt NVARCHAR(64) NOT NULL,\n    passwordalgorithm NVARCHAR(32) NOT NULL,\n    telephone NVARCHAR(64) NULL,\n    additionaldata NVARCHAR(MAX) NULL,\n    isprotected BIT NOT NULL DEFAULT 0,\n    active BIT NOT NULL DEFAULT 1,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_admins_guid' AND object_id = OBJECT_ID(N'admins')) CREATE UNIQUE INDEX ux_admins_guid ON admins (guid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_admins_email' AND object_id = OBJECT_ID(N'admins')) CREATE UNIQUE INDEX ux_admins_email ON admins (email)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_admins_created' AND object_id = OBJECT_ID(N'admins')) CREATE INDEX ix_admins_created ON admins (createdutc, id)",
                "IF OBJECT_ID(N'users', N'U') IS NULL CREATE TABLE users (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    guid NVARCHAR(64) NOT NULL,\n    tenantguid NVARCHAR(64) NOT NULL,\n    firstname NVARCHAR(128) NOT NULL,\n    lastname NVARCHAR(128) NOT NULL,\n    email NVARCHAR(256) NOT NULL,\n    passwordsha256 NVARCHAR(128) NOT NULL,\n    passwordsalt NVARCHAR(64) NOT NULL,\n    passwordalgorithm NVARCHAR(32) NOT NULL,\n    isadmin BIT NOT NULL DEFAULT 0,\n    istenantadmin BIT NOT NULL DEFAULT 0,\n    isprotected BIT NOT NULL DEFAULT 0,\n    active BIT NOT NULL DEFAULT 1,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_users_guid' AND object_id = OBJECT_ID(N'users')) CREATE UNIQUE INDEX ux_users_guid ON users (guid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_users_tenant_email' AND object_id = OBJECT_ID(N'users')) CREATE UNIQUE INDEX ux_users_tenant_email ON users (tenantguid, email)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_users_tenant_created' AND object_id = OBJECT_ID(N'users')) CREATE INDEX ix_users_tenant_created ON users (tenantguid, createdutc, id)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_users_tenant_email' AND object_id = OBJECT_ID(N'users')) CREATE INDEX ix_users_tenant_email ON users (tenantguid, email, id)",
                "IF OBJECT_ID(N'credentials', N'U') IS NULL CREATE TABLE credentials (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    guid NVARCHAR(64) NOT NULL,\n    tenantguid NVARCHAR(64) NOT NULL,\n    userguid NVARCHAR(64) NULL,\n    name NVARCHAR(256) NOT NULL,\n    accesskey NVARCHAR(64) NOT NULL,\n    secretkeyencrypted NVARCHAR(MAX) NOT NULL,\n    secretkeylast4 NVARCHAR(8) NOT NULL,\n    authmode NVARCHAR(32) NOT NULL,\n    lastusedutc DATETIME2(7) NULL,\n    expiresutc DATETIME2(7) NULL,\n    isprotected BIT NOT NULL DEFAULT 0,\n    active BIT NOT NULL DEFAULT 1,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_credentials_guid' AND object_id = OBJECT_ID(N'credentials')) CREATE UNIQUE INDEX ux_credentials_guid ON credentials (guid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_credentials_accesskey' AND object_id = OBJECT_ID(N'credentials')) CREATE UNIQUE INDEX ux_credentials_accesskey ON credentials (accesskey)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_credentials_tenant_accesskey' AND object_id = OBJECT_ID(N'credentials')) CREATE UNIQUE INDEX ux_credentials_tenant_accesskey ON credentials (tenantguid, accesskey)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_credentials_tenant_created' AND object_id = OBJECT_ID(N'credentials')) CREATE INDEX ix_credentials_tenant_created ON credentials (tenantguid, createdutc, id)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_credentials_tenant_name' AND object_id = OBJECT_ID(N'credentials')) CREATE INDEX ix_credentials_tenant_name ON credentials (tenantguid, name, id)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_credentials_tenant_user' AND object_id = OBJECT_ID(N'credentials')) CREATE INDEX ix_credentials_tenant_user ON credentials (tenantguid, userguid)",
                "IF OBJECT_ID(N'authsessions', N'U') IS NULL CREATE TABLE authsessions (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    guid NVARCHAR(64) NOT NULL,\n    tenantguid NVARCHAR(64) NULL,\n    accountguid NVARCHAR(64) NULL,\n    administratorguid NVARCHAR(64) NULL,\n    userguid NVARCHAR(64) NULL,\n    credentialguid NVARCHAR(64) NULL,\n    principaltype NVARCHAR(32) NOT NULL,\n    authscheme NVARCHAR(32) NOT NULL,\n    tokenid NVARCHAR(64) NOT NULL,\n    sourceip NVARCHAR(64) NULL,\n    useragent NVARCHAR(512) NULL,\n    expiresutc DATETIME2(7) NOT NULL,\n    lastusedutc DATETIME2(7) NULL,\n    revokedutc DATETIME2(7) NULL,\n    revocationreason NVARCHAR(512) NULL,\n    isprotected BIT NOT NULL DEFAULT 0,\n    active BIT NOT NULL DEFAULT 1,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_authsessions_guid' AND object_id = OBJECT_ID(N'authsessions')) CREATE UNIQUE INDEX ux_authsessions_guid ON authsessions (guid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_authsessions_tokenid' AND object_id = OBJECT_ID(N'authsessions')) CREATE UNIQUE INDEX ux_authsessions_tokenid ON authsessions (tokenid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_authsessions_tenant_created' AND object_id = OBJECT_ID(N'authsessions')) CREATE INDEX ix_authsessions_tenant_created ON authsessions (tenantguid, createdutc, id)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_authsessions_user' AND object_id = OBJECT_ID(N'authsessions')) CREATE INDEX ix_authsessions_user ON authsessions (tenantguid, userguid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_authsessions_credential' AND object_id = OBJECT_ID(N'authsessions')) CREATE INDEX ix_authsessions_credential ON authsessions (tenantguid, credentialguid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_authsessions_expires' AND object_id = OBJECT_ID(N'authsessions')) CREATE INDEX ix_authsessions_expires ON authsessions (expiresutc)",
                "IF OBJECT_ID(N'userroles', N'U') IS NULL CREATE TABLE userroles (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    guid NVARCHAR(64) NOT NULL,\n    tenantguid NVARCHAR(64) NULL,\n    name NVARCHAR(128) NOT NULL,\n    description NVARCHAR(512) NULL,\n    isbuiltin BIT NOT NULL DEFAULT 0,\n    isprotected BIT NOT NULL DEFAULT 0,\n    active BIT NOT NULL DEFAULT 1,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_userroles_guid' AND object_id = OBJECT_ID(N'userroles')) CREATE UNIQUE INDEX ux_userroles_guid ON userroles (guid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_userroles_tenant_created' AND object_id = OBJECT_ID(N'userroles')) CREATE INDEX ix_userroles_tenant_created ON userroles (tenantguid, createdutc, id)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_userroles_tenant_name' AND object_id = OBJECT_ID(N'userroles')) CREATE INDEX ix_userroles_tenant_name ON userroles (tenantguid, name, id)",
                "IF OBJECT_ID(N'userroleassignments', N'U') IS NULL CREATE TABLE userroleassignments (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    guid NVARCHAR(64) NOT NULL,\n    tenantguid NVARCHAR(64) NOT NULL,\n    userguid NVARCHAR(64) NOT NULL,\n    roleguid NVARCHAR(64) NULL,\n    rolename NVARCHAR(128) NULL,\n    resourcescope NVARCHAR(32) NOT NULL,\n    resourceguid NVARCHAR(64) NULL,\n    inheritstochildren BIT NOT NULL DEFAULT 1,\n    isprotected BIT NOT NULL DEFAULT 0,\n    active BIT NOT NULL DEFAULT 1,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_userroleassignments_guid' AND object_id = OBJECT_ID(N'userroleassignments')) CREATE UNIQUE INDEX ux_userroleassignments_guid ON userroleassignments (guid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_ura_tenant_created' AND object_id = OBJECT_ID(N'userroleassignments')) CREATE INDEX ix_ura_tenant_created ON userroleassignments (tenantguid, createdutc, id)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_ura_tenant_user' AND object_id = OBJECT_ID(N'userroleassignments')) CREATE INDEX ix_ura_tenant_user ON userroleassignments (tenantguid, userguid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_ura_tenant_role' AND object_id = OBJECT_ID(N'userroleassignments')) CREATE INDEX ix_ura_tenant_role ON userroleassignments (tenantguid, roleguid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_ura_tenant_resource' AND object_id = OBJECT_ID(N'userroleassignments')) CREATE INDEX ix_ura_tenant_resource ON userroleassignments (tenantguid, resourceguid)",
                "IF OBJECT_ID(N'userrolemaps', N'U') IS NULL CREATE TABLE userrolemaps (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    guid NVARCHAR(64) NOT NULL,\n    tenantguid NVARCHAR(64) NOT NULL,\n    userguid NVARCHAR(64) NOT NULL,\n    roleguid NVARCHAR(64) NOT NULL,\n    isprotected BIT NOT NULL DEFAULT 0,\n    active BIT NOT NULL DEFAULT 1,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_userrolemaps_guid' AND object_id = OBJECT_ID(N'userrolemaps')) CREATE UNIQUE INDEX ux_userrolemaps_guid ON userrolemaps (guid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_urm_tenant_created' AND object_id = OBJECT_ID(N'userrolemaps')) CREATE INDEX ix_urm_tenant_created ON userrolemaps (tenantguid, createdutc, id)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_urm_tenant_user' AND object_id = OBJECT_ID(N'userrolemaps')) CREATE INDEX ix_urm_tenant_user ON userrolemaps (tenantguid, userguid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_urm_tenant_role' AND object_id = OBJECT_ID(N'userrolemaps')) CREATE INDEX ix_urm_tenant_role ON userrolemaps (tenantguid, roleguid)",
                "IF OBJECT_ID(N'credentialscopeassignments', N'U') IS NULL CREATE TABLE credentialscopeassignments (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    guid NVARCHAR(64) NOT NULL,\n    tenantguid NVARCHAR(64) NOT NULL,\n    credentialguid NVARCHAR(64) NOT NULL,\n    roleguid NVARCHAR(64) NULL,\n    rolename NVARCHAR(128) NULL,\n    resourcescope NVARCHAR(32) NOT NULL,\n    resourceguid NVARCHAR(64) NULL,\n    isprotected BIT NOT NULL DEFAULT 0,\n    active BIT NOT NULL DEFAULT 1,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_credentialscopeassignments_guid' AND object_id = OBJECT_ID(N'credentialscopeassignments')) CREATE UNIQUE INDEX ux_credentialscopeassignments_guid ON credentialscopeassignments (guid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_csa_tenant_created' AND object_id = OBJECT_ID(N'credentialscopeassignments')) CREATE INDEX ix_csa_tenant_created ON credentialscopeassignments (tenantguid, createdutc, id)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_csa_tenant_credential' AND object_id = OBJECT_ID(N'credentialscopeassignments')) CREATE INDEX ix_csa_tenant_credential ON credentialscopeassignments (tenantguid, credentialguid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_csa_tenant_resource' AND object_id = OBJECT_ID(N'credentialscopeassignments')) CREATE INDEX ix_csa_tenant_resource ON credentialscopeassignments (tenantguid, resourceguid)",
                "IF OBJECT_ID(N'credentialscopeoperations', N'U') IS NULL CREATE TABLE credentialscopeoperations (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    guid NVARCHAR(64) NOT NULL,\n    tenantguid NVARCHAR(64) NOT NULL,\n    assignmentguid NVARCHAR(64) NOT NULL,\n    operationtype NVARCHAR(32) NOT NULL,\n    isprotected BIT NOT NULL DEFAULT 0,\n    active BIT NOT NULL DEFAULT 1,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_credentialscopeoperations_guid' AND object_id = OBJECT_ID(N'credentialscopeoperations')) CREATE UNIQUE INDEX ux_credentialscopeoperations_guid ON credentialscopeoperations (guid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_cso' AND object_id = OBJECT_ID(N'credentialscopeoperations')) CREATE UNIQUE INDEX ux_cso ON credentialscopeoperations (tenantguid, assignmentguid, operationtype)",
                "IF OBJECT_ID(N'credentialscoperesourcetypes', N'U') IS NULL CREATE TABLE credentialscoperesourcetypes (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    guid NVARCHAR(64) NOT NULL,\n    tenantguid NVARCHAR(64) NOT NULL,\n    assignmentguid NVARCHAR(64) NOT NULL,\n    resourcetype NVARCHAR(64) NOT NULL,\n    isprotected BIT NOT NULL DEFAULT 0,\n    active BIT NOT NULL DEFAULT 1,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_credentialscoperesourcetypes_guid' AND object_id = OBJECT_ID(N'credentialscoperesourcetypes')) CREATE UNIQUE INDEX ux_credentialscoperesourcetypes_guid ON credentialscoperesourcetypes (guid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_csr' AND object_id = OBJECT_ID(N'credentialscoperesourcetypes')) CREATE UNIQUE INDEX ux_csr ON credentialscoperesourcetypes (tenantguid, assignmentguid, resourcetype)",
                "IF OBJECT_ID(N'permissions', N'U') IS NULL CREATE TABLE permissions (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    guid NVARCHAR(64) NOT NULL,\n    tenantguid NVARCHAR(64) NULL,\n    name NVARCHAR(256) NOT NULL,\n    permissiontype NVARCHAR(16) NOT NULL,\n    isprotected BIT NOT NULL DEFAULT 0,\n    active BIT NOT NULL DEFAULT 1,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_permissions_guid' AND object_id = OBJECT_ID(N'permissions')) CREATE UNIQUE INDEX ux_permissions_guid ON permissions (guid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_permissions_tenant_created' AND object_id = OBJECT_ID(N'permissions')) CREATE INDEX ix_permissions_tenant_created ON permissions (tenantguid, createdutc, id)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_permissions_tenant_name' AND object_id = OBJECT_ID(N'permissions')) CREATE INDEX ix_permissions_tenant_name ON permissions (tenantguid, name, id)",
                "IF OBJECT_ID(N'permissionresourcetypes', N'U') IS NULL CREATE TABLE permissionresourcetypes (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    guid NVARCHAR(64) NOT NULL,\n    tenantguid NVARCHAR(64) NULL,\n    permissionguid NVARCHAR(64) NOT NULL,\n    resourcetype NVARCHAR(64) NOT NULL,\n    isprotected BIT NOT NULL DEFAULT 0,\n    active BIT NOT NULL DEFAULT 1,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_permissionresourcetypes_guid' AND object_id = OBJECT_ID(N'permissionresourcetypes')) CREATE UNIQUE INDEX ux_permissionresourcetypes_guid ON permissionresourcetypes (guid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_prt' AND object_id = OBJECT_ID(N'permissionresourcetypes')) CREATE UNIQUE INDEX ux_prt ON permissionresourcetypes (permissionguid, resourcetype)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_prt_tenant' AND object_id = OBJECT_ID(N'permissionresourcetypes')) CREATE INDEX ix_prt_tenant ON permissionresourcetypes (tenantguid, permissionguid)",
                "IF OBJECT_ID(N'permissionoperationtypes', N'U') IS NULL CREATE TABLE permissionoperationtypes (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    guid NVARCHAR(64) NOT NULL,\n    tenantguid NVARCHAR(64) NULL,\n    permissionguid NVARCHAR(64) NOT NULL,\n    operationtype NVARCHAR(32) NOT NULL,\n    isprotected BIT NOT NULL DEFAULT 0,\n    active BIT NOT NULL DEFAULT 1,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_permissionoperationtypes_guid' AND object_id = OBJECT_ID(N'permissionoperationtypes')) CREATE UNIQUE INDEX ux_permissionoperationtypes_guid ON permissionoperationtypes (guid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_pot' AND object_id = OBJECT_ID(N'permissionoperationtypes')) CREATE UNIQUE INDEX ux_pot ON permissionoperationtypes (permissionguid, operationtype)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_pot_tenant' AND object_id = OBJECT_ID(N'permissionoperationtypes')) CREATE INDEX ix_pot_tenant ON permissionoperationtypes (tenantguid, permissionguid)",
                "IF OBJECT_ID(N'rolepermissionmaps', N'U') IS NULL CREATE TABLE rolepermissionmaps (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    guid NVARCHAR(64) NOT NULL,\n    tenantguid NVARCHAR(64) NULL,\n    roleguid NVARCHAR(64) NOT NULL,\n    permissionguid NVARCHAR(64) NOT NULL,\n    isprotected BIT NOT NULL DEFAULT 0,\n    active BIT NOT NULL DEFAULT 1,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_rolepermissionmaps_guid' AND object_id = OBJECT_ID(N'rolepermissionmaps')) CREATE UNIQUE INDEX ux_rolepermissionmaps_guid ON rolepermissionmaps (guid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_rpm_tenant_created' AND object_id = OBJECT_ID(N'rolepermissionmaps')) CREATE INDEX ix_rpm_tenant_created ON rolepermissionmaps (tenantguid, createdutc, id)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_rpm_role' AND object_id = OBJECT_ID(N'rolepermissionmaps')) CREATE INDEX ix_rpm_role ON rolepermissionmaps (roleguid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_rpm_permission' AND object_id = OBJECT_ID(N'rolepermissionmaps')) CREATE INDEX ix_rpm_permission ON rolepermissionmaps (permissionguid)",
                "IF OBJECT_ID(N'auditrecords', N'U') IS NULL CREATE TABLE auditrecords (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    guid NVARCHAR(64) NOT NULL,\n    eventtype NVARCHAR(64) NOT NULL,\n    requestid NVARCHAR(64) NULL,\n    correlationid NVARCHAR(128) NULL,\n    traceid NVARCHAR(64) NULL,\n    protocol NVARCHAR(16) NULL,\n    authscheme NVARCHAR(32) NULL,\n    principaltype NVARCHAR(32) NULL,\n    principalguid NVARCHAR(64) NULL,\n    sessionguid NVARCHAR(64) NULL,\n    tenantguid NVARCHAR(64) NULL,\n    resourceguid NVARCHAR(64) NULL,\n    userguid NVARCHAR(64) NULL,\n    credentialguid NVARCHAR(64) NULL,\n    requesttype NVARCHAR(64) NULL,\n    httpmethod NVARCHAR(16) NULL,\n    urlpath NVARCHAR(2048) NULL,\n    sourceip NVARCHAR(64) NULL,\n    authenticationresult NVARCHAR(32) NULL,\n    authorizationresult NVARCHAR(32) NULL,\n    denialreason NVARCHAR(1024) NULL,\n    bypassreason NVARCHAR(1024) NULL,\n    requiredpermission NVARCHAR(64) NULL,\n    resourcetype NVARCHAR(64) NULL,\n    statuscode INT NULL,\n    statusdescription NVARCHAR(256) NULL,\n    active BIT NOT NULL DEFAULT 1,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_auditrecords_guid' AND object_id = OBJECT_ID(N'auditrecords')) CREATE UNIQUE INDEX ux_auditrecords_guid ON auditrecords (guid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_audit_tenant_created' AND object_id = OBJECT_ID(N'auditrecords')) CREATE INDEX ix_audit_tenant_created ON auditrecords (tenantguid, createdutc, id)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_audit_created' AND object_id = OBJECT_ID(N'auditrecords')) CREATE INDEX ix_audit_created ON auditrecords (createdutc, id)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_audit_tenant_event' AND object_id = OBJECT_ID(N'auditrecords')) CREATE INDEX ix_audit_tenant_event ON auditrecords (tenantguid, eventtype, createdutc)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_audit_principal' AND object_id = OBJECT_ID(N'auditrecords')) CREATE INDEX ix_audit_principal ON auditrecords (tenantguid, principalguid)",
                "IF OBJECT_ID(N'requesthistory', N'U') IS NULL CREATE TABLE requesthistory (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    guid NVARCHAR(64) NOT NULL,\n    tenantguid NVARCHAR(64) NULL,\n    userguid NVARCHAR(64) NULL,\n    principalname NVARCHAR(256) NULL,\n    protocol NVARCHAR(16) NOT NULL,\n    method NVARCHAR(16) NOT NULL,\n    path NVARCHAR(2048) NOT NULL,\n    url NVARCHAR(MAX) NOT NULL,\n    statuscode INT NOT NULL DEFAULT 0,\n    durationms FLOAT NOT NULL DEFAULT 0,\n    sourceip NVARCHAR(64) NULL,\n    requestbody NVARCHAR(MAX) NULL,\n    requestbodybytes BIGINT NOT NULL DEFAULT 0,\n    requestbodytruncated BIT NOT NULL DEFAULT 0,\n    responsebody NVARCHAR(MAX) NULL,\n    responsebodybytes BIGINT NOT NULL DEFAULT 0,\n    responsebodytruncated BIT NOT NULL DEFAULT 0,\n    completedutc DATETIME2(7) NULL,\n    active BIT NOT NULL DEFAULT 1,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_requesthistory_guid' AND object_id = OBJECT_ID(N'requesthistory')) CREATE UNIQUE INDEX ux_requesthistory_guid ON requesthistory (guid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_rh_tenant_created' AND object_id = OBJECT_ID(N'requesthistory')) CREATE INDEX ix_rh_tenant_created ON requesthistory (tenantguid, createdutc, id)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_rh_created' AND object_id = OBJECT_ID(N'requesthistory')) CREATE INDEX ix_rh_created ON requesthistory (createdutc, id)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_rh_tenant_status' AND object_id = OBJECT_ID(N'requesthistory')) CREATE INDEX ix_rh_tenant_status ON requesthistory (tenantguid, statuscode, createdutc)",
                "IF OBJECT_ID(N'requesthistoryheaders', N'U') IS NULL CREATE TABLE requesthistoryheaders (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    requestguid NVARCHAR(64) NOT NULL,\n    tenantguid NVARCHAR(64) NULL,\n    direction NVARCHAR(16) NOT NULL,\n    name NVARCHAR(256) NOT NULL,\n    value NVARCHAR(MAX) NULL,\n    createdutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_rhh_request' AND object_id = OBJECT_ID(N'requesthistoryheaders')) CREATE INDEX ix_rhh_request ON requesthistoryheaders (requestguid)",
                "IF OBJECT_ID(N'requestnonces', N'U') IS NULL CREATE TABLE requestnonces (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    tenantguid NVARCHAR(64) NOT NULL,\n    accesskey NVARCHAR(64) NOT NULL,\n    nonce NVARCHAR(128) NOT NULL,\n    expiresutc DATETIME2(7) NOT NULL,\n    createdutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_nonces' AND object_id = OBJECT_ID(N'requestnonces')) CREATE UNIQUE INDEX ux_nonces ON requestnonces (tenantguid, accesskey, nonce)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_nonces_expires' AND object_id = OBJECT_ID(N'requestnonces')) CREATE INDEX ix_nonces_expires ON requestnonces (expiresutc)",
                "IF OBJECT_ID(N'containers', N'U') IS NULL CREATE TABLE containers (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    guid NVARCHAR(64) NOT NULL,\n    tenantguid NVARCHAR(64) NOT NULL,\n    name NVARCHAR(64) NOT NULL,\n    backendname NVARCHAR(64) NOT NULL,\n    createdbyguid NVARCHAR(64) NULL,\n    state NVARCHAR(16) NOT NULL,\n    active BIT NOT NULL DEFAULT 1,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_containers_guid' AND object_id = OBJECT_ID(N'containers')) CREATE UNIQUE INDEX ux_containers_guid ON containers (guid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_containers_tenant_name' AND object_id = OBJECT_ID(N'containers')) CREATE UNIQUE INDEX ux_containers_tenant_name ON containers (tenantguid, name)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_containers_backend' AND object_id = OBJECT_ID(N'containers')) CREATE UNIQUE INDEX ux_containers_backend ON containers (backendname)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_containers_tenant_created' AND object_id = OBJECT_ID(N'containers')) CREATE INDEX ix_containers_tenant_created ON containers (tenantguid, createdutc, id)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_containers_tenant_name' AND object_id = OBJECT_ID(N'containers')) CREATE INDEX ix_containers_tenant_name ON containers (tenantguid, name, id)",
                "IF OBJECT_ID(N'containerrespindexes', N'U') IS NULL CREATE TABLE containerrespindexes (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    guid NVARCHAR(64) NOT NULL,\n    tenantguid NVARCHAR(64) NOT NULL,\n    respindex INT NOT NULL,\n    containerguid NVARCHAR(64) NOT NULL,\n    active BIT NOT NULL DEFAULT 1,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_containerrespindexes_guid' AND object_id = OBJECT_ID(N'containerrespindexes')) CREATE UNIQUE INDEX ux_containerrespindexes_guid ON containerrespindexes (guid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_cri_tenant_index' AND object_id = OBJECT_ID(N'containerrespindexes')) CREATE UNIQUE INDEX ux_cri_tenant_index ON containerrespindexes (tenantguid, respindex)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_cri_container' AND object_id = OBJECT_ID(N'containerrespindexes')) CREATE INDEX ix_cri_container ON containerrespindexes (tenantguid, containerguid)",
                "IF OBJECT_ID(N'backupownership', N'U') IS NULL CREATE TABLE backupownership (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    guid NVARCHAR(64) NOT NULL,\n    backupid NVARCHAR(64) NOT NULL,\n    tenantguid NVARCHAR(64) NOT NULL,\n    containerguid NVARCHAR(64) NULL,\n    active BIT NOT NULL DEFAULT 1,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_backupownership_guid' AND object_id = OBJECT_ID(N'backupownership')) CREATE UNIQUE INDEX ux_backupownership_guid ON backupownership (guid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_backupownership_backup' AND object_id = OBJECT_ID(N'backupownership')) CREATE UNIQUE INDEX ux_backupownership_backup ON backupownership (backupid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_backupownership_tenant_created' AND object_id = OBJECT_ID(N'backupownership')) CREATE INDEX ix_backupownership_tenant_created ON backupownership (tenantguid, createdutc, id)",
                "IF OBJECT_ID(N'mcpsessions', N'U') IS NULL CREATE TABLE mcpsessions (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    guid NVARCHAR(64) NOT NULL,\n    mcpsessionid NVARCHAR(128) NOT NULL,\n    tenantguid NVARCHAR(64) NOT NULL,\n    principaltype NVARCHAR(32) NOT NULL,\n    principalguid NVARCHAR(64) NOT NULL,\n    sessionguid NVARCHAR(64) NULL,\n    expiresutc DATETIME2(7) NOT NULL,\n    active BIT NOT NULL DEFAULT 1,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_mcpsessions_guid' AND object_id = OBJECT_ID(N'mcpsessions')) CREATE UNIQUE INDEX ux_mcpsessions_guid ON mcpsessions (guid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_mcpsessions_id' AND object_id = OBJECT_ID(N'mcpsessions')) CREATE UNIQUE INDEX ux_mcpsessions_id ON mcpsessions (mcpsessionid)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_mcpsessions_tenant' AND object_id = OBJECT_ID(N'mcpsessions')) CREATE INDEX ix_mcpsessions_tenant ON mcpsessions (tenantguid, createdutc, id)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_mcpsessions_expires' AND object_id = OBJECT_ID(N'mcpsessions')) CREATE INDEX ix_mcpsessions_expires ON mcpsessions (expiresutc)",
                "IF OBJECT_ID(N'leases', N'U') IS NULL CREATE TABLE leases (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    name NVARCHAR(64) NOT NULL,\n    holder NVARCHAR(128) NOT NULL,\n    expiresutc DATETIME2(7) NOT NULL,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_leases_name' AND object_id = OBJECT_ID(N'leases')) CREATE UNIQUE INDEX ux_leases_name ON leases (name)",
                "IF OBJECT_ID(N'authzversion', N'U') IS NULL CREATE TABLE authzversion (\n    id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,\n    scope NVARCHAR(64) NOT NULL,\n    version BIGINT NOT NULL DEFAULT 0,\n    createdutc DATETIME2(7) NOT NULL,\n    lastupdateutc DATETIME2(7) NOT NULL\n)",
                "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ux_authzversion_scope' AND object_id = OBJECT_ID(N'authzversion')) CREATE UNIQUE INDEX ux_authzversion_scope ON authzversion (scope)"
            };
        }
    }
}
