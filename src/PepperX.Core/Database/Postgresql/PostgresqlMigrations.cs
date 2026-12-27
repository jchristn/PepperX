namespace PepperX.Core.Database.Postgresql
{
    using System.Collections.Generic;

    /// <summary>
    /// The ordered set of PostgreSQL schema migrations for PepperX.
    /// </summary>
    public static class PostgresqlMigrations
    {
        #region Public-Methods

        /// <summary>
        /// Return all migrations in ascending version order.
        /// </summary>
        /// <returns>Migrations.</returns>
        public static IReadOnlyList<SchemaMigration> All()
        {
            return new List<SchemaMigration>
            {
                new SchemaMigration(1, "Initial schema", new List<string>
                {
                    @"CREATE TABLE IF NOT EXISTS containers (
                        id varchar(64) PRIMARY KEY,
                        name varchar(255) NOT NULL UNIQUE,
                        tags jsonb NOT NULL DEFAULT '{}',
                        object_count bigint NOT NULL DEFAULT 0,
                        total_bytes bigint NOT NULL DEFAULT 0,
                        created_utc timestamptz NOT NULL DEFAULT now(),
                        last_update_utc timestamptz NOT NULL DEFAULT now()
                    );",

                    @"CREATE TABLE IF NOT EXISTS extents (
                        id varchar(64) PRIMARY KEY,
                        container_id varchar(64) NOT NULL REFERENCES containers(id),
                        object_key varchar(1024) NOT NULL,
                        state varchar(16) NOT NULL,
                        size_bytes bigint NOT NULL,
                        sha256 varchar(64) NOT NULL,
                        content_type varchar(255),
                        storage_driver varchar(32) NOT NULL,
                        storage_location text NOT NULL,
                        has_metadata_object boolean NOT NULL DEFAULT false,
                        created_utc timestamptz NOT NULL DEFAULT now(),
                        last_update_utc timestamptz NOT NULL DEFAULT now()
                    );",

                    @"CREATE UNIQUE INDEX IF NOT EXISTS ux_extents_active_key ON extents (container_id, object_key) WHERE state = 'Active';",
                    @"CREATE INDEX IF NOT EXISTS ix_extents_container_state_created ON extents (container_id, state, created_utc DESC);",
                    @"CREATE INDEX IF NOT EXISTS ix_extents_container_state_key ON extents (container_id, state, object_key text_pattern_ops);",
                    @"CREATE INDEX IF NOT EXISTS ix_extents_state ON extents (state);",

                    @"CREATE TABLE IF NOT EXISTS extent_labels (
                        id bigserial PRIMARY KEY,
                        extent_id varchar(64) NOT NULL REFERENCES extents(id) ON DELETE CASCADE,
                        container_id varchar(64) NOT NULL,
                        label varchar(512) NOT NULL
                    );",
                    @"CREATE INDEX IF NOT EXISTS ix_extent_labels_lookup ON extent_labels (container_id, label, extent_id);",
                    @"CREATE INDEX IF NOT EXISTS ix_extent_labels_extent ON extent_labels (extent_id);",
                    @"CREATE INDEX IF NOT EXISTS ix_extent_labels_lower ON extent_labels (container_id, lower(label), extent_id);",

                    @"CREATE TABLE IF NOT EXISTS extent_tags (
                        id bigserial PRIMARY KEY,
                        extent_id varchar(64) NOT NULL REFERENCES extents(id) ON DELETE CASCADE,
                        container_id varchar(64) NOT NULL,
                        tag_key varchar(512) NOT NULL,
                        tag_value text NOT NULL
                    );",
                    @"CREATE INDEX IF NOT EXISTS ix_extent_tags_lookup ON extent_tags (container_id, tag_key, tag_value, extent_id);",
                    @"CREATE INDEX IF NOT EXISTS ix_extent_tags_extent ON extent_tags (extent_id);",
                    @"CREATE INDEX IF NOT EXISTS ix_extent_tags_lower ON extent_tags (container_id, lower(tag_key), lower(tag_value), extent_id);",

                    @"CREATE TABLE IF NOT EXISTS extent_read_leases (
                        id varchar(64) PRIMARY KEY,
                        extent_id varchar(64) NOT NULL,
                        node_id varchar(64) NOT NULL,
                        acquired_utc timestamptz NOT NULL DEFAULT now(),
                        expires_utc timestamptz NOT NULL
                    );",
                    @"CREATE INDEX IF NOT EXISTS ix_leases_extent_expires ON extent_read_leases (extent_id, expires_utc);",
                    @"CREATE INDEX IF NOT EXISTS ix_leases_node ON extent_read_leases (node_id);",

                    @"CREATE TABLE IF NOT EXISTS nodes (
                        id varchar(64) PRIMARY KEY,
                        hostname text,
                        started_utc timestamptz NOT NULL DEFAULT now(),
                        last_heartbeat_utc timestamptz NOT NULL DEFAULT now(),
                        created_utc timestamptz NOT NULL DEFAULT now()
                    );",
                    @"CREATE INDEX IF NOT EXISTS ix_nodes_heartbeat ON nodes (last_heartbeat_utc);",

                    @"CREATE TABLE IF NOT EXISTS request_history (
                        id varchar(64) PRIMARY KEY,
                        method varchar(16) NOT NULL,
                        path text NOT NULL,
                        url text NOT NULL,
                        status_code int NOT NULL,
                        duration_ms double precision NOT NULL,
                        source_ip varchar(64),
                        request_headers jsonb NOT NULL DEFAULT '{}',
                        request_body text,
                        request_body_bytes bigint NOT NULL DEFAULT 0,
                        request_body_truncated boolean NOT NULL DEFAULT false,
                        response_headers jsonb NOT NULL DEFAULT '{}',
                        response_body text,
                        response_body_bytes bigint NOT NULL DEFAULT 0,
                        response_body_truncated boolean NOT NULL DEFAULT false,
                        created_utc timestamptz NOT NULL DEFAULT now(),
                        completed_utc timestamptz
                    );",
                    @"CREATE INDEX IF NOT EXISTS ix_reqhist_created ON request_history (created_utc DESC);",
                    @"CREATE INDEX IF NOT EXISTS ix_reqhist_status ON request_history (status_code);",
                    @"CREATE INDEX IF NOT EXISTS ix_reqhist_method ON request_history (method);"
                }),

                new SchemaMigration(2, "Per-container cache settings", new List<string>
                {
                    @"ALTER TABLE containers ADD COLUMN IF NOT EXISTS cache_enabled boolean NOT NULL DEFAULT false;",
                    @"ALTER TABLE containers ADD COLUMN IF NOT EXISTS cache_policy varchar(8) NOT NULL DEFAULT 'LRU';",
                    @"ALTER TABLE containers ADD COLUMN IF NOT EXISTS cache_max_objects integer NOT NULL DEFAULT 1000;",
                    @"ALTER TABLE containers ADD COLUMN IF NOT EXISTS cache_max_memory_bytes bigint NOT NULL DEFAULT 0;",
                    @"ALTER TABLE containers ADD COLUMN IF NOT EXISTS cache_evict_count integer NOT NULL DEFAULT 10;",
                    @"ALTER TABLE containers ADD COLUMN IF NOT EXISTS cache_max_object_bytes bigint NOT NULL DEFAULT 1048576;"
                }),

                new SchemaMigration(3, "Per-container RESP database index", new List<string>
                {
                    @"ALTER TABLE containers ADD COLUMN IF NOT EXISTS resp_database_index integer;",
                    // A container may claim at most one RESP database index, and an index maps to at most one
                    // container: a partial unique index enforces both, leaving unmapped containers (NULL) free.
                    @"CREATE UNIQUE INDEX IF NOT EXISTS ux_containers_resp_db_index ON containers (resp_database_index) WHERE resp_database_index IS NOT NULL;"
                }),

                new SchemaMigration(4, "S3 multipart uploads", new List<string>
                {
                    @"CREATE TABLE IF NOT EXISTS multipart_uploads (
                        id varchar(64) PRIMARY KEY,
                        container_id varchar(64) NOT NULL REFERENCES containers(id),
                        object_key varchar(1024) NOT NULL,
                        content_type varchar(255),
                        tags jsonb NOT NULL DEFAULT '{}',
                        initiated_utc timestamptz NOT NULL DEFAULT now(),
                        expires_utc timestamptz NOT NULL
                    );",
                    @"CREATE INDEX IF NOT EXISTS ix_mpu_container_key ON multipart_uploads (container_id, object_key);",
                    @"CREATE INDEX IF NOT EXISTS ix_mpu_expires ON multipart_uploads (expires_utc);",

                    @"CREATE TABLE IF NOT EXISTS multipart_parts (
                        id varchar(64) PRIMARY KEY,
                        upload_id varchar(64) NOT NULL REFERENCES multipart_uploads(id) ON DELETE CASCADE,
                        part_number integer NOT NULL,
                        size_bytes bigint NOT NULL,
                        md5 varchar(32) NOT NULL,
                        sha256 varchar(64) NOT NULL,
                        storage_location text NOT NULL,
                        created_utc timestamptz NOT NULL DEFAULT now()
                    );",
                    @"CREATE UNIQUE INDEX IF NOT EXISTS ux_mpp_upload_part ON multipart_parts (upload_id, part_number);",

                    // Content MD5 for every object (SHA-256 already exists); nullable so legacy rows are tolerated.
                    @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS md5 varchar(32);",
                    // Persisted S3 multipart ETag (digest-N); null for single-part objects.
                    @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS etag varchar(64);"
                }),

                new SchemaMigration(5, "Per-container multipart upload expiry", new List<string>
                {
                    // Nullable: NULL means the container inherits the system-wide S3.MultipartUploadExpiryDays.
                    // A set value (clamped 1..365 by the application) overrides it for uploads initiated in
                    // this container. No default and no unique index -- unlike resp_database_index.
                    @"ALTER TABLE containers ADD COLUMN IF NOT EXISTS multipart_upload_expiry_days integer;"
                }),

                new SchemaMigration(6, "Object expiry and per-container default TTL", new List<string>
                {
                    // Nullable absolute expiry. Existing rows get NULL and never expire, so the migration is
                    // a pure addition: nothing already stored changes visibility.
                    @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS expires_utc timestamptz;",
                    // The sweeper claims the earliest-expiring live rows; a partial index keeps that scan
                    // proportional to the number of expiring objects, not the size of the table.
                    @"CREATE INDEX IF NOT EXISTS ix_extents_active_expiry ON extents (expires_utc) WHERE state = 'Active' AND expires_utc IS NOT NULL;",
                    // Nullable default time-to-live in seconds; NULL means writes without an expiry never expire.
                    @"ALTER TABLE containers ADD COLUMN IF NOT EXISTS default_ttl_seconds bigint;",
                    // Expiry requested at multipart initiate, applied to the object when the upload completes.
                    @"ALTER TABLE multipart_uploads ADD COLUMN IF NOT EXISTS object_ttl_seconds bigint;",
                    @"ALTER TABLE multipart_uploads ADD COLUMN IF NOT EXISTS object_expires_utc timestamptz;",
                    @"ALTER TABLE multipart_uploads ADD COLUMN IF NOT EXISTS object_no_expiry boolean NOT NULL DEFAULT false;"
                }),

                new SchemaMigration(7, "Native data types", NativeDataTypesWithBackups()),

                new SchemaMigration(8, "Object versioning", ObjectVersioning()),

                new SchemaMigration(9, "Object attributes", ObjectAttributes()),

                new SchemaMigration(10, "Container counter slots", ContainerCounterSlots()),

                new SchemaMigration(11, "Lua scripts", Scripts()),
                new SchemaMigration(12, "Function libraries", Functions()),
                new SchemaMigration(13, "Function library sizes", new List<string> { "ALTER TABLE function_libraries ADD COLUMN IF NOT EXISTS size bigint NOT NULL DEFAULT 0;" }),

                new SchemaMigration(14, "Search changes logged at commit", SearchChangesAtCommit()),

                new SchemaMigration(15, "Search changes: indexing writes, any isolation, flushes", SearchIndexingWrites()),
                // After a dump and restore into another cluster, transaction ids start again and say nothing about the marks of before.
                new SchemaMigration(16, "Search changes: marks that survive a move to another cluster", SearchVersionMarks()),

                // A change whose transaction began before the last snapshot was recorded looked older than it, and never reached a file.
                // The snapshot row has the version it was made from.
                new SchemaMigration(17, "Values whose last change missed their snapshot", new List<string>
                {
                    "UPDATE extents e SET snapshot_utc = NULL FROM extents s WHERE s.source_extent_id = e.id AND s.state = 'Snapshot' AND s.version <> e.version " +
                    "AND e.state = 'Active' AND e.value_type <> 0 AND e.snapshot_utc >= e.last_update_utc;"
                }),

                new SchemaMigration(18, "Storage nodes, protection policies, and shards", StorageNodes()),

                new SchemaMigration(19, "Settings of the whole cluster", new List<string>
                {
                    "CREATE TABLE IF NOT EXISTS cluster_settings (id smallint PRIMARY KEY CHECK (id = 1), revision bigint NOT NULL, settings jsonb NOT NULL, " +
                    "updated_utc timestamptz NOT NULL, updated_by text NOT NULL);",
                    "ALTER TABLE nodes ADD COLUMN IF NOT EXISTS settings_status jsonb NULL;"
                }),

                // archive/SNAPSHOTS_AND_CLONES_PLAN.md SN2. A pure addition: nothing an earlier version wrote changes.
                new SchemaMigration(20, "Container snapshots, schedules, and clones", SnapshotsAndClones()),

                // archive/SNAPSHOTS_AND_CLONES_PLAN.md SN10. A pure addition: a snapshot without a catalog is one taken before it.
                new SchemaMigration(21, "Search catalog of a snapshot", new List<string>
                {
                    "ALTER TABLE snapshots ADD COLUMN IF NOT EXISTS search_catalog jsonb NULL;"
                }),

                // archive/FILE_PROTOCOLS_PLAN.md FP1.1. Additive: every existing row is the single-extent form with default attributes and
                // gets an object ID (one per key), every existing container gets a root object ID, and no payload moves.
                new SchemaMigration(22, "Unified storage model: object IDs, attributes, inline content, piece lists, manifests", UnifiedStorageModel()),

                // archive/FILE_PROTOCOLS_PLAN.md FP3.1. Keys that are not paths are renamed by the F20 rules (each recorded in key_renames),
                // then the entry tree is built from the keys (no payload moves) and an object's current row is unique by object ID
                // instead of by key. The key stays on each row as the key it was written under (OQ3).
                new SchemaMigration(PostgresqlNamespaceSchema.MigrationVersion, "Namespace by reference: the entry tree, key renames, and object identity by ID", PostgresqlNamespaceSchema.Migration()),

                // archive/FILE_PROTOCOLS_PLAN.md FP1.9 and FP2.
                new SchemaMigration(24, "File data path: multipart file attributes", FileDataPath()),

                // archive/FILE_PROTOCOLS_PLAN.md FP5.1 and FP13.1. New tables only: file protocol state (NFS and SMB) held cluster-wide (F11).
                new SchemaMigration(25, "File protocol state: instances, clients, opens, share reservations, locks, caching grants, grace", FileProtocolState()),
                new SchemaMigration(PostgresqlNamespaceOpsSchema.MigrationVersion, "Namespace operations: entry cache, file operations, rename, listing walk", PostgresqlNamespaceOpsSchema.Migration()),

                // archive/FILE_PROTOCOLS_PLAN.md FP7.2. New tables only: NFS exports and the filehandle secret.
                new SchemaMigration(PostgresqlNfsExportSchema.MigrationVersion, "NFS exports and the NFS filehandle secret", PostgresqlNfsExportSchema.Migration()),

                // archive/FILE_PROTOCOLS_PLAN.md FP8.2: SMB shares and accounts of the controllers.
                new SchemaMigration(28, "SMB shares and accounts", SmbSharesAndAccounts()),

                // archive/FILE_PROTOCOLS_PLAN.md F27, F25, FP3.10. storage_jobs becomes the table of every job kind (new columns and indexes,
                // no data moved) and job_schedules holds recurring work; a folder rename records a job that rewrites the stored keys
                // under the folder in the background, and readers resolve keys under an old prefix through the entry tree meanwhile.
                new SchemaMigration(PostgresqlRenameJobSchema.MigrationVersion, "Unified job table and schedules; partly asynchronous folder rename as its first kind", PostgresqlRenameJobSchema.Migration()),

                // archive/FILE_PROTOCOLS_PLAN.md FP3.11 (F26). Additive: the deferred-delete table, the 'Unlinked' row index, and the deferral functions.
                new SchemaMigration(PostgresqlDeferredDeleteSchema.MigrationVersion, "Unlink while open: deferred deletes keyed by object ID", PostgresqlDeferredDeleteSchema.Migration()),

                // archive/FILE_PROTOCOLS_PLAN.md FP3.12. A symbolic link overwritten by content becomes a file. Moves no data.
                new SchemaMigration(PostgresqlSymlinkSchema.MigrationVersion, "Symbolic links overwritten by content become files", PostgresqlSymlinkSchema.Migration()),

                // archive/FILE_PROTOCOLS_PLAN.md FP3.12. New table only: the container root folder's attributes, so its times move like any folder's.
                new SchemaMigration(PostgresqlRootAttributesSchema.MigrationVersion, "Container root folder attributes", PostgresqlRootAttributesSchema.Migration()),

                // archive/FILE_PROTOCOLS_PLAN.md FP12.2. A new table and a function: the times of folders when any protocol changes the names in them.
                new SchemaMigration(PostgresqlFolderTimesSchema.MigrationVersion, "Folder times for changes made by every protocol", PostgresqlFolderTimesSchema.Migration()),

                // archive/FILE_PROTOCOLS_PLAN.md FP27. Additive: a rerun flag on jobs, and an index for the clones that still read a snapshot.
                new SchemaMigration(PostgresqlFeatureJobSchema.MigrationVersion, "Background work as jobs: reruns, and snapshots kept by open clones", PostgresqlFeatureJobSchema.Migration()),

                // archive/FILE_PROTOCOLS_PLAN.md FP4.9. A nullable column: the metadata object of a version without a file of its own. Moves no data.
                new SchemaMigration(PostgresqlMetadataObjectSchema.MigrationVersion, "Metadata object of inline and multi-piece versions", PostgresqlMetadataObjectSchema.Migration()),

                // archive/FILE_PROTOCOLS_PLAN.md FP6.7. A function: names in any case. Moves no data.
                new SchemaMigration(PostgresqlDirectorySchema.MigrationVersion, "Case-insensitive names in the filesystem API", PostgresqlDirectorySchema.Migration()),

                // archive/FILE_PROTOCOLS_PLAN.md FP9.8, FP10.6. New tables and nullable columns: file protocol state Warden keeps on the nodes. Moves no data.
                new SchemaMigration(PostgresqlFileStateOwnerSchema.MigrationVersion, "File protocol state of servers outside the cluster", PostgresqlFileStateOwnerSchema.Migration()),

                // archive/FILE_PROTOCOLS_PLAN.md FP4.10 and FP6.8. Triggers and functions: the names of hard-linked files in the object manifests.
                // Queues one record for each file that has more than one name.
                new SchemaMigration(PostgresqlLinkManifestSchema.MigrationVersion, "Hard link names in the object manifests", PostgresqlLinkManifestSchema.Migration()),

                // archive/FILE_PROTOCOLS_PLAN.md FP25. A new table and an index: the folders of a snapshot, and its entries by the hash of their key.
                new SchemaMigration(PostgresqlSnapshotTreeSchema.MigrationVersion, "Snapshots as read-only folders for file clients", PostgresqlSnapshotTreeSchema.Migration()),

                // archive/FILE_PROTOCOLS_PLAN.md FP16.6. A nullable column and a table: who opened an SMB file, and orders to release what a client holds.
                new SchemaMigration(PostgresqlFileHoldSchema.MigrationVersion, "Release of file locks and opens by an administrator", PostgresqlFileHoldSchema.Migration()),

                // archive/FILE_PROTOCOLS_PLAN.md FP26. A column and an index: which snapshots have a manifest that names the pieces of their files.
                new SchemaMigration(PostgresqlSnapshotManifestSchema.MigrationVersion, "Snapshot manifests with the pieces of files", PostgresqlSnapshotManifestSchema.Migration()),

                // archive/FILE_PROTOCOLS_PLAN.md FP28. Functions and a trigger: a file deleted in a versioned container leaves its folder.
                new SchemaMigration(PostgresqlRemovedNameSchema.MigrationVersion, "Names of files deleted in versioned containers", PostgresqlRemovedNameSchema.Migration()),

                // archive/FILE_PROTOCOLS_PLAN.md L12. Two new tables and a sequence: NFSv3 clients that are told when their locks are lost.
                new SchemaMigration(PostgresqlNfsMonitorSchema.MigrationVersion, "NFSv3 clients to notify after a failure", PostgresqlNfsMonitorSchema.Migration()),
                new SchemaMigration(PostgresqlCachingIndexSchema.MigrationVersion, "Containers with caching grants by protocol", PostgresqlCachingIndexSchema.Migration())
            };
        }

        #endregion

        #region Private-Methods

        // archive/FILE_PROTOCOLS_PLAN.md FP1.9 and FP2. Every statement is idempotent.
        private static List<string> FileDataPath()
        {
            return new List<string>
            {
                // The completed object's file attributes, named at CreateMultipartUpload.
                @"ALTER TABLE multipart_uploads ADD COLUMN IF NOT EXISTS file_attributes jsonb;"
            };
        }

        // archive/FILE_PROTOCOLS_PLAN.md "Locks, opens, and caching state", FP5.1, and the caching-grant schema FP13 uses. Every row names the
        // object it is about (container_id, object_id) when the protocol key can be resolved to one, the instance that owns it, and
        // the controller (node_id) that instance runs on. Leases are per instance (fs_state_instances) and, for NFS, per client
        // (fs_clients), so a renewal updates one row, not every lock. Byte offsets are unsigned 64-bit and kept as numeric(20, 0).
        // Every statement is idempotent.
        // archive/FILE_PROTOCOLS_PLAN.md FP8.2. A share names a container (deleted with it) and the object ID of the folder it offers;
        // an account keeps its NT one-way function value encrypted with the account key (smb_secrets, unless Smb.AccountKey is
        // set). Names are unique ignoring case, as Windows compares them. Every statement is idempotent.
        private static List<string> SmbSharesAndAccounts()
        {
            return new List<string>
            {
                @"CREATE TABLE IF NOT EXISTS smb_shares (
                    id varchar(64) PRIMARY KEY,
                    name varchar(80) NOT NULL,
                    name_folded varchar(80) NOT NULL,
                    container_id varchar(64) NOT NULL REFERENCES containers(id) ON DELETE CASCADE,
                    path text NOT NULL,
                    folder_object_id bigint NOT NULL,
                    client_networks text[] NOT NULL,
                    read_only boolean NOT NULL,
                    accounts text[] NULL,
                    guest_access varchar(16) NOT NULL,
                    encryption varchar(16) NOT NULL,
                    write_through_always boolean NOT NULL,
                    last_client_address varchar(64) NULL,
                    last_client_utc timestamptz NULL,
                    created_utc timestamptz NOT NULL,
                    last_update_utc timestamptz NOT NULL
                );",
                @"CREATE UNIQUE INDEX IF NOT EXISTS ux_smb_shares_name ON smb_shares (name_folded);",
                @"CREATE INDEX IF NOT EXISTS ix_smb_shares_container ON smb_shares (container_id);",
                @"CREATE TABLE IF NOT EXISTS smb_accounts (
                    name varchar(32) NOT NULL,
                    name_folded varchar(32) PRIMARY KEY,
                    uid bigint NOT NULL,
                    gid bigint NOT NULL,
                    groups bigint[] NOT NULL,
                    nt_hash text NULL,
                    password_set_utc timestamptz NULL,
                    created_utc timestamptz NOT NULL,
                    last_update_utc timestamptz NOT NULL
                );",
                @"CREATE TABLE IF NOT EXISTS smb_secrets (
                    name varchar(64) PRIMARY KEY,
                    value text NOT NULL
                );"
            };
        }

        private static List<string> FileProtocolState()
        {
            return new List<string>
            {
                // One row per protocol server instance (an OpenNFS server or an OpenCIFS host) with its lease. The owning controller
                // renews every instance it runs; an instance whose lease lapsed has failed, and the janitor releases its state.
                @"CREATE TABLE IF NOT EXISTS fs_state_instances (
                    protocol varchar(8) NOT NULL,
                    instance_id varchar(256) NOT NULL,
                    node_id varchar(64) NOT NULL,
                    lease_ms bigint NOT NULL,
                    registered_utc timestamptz NOT NULL,
                    expires_utc timestamptz NOT NULL,
                    PRIMARY KEY (protocol, instance_id)
                );",
                @"CREATE INDEX IF NOT EXISTS ix_fs_state_instances_node ON fs_state_instances (node_id);",
                @"CREATE INDEX IF NOT EXISTS ix_fs_state_instances_expires ON fs_state_instances (protocol, expires_utc);",

                // NFSv4 client records (RFC 7530 9.1, RFC 8881 2.4) with their own lease (null: never expires).
                @"CREATE TABLE IF NOT EXISTS fs_clients (
                    client_key text PRIMARY KEY,
                    identity text NOT NULL,
                    instance_id varchar(256) NOT NULL,
                    node_id varchar(64) NOT NULL,
                    client_protocol varchar(32) NOT NULL,
                    expires_utc timestamptz NULL,
                    updated_utc timestamptz NOT NULL
                );",
                @"CREATE INDEX IF NOT EXISTS ix_fs_clients_identity ON fs_clients (identity);",
                @"CREATE INDEX IF NOT EXISTS ix_fs_clients_instance ON fs_clients (instance_id);",
                @"CREATE INDEX IF NOT EXISTS ix_fs_clients_expires ON fs_clients (expires_utc) WHERE expires_utc IS NOT NULL;",

                // Opens of both protocols. file_key is the protocol's key as given; file_match is the form keys are compared in
                // (NFS path keys compare case-insensitively). client_key is the NFS client key or the SMB client GUID.
                @"CREATE TABLE IF NOT EXISTS fs_opens (
                    id bigserial PRIMARY KEY,
                    protocol varchar(8) NOT NULL,
                    open_key text NOT NULL,
                    file_key text NOT NULL,
                    file_match text NOT NULL,
                    container_id varchar(64) NULL,
                    object_id bigint NULL,
                    client_key text NULL,
                    owner_key text NULL,
                    instance_id varchar(256) NOT NULL,
                    node_id varchar(64) NOT NULL,
                    desired_access bigint NOT NULL DEFAULT 0,
                    is_directory boolean NOT NULL DEFAULT false,
                    is_detached boolean NOT NULL DEFAULT false,
                    ordinal integer NOT NULL DEFAULT 0,
                    created_utc timestamptz NOT NULL
                );",
                @"CREATE UNIQUE INDEX IF NOT EXISTS ux_fs_opens_key ON fs_opens (protocol, file_match, open_key);",
                @"CREATE UNIQUE INDEX IF NOT EXISTS ux_fs_opens_nfs_key ON fs_opens (open_key) WHERE protocol = 'Nfs';",
                @"CREATE INDEX IF NOT EXISTS ix_fs_opens_client ON fs_opens (client_key) WHERE client_key IS NOT NULL;",
                @"CREATE INDEX IF NOT EXISTS ix_fs_opens_instance ON fs_opens (protocol, instance_id);",
                @"CREATE INDEX IF NOT EXISTS ix_fs_opens_object ON fs_opens (container_id, object_id) WHERE object_id IS NOT NULL;",

                // The share reservation of an open (NFSv4 OPEN share_access and share_deny, SMB DesiredAccess and ShareAccess),
                // in protocol-neutral bits beside the protocol's own, so a check on one object can see both protocols.
                @"CREATE TABLE IF NOT EXISTS fs_share_reservations (
                    open_id bigint PRIMARY KEY REFERENCES fs_opens(id) ON DELETE CASCADE,
                    protocol varchar(8) NOT NULL,
                    file_match text NOT NULL,
                    container_id varchar(64) NULL,
                    object_id bigint NULL,
                    instance_id varchar(256) NOT NULL,
                    node_id varchar(64) NOT NULL,
                    access_read boolean NOT NULL,
                    access_write boolean NOT NULL,
                    access_delete boolean NOT NULL,
                    deny_read boolean NOT NULL,
                    deny_write boolean NOT NULL,
                    deny_delete boolean NOT NULL,
                    share_access integer NOT NULL,
                    share_deny integer NOT NULL
                );",
                @"CREATE INDEX IF NOT EXISTS ix_fs_share_reservations_file ON fs_share_reservations (file_match);",
                @"CREATE INDEX IF NOT EXISTS ix_fs_share_reservations_object ON fs_share_reservations (container_id, object_id) WHERE object_id IS NOT NULL;",

                // Byte-range locks (NFSv4 LOCK, NLM, SMB LOCK). first_byte and last_byte are inclusive; range_offset and range_length
                // are the protocol's own form (length 0 means to the end of the file in NFS and an empty range in SMB).
                @"CREATE TABLE IF NOT EXISTS fs_locks (
                    id bigserial PRIMARY KEY,
                    protocol varchar(8) NOT NULL,
                    file_key text NOT NULL,
                    file_match text NOT NULL,
                    container_id varchar(64) NULL,
                    object_id bigint NULL,
                    client_key text NULL,
                    owner_key text NOT NULL,
                    owner_caller text NULL,
                    owner_pid integer NULL,
                    owner_handle bytea NULL,
                    instance_id varchar(256) NOT NULL,
                    node_id varchar(64) NOT NULL,
                    first_byte numeric(20, 0) NOT NULL,
                    last_byte numeric(20, 0) NOT NULL,
                    range_offset numeric(20, 0) NOT NULL,
                    range_length numeric(20, 0) NOT NULL,
                    exclusive boolean NOT NULL,
                    ordinal integer NOT NULL DEFAULT 0,
                    created_utc timestamptz NOT NULL
                );",
                @"CREATE INDEX IF NOT EXISTS ix_fs_locks_file ON fs_locks (protocol, file_match, first_byte);",
                @"CREATE INDEX IF NOT EXISTS ix_fs_locks_client ON fs_locks (client_key) WHERE client_key IS NOT NULL;",
                @"CREATE INDEX IF NOT EXISTS ix_fs_locks_instance ON fs_locks (protocol, instance_id);",
                @"CREATE INDEX IF NOT EXISTS ix_fs_locks_object ON fs_locks (container_id, object_id) WHERE object_id IS NOT NULL;",

                // NFSv4 lock owners that hold locks on a file, for reclaim checks after a failure.
                @"CREATE TABLE IF NOT EXISTS fs_lock_owners (
                    client_key text NOT NULL,
                    owner_key text NOT NULL,
                    file_match text NOT NULL,
                    file_key text NOT NULL,
                    instance_id varchar(256) NOT NULL,
                    node_id varchar(64) NOT NULL,
                    PRIMARY KEY (client_key, owner_key, file_match)
                );",
                @"CREATE INDEX IF NOT EXISTS ix_fs_lock_owners_instance ON fs_lock_owners (instance_id);",

                // Caching grants (FP13): NFS read and write delegations, SMB oplocks, and SMB file and directory leases. An SMB grant
                // belongs to its open (open_id) and goes with it; an NFS delegation is keyed by its delegation key. recall_requested_utc
                // marks a grant another instance or protocol asked to be recalled or broken.
                @"CREATE TABLE IF NOT EXISTS fs_caching_grants (
                    id bigserial PRIMARY KEY,
                    protocol varchar(8) NOT NULL,
                    grant_key text NOT NULL,
                    kind varchar(24) NOT NULL,
                    file_key text NOT NULL,
                    file_match text NOT NULL,
                    container_id varchar(64) NULL,
                    object_id bigint NULL,
                    open_id bigint NULL REFERENCES fs_opens(id) ON DELETE CASCADE,
                    client_key text NULL,
                    instance_id varchar(256) NOT NULL,
                    node_id varchar(64) NOT NULL,
                    oplock_level smallint NOT NULL DEFAULT 0,
                    lease_key uuid NULL,
                    lease_state integer NOT NULL DEFAULT 0,
                    is_breaking boolean NOT NULL DEFAULT false,
                    recall_requested_utc timestamptz NULL,
                    granted_utc timestamptz NOT NULL
                );",
                @"CREATE UNIQUE INDEX IF NOT EXISTS ux_fs_caching_grants_key ON fs_caching_grants (protocol, grant_key) WHERE open_id IS NULL;",
                @"CREATE UNIQUE INDEX IF NOT EXISTS ux_fs_caching_grants_open ON fs_caching_grants (open_id) WHERE open_id IS NOT NULL;",
                @"CREATE INDEX IF NOT EXISTS ix_fs_caching_grants_file ON fs_caching_grants (protocol, file_match);",
                @"CREATE INDEX IF NOT EXISTS ix_fs_caching_grants_object ON fs_caching_grants (container_id, object_id) WHERE object_id IS NOT NULL;",
                @"CREATE INDEX IF NOT EXISTS ix_fs_caching_grants_recall ON fs_caching_grants (instance_id) WHERE recall_requested_utc IS NOT NULL;",
                @"CREATE INDEX IF NOT EXISTS ix_fs_caching_grants_client ON fs_caching_grants (client_key) WHERE client_key IS NOT NULL;",

                // The versioned record per SMB file the OpenCIFS store compares and swaps on, and its delete-pending flag.
                @"CREATE SEQUENCE IF NOT EXISTS fs_smb_version_seq;",
                @"CREATE TABLE IF NOT EXISTS fs_smb_files (
                    volume_id varchar(256) NOT NULL,
                    file_id bigint NOT NULL,
                    file_match text NOT NULL,
                    container_id varchar(64) NULL,
                    object_id bigint NULL,
                    version bigint NOT NULL,
                    is_delete_pending boolean NOT NULL DEFAULT false,
                    updated_utc timestamptz NOT NULL,
                    PRIMARY KEY (volume_id, file_id)
                );",

                // SMB break requests on their way from one instance to the instance that owns the open, and the answer back.
                @"CREATE TABLE IF NOT EXISTS fs_break_requests (
                    id bigserial PRIMARY KEY,
                    target_instance_id varchar(256) NOT NULL,
                    target_open_id varchar(256) NOT NULL,
                    volume_id varchar(256) NOT NULL,
                    file_id bigint NOT NULL,
                    break_caching integer NOT NULL,
                    requester_instance_id varchar(256) NULL,
                    created_utc timestamptz NOT NULL,
                    claimed_utc timestamptz NULL,
                    completed_utc timestamptz NULL,
                    outcome integer NULL,
                    remaining_caching integer NULL
                );",
                @"CREATE INDEX IF NOT EXISTS ix_fs_break_requests_target ON fs_break_requests (target_instance_id) WHERE claimed_utc IS NULL;",

                // The NFS grace period (one per cluster) and what each client may reclaim in it (RFC 7530 9.6.2, RFC 8881 8.4.2).
                @"CREATE SEQUENCE IF NOT EXISTS fs_grace_generation_seq;",
                @"CREATE TABLE IF NOT EXISTS fs_grace (
                    protocol varchar(8) PRIMARY KEY,
                    generation bigint NOT NULL,
                    starts_utc timestamptz NOT NULL,
                    ends_utc timestamptz NOT NULL,
                    reason integer NOT NULL,
                    instance_ids text[] NOT NULL
                );",
                @"CREATE TABLE IF NOT EXISTS fs_reclaims (
                    id bigserial PRIMARY KEY,
                    protocol varchar(8) NOT NULL,
                    kind varchar(16) NOT NULL,
                    identity text NOT NULL,
                    owner_key text NULL,
                    file_key text NOT NULL,
                    file_match text NOT NULL,
                    container_id varchar(64) NULL,
                    object_id bigint NULL,
                    share_access integer NOT NULL DEFAULT 0,
                    share_deny integer NOT NULL DEFAULT 0,
                    first_byte numeric(20, 0) NOT NULL DEFAULT 0,
                    last_byte numeric(20, 0) NOT NULL DEFAULT 0,
                    exclusive boolean NOT NULL DEFAULT false
                );",
                @"CREATE INDEX IF NOT EXISTS ix_fs_reclaims_identity ON fs_reclaims (protocol, identity, kind);",
                @"CREATE INDEX IF NOT EXISTS ix_fs_reclaims_file ON fs_reclaims (protocol, file_match);"
            };
        }

        // archive/FILE_PROTOCOLS_PLAN.md FP1.1 and docs/MULTIPROTOCOL_STORAGE_LAYOUT.md 4.2 to 4.15. Every statement is idempotent.
        private static List<string> UnifiedStorageModel()
        {
            return new List<string>
            {
                // 4.1: object IDs come from one cluster-wide sequence and are never reused. Every version of a key shares one.
                @"CREATE SEQUENCE IF NOT EXISTS object_id_seq;",
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS object_id bigint;",
                @"WITH k AS (SELECT container_id, object_key, nextval('object_id_seq') AS oid
                        FROM (SELECT DISTINCT container_id, object_key FROM extents WHERE object_id IS NULL) d)
                    UPDATE extents e SET object_id = k.oid FROM k
                    WHERE e.object_id IS NULL AND e.container_id = k.container_id AND e.object_key = k.object_key;",
                @"ALTER TABLE extents ALTER COLUMN object_id SET DEFAULT nextval('object_id_seq');",
                @"ALTER TABLE extents ALTER COLUMN object_id SET NOT NULL;",
                @"CREATE INDEX IF NOT EXISTS ix_extents_object ON extents (object_id);",

                // 4.2, 4.3: the content form (0 one extent, 1 inline, 2 pieces, 3 none) and inline bytes.
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS content_form smallint NOT NULL DEFAULT 0;",
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS inline_content bytea;",

                // 4.6: POSIX attributes. The defaults are what every existing object has: 0644, owner and group 0, one link,
                // the archive bit; a null time means the version's own times. The change counter is the existing version column.
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS mode integer NOT NULL DEFAULT 420;",
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS uid bigint NOT NULL DEFAULT 0;",
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS gid bigint NOT NULL DEFAULT 0;",
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS nlink integer NOT NULL DEFAULT 1;",
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS atime_utc timestamptz;",
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS mtime_utc timestamptz;",
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS ctime_utc timestamptz;",
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS birth_utc timestamptz;",
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS dos_attributes integer NOT NULL DEFAULT 32;",

                // 4.10: whether manifest records describe the object (a rebuild restores it from them).
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS manifested boolean NOT NULL DEFAULT false;",

                // 4.4: piece lists. Destroying a version row drops its pieces (CASCADE); the database refuses to drop an extent a
                // piece names (RESTRICT). Pieces never overlap; a gap is a hole.
                @"CREATE TABLE IF NOT EXISTS content_pieces (
                    version_row_id varchar(64) NOT NULL REFERENCES extents(id) ON DELETE CASCADE,
                    piece_index integer NOT NULL,
                    object_offset bigint NOT NULL,
                    length bigint NOT NULL,
                    extent_id varchar(64) NOT NULL REFERENCES extents(id) ON DELETE RESTRICT,
                    extent_offset bigint NOT NULL,
                    crc32c integer,
                    PRIMARY KEY (version_row_id, piece_index),
                    CHECK (length > 0 AND object_offset >= 0 AND extent_offset >= 0)
                );",
                @"CREATE UNIQUE INDEX IF NOT EXISTS ux_content_pieces_offset ON content_pieces (version_row_id, object_offset);",
                @"CREATE INDEX IF NOT EXISTS ix_content_pieces_extent ON content_pieces (extent_id);",
                @"CREATE INDEX IF NOT EXISTS ix_extents_piece ON extents (id) WHERE state = 'Piece';",

                // 4.15, OQ17: a multipart part can be a data extent a completion references (FP2.6 fills these).
                @"ALTER TABLE multipart_parts ADD COLUMN IF NOT EXISTS extent_id varchar(64) REFERENCES extents(id) ON DELETE RESTRICT;",
                @"ALTER TABLE multipart_parts ADD COLUMN IF NOT EXISTS piece_crc32c integer[];",
                @"CREATE INDEX IF NOT EXISTS ix_multipart_parts_extent ON multipart_parts (extent_id) WHERE extent_id IS NOT NULL;",

                // F3, F14, OQ2: the piece size and name case fixed at creation, the root directory's object ID, and the default
                // attributes of objects written without any (null: the Files settings).
                @"ALTER TABLE containers ADD COLUMN IF NOT EXISTS root_object_id bigint;",
                @"UPDATE containers SET root_object_id = nextval('object_id_seq') WHERE root_object_id IS NULL;",
                @"ALTER TABLE containers ALTER COLUMN root_object_id SET DEFAULT nextval('object_id_seq');",
                @"ALTER TABLE containers ALTER COLUMN root_object_id SET NOT NULL;",
                @"ALTER TABLE containers ADD COLUMN IF NOT EXISTS piece_bytes integer NOT NULL DEFAULT 4194304;",
                @"ALTER TABLE containers ADD COLUMN IF NOT EXISTS name_case varchar(16) NOT NULL DEFAULT 'Sensitive';",
                @"ALTER TABLE containers ADD COLUMN IF NOT EXISTS default_uid bigint;",
                @"ALTER TABLE containers ADD COLUMN IF NOT EXISTS default_gid bigint;",
                @"ALTER TABLE containers ADD COLUMN IF NOT EXISTS default_file_mode integer;",
                @"ALTER TABLE containers ADD COLUMN IF NOT EXISTS default_directory_mode integer;",

                // FP1.7: what each controller's build understands, and features the cluster turned on once every controller did.
                @"ALTER TABLE nodes ADD COLUMN IF NOT EXISTS capabilities text[] NOT NULL DEFAULT '{}';",
                @"CREATE TABLE IF NOT EXISTS cluster_features (
                    name varchar(64) PRIMARY KEY,
                    enabled_utc timestamptz NOT NULL DEFAULT now()
                );",

                // 4.10, OQ11: manifest records wait here, queued in the transaction of the change they describe, until a writer
                // puts them in a segment (a system extent of kind ObjectManifest) on the storage nodes.
                @"CREATE TABLE IF NOT EXISTS manifest_queue (
                    id bigserial PRIMARY KEY,
                    container_id varchar(64) NOT NULL,
                    object_id bigint NOT NULL,
                    xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
                    record jsonb NOT NULL,
                    created_utc timestamptz NOT NULL DEFAULT now()
                );",
                @"CREATE INDEX IF NOT EXISTS ix_manifest_queue_container ON manifest_queue (container_id, id);",
                @"CREATE INDEX IF NOT EXISTS ix_manifest_queue_object ON manifest_queue (object_id, xid);",

                // The segments written for each container: deltas, and checkpoints (the full manifested state of the container),
                // after which every earlier segment is retired.
                @"CREATE SEQUENCE IF NOT EXISTS manifest_segment_seq;",
                @"CREATE TABLE IF NOT EXISTS manifest_segments (
                    container_id varchar(64) NOT NULL,
                    segment bigint NOT NULL,
                    checkpoint boolean NOT NULL DEFAULT false,
                    records integer NOT NULL DEFAULT 0,
                    created_utc timestamptz NOT NULL DEFAULT now(),
                    PRIMARY KEY (container_id, segment)
                );",

                // When a manifested object's current row stops being current and no manifested row replaced it in the same
                // transaction, a release record says the object is gone (Deleted) or that its extent header describes it again.
                // When a manifested version row is destroyed, a purge record says a rebuild must not bring it back.
                @"CREATE OR REPLACE FUNCTION pepperx_manifest_release() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'DELETE' AND OLD.state <> 'Active' THEN
                        INSERT INTO manifest_queue (container_id, object_id, record) VALUES (OLD.container_id, OLD.object_id,
                            jsonb_build_object('Kind', 'Purge', 'ObjectId', OLD.object_id, 'ContainerId', OLD.container_id,
                                'VersionRowId', OLD.id, 'ChangeCounter', OLD.version));
                        RETURN NULL;
                    END IF;
                    IF EXISTS (SELECT 1 FROM extents a WHERE a.object_id = OLD.object_id AND a.state = 'Active' AND a.manifested) THEN
                        RETURN NULL;
                    END IF;
                    IF EXISTS (SELECT 1 FROM manifest_queue q WHERE q.object_id = OLD.object_id AND q.xid = pg_current_xact_id()
                        AND q.record->>'Kind' = 'Release') THEN
                        RETURN NULL;
                    END IF;
                    INSERT INTO manifest_queue (container_id, object_id, record) VALUES (OLD.container_id, OLD.object_id,
                        jsonb_build_object('Kind', 'Release', 'ObjectId', OLD.object_id, 'ContainerId', OLD.container_id,
                            'VersionRowId', OLD.id, 'ChangeCounter', OLD.version,
                            'Deleted', NOT EXISTS (SELECT 1 FROM extents a WHERE a.object_id = OLD.object_id AND a.state = 'Active')));
                    RETURN NULL;
                END;
                $$;",
                @"DROP TRIGGER IF EXISTS trg_extents_manifest_release_update ON extents;",
                @"DROP TRIGGER IF EXISTS trg_extents_manifest_release_delete ON extents;",
                @"CREATE CONSTRAINT TRIGGER trg_extents_manifest_release_update AFTER UPDATE OF state ON extents DEFERRABLE INITIALLY DEFERRED
                    FOR EACH ROW WHEN (OLD.manifested AND OLD.state = 'Active' AND NEW.state <> 'Active') EXECUTE FUNCTION pepperx_manifest_release();",
                @"CREATE CONSTRAINT TRIGGER trg_extents_manifest_release_delete AFTER DELETE ON extents DEFERRABLE INITIALLY DEFERRED
                    FOR EACH ROW WHEN (OLD.manifested AND OLD.state IN ('Active', 'Noncurrent', 'Deleting', 'Retained')) EXECUTE FUNCTION pepperx_manifest_release();"
            };
        }

        // archive/STORAGE_BACKEND_PLAN.md ST3 to ST12. A pure addition: no existing row changes, and nothing in these tables is needed to read
        // what an earlier version wrote.
        private static List<string> StorageNodes()
        {
            return new List<string>
            {
                // What the storage node says about itself, what the controllers agree on (health), and what an operator wants (admin_state).
                @"CREATE TABLE IF NOT EXISTS storage_nodes (
                    id varchar(64) PRIMARY KEY,
                    hostname text NOT NULL,
                    address text NOT NULL,
                    host_header text,
                    is_in_process boolean NOT NULL DEFAULT false,
                    backend varchar(16) NOT NULL,
                    version varchar(64) NOT NULL DEFAULT '',
                    protocol_version varchar(16) NOT NULL DEFAULT '',
                    boot_id varchar(64) NOT NULL DEFAULT '',
                    checked_boot_id varchar(64) NOT NULL DEFAULT '',
                    checked_utc timestamptz,
                    zone varchar(64) NOT NULL,
                    rack varchar(64) NOT NULL,
                    host varchar(255) NOT NULL,
                    admin_state varchar(16) NOT NULL DEFAULT 'Active',
                    health varchar(16) NOT NULL DEFAULT 'Healthy',
                    down_since_utc timestamptz,
                    repair_started_utc timestamptz,
                    cluster_key_match varchar(16) NOT NULL DEFAULT 'Current',
                    last_error text,
                    last_error_code varchar(32),
                    drain_job_id varchar(64),
                    created_utc timestamptz NOT NULL DEFAULT now(),
                    last_update_utc timestamptz NOT NULL DEFAULT now()
                );",

                // What a controller says about itself, for the list of the members of the cluster.
                @"ALTER TABLE nodes ADD COLUMN IF NOT EXISTS version varchar(64) NOT NULL DEFAULT '';",
                @"ALTER TABLE nodes ADD COLUMN IF NOT EXISTS runs_background_jobs boolean NOT NULL DEFAULT false;",
                @"ALTER TABLE nodes ADD COLUMN IF NOT EXISTS protocols text[] NOT NULL DEFAULT '{}';",
                @"ALTER TABLE nodes ADD COLUMN IF NOT EXISTS in_process_storage_node_id varchar(64);",
                @"ALTER TABLE nodes ADD COLUMN IF NOT EXISTS storage_settings jsonb NOT NULL DEFAULT '{}';",

                // Each controller writes down what it sees, and nobody else's row.
                @"CREATE TABLE IF NOT EXISTS storage_node_observations (
                    storage_node_id varchar(64) NOT NULL REFERENCES storage_nodes(id) ON DELETE CASCADE,
                    controller_id varchar(64) NOT NULL,
                    last_success_utc timestamptz,
                    last_error text,
                    last_error_code varchar(32),
                    first_observed_utc timestamptz NOT NULL DEFAULT now(),
                    observed_utc timestamptz NOT NULL DEFAULT now(),
                    PRIMARY KEY (storage_node_id, controller_id)
                );",

                @"CREATE TABLE IF NOT EXISTS storage_volumes (
                    id varchar(64) PRIMARY KEY,
                    storage_node_id varchar(64) NOT NULL REFERENCES storage_nodes(id),
                    path text NOT NULL DEFAULT '',
                    state varchar(16) NOT NULL DEFAULT 'Active',
                    drained_by_errors boolean NOT NULL DEFAULT false,
                    health varchar(16) NOT NULL DEFAULT 'Healthy',
                    last_error text,
                    failed_since_utc timestamptz,
                    drain_job_id varchar(64),
                    shard_count bigint NOT NULL DEFAULT 0,
                    total_bytes bigint NOT NULL DEFAULT 0,
                    used_bytes bigint NOT NULL DEFAULT 0,
                    free_bytes bigint NOT NULL DEFAULT 0,
                    reserved_bytes bigint NOT NULL DEFAULT 0,
                    error_count bigint NOT NULL DEFAULT 0,
                    accepted_errors bigint NOT NULL DEFAULT 0,
                    last_scrub_completed_utc timestamptz,
                    scrub_started_utc timestamptz,
                    scrub_bytes_verified bigint NOT NULL DEFAULT 0,
                    scrub_bytes_total bigint NOT NULL DEFAULT 0,
                    created_utc timestamptz NOT NULL DEFAULT now(),
                    last_update_utc timestamptz NOT NULL DEFAULT now()
                );",
                @"CREATE INDEX IF NOT EXISTS ix_storage_volumes_node ON storage_volumes (storage_node_id);",

                @"CREATE TABLE IF NOT EXISTS protection_policies (
                    id varchar(64) PRIMARY KEY,
                    name varchar(64) NOT NULL UNIQUE,
                    scheme varchar(16) NOT NULL,
                    copies integer,
                    data_shards integer,
                    parity_shards integer,
                    min_write_shards integer NOT NULL,
                    domain_level varchar(8) NOT NULL,
                    chunk_bytes integer NOT NULL,
                    small_object_replication_below_bytes bigint,
                    is_default boolean NOT NULL DEFAULT false,
                    created_utc timestamptz NOT NULL DEFAULT now(),
                    last_update_utc timestamptz NOT NULL DEFAULT now()
                );",
                @"CREATE UNIQUE INDEX IF NOT EXISTS ux_protection_policies_default ON protection_policies (is_default) WHERE is_default;",
                @"ALTER TABLE containers ADD COLUMN IF NOT EXISTS policy_id varchar(64) REFERENCES protection_policies(id);",
                @"ALTER TABLE containers ADD COLUMN IF NOT EXISTS volatile_storage boolean NOT NULL DEFAULT false;",

                // One row for each shard and generation. The layout repeats on every row: one row is then enough to read a small extent.
                // No foreign key to extents: the row outlives the extent until its storage node has removed the shard.
                @"CREATE TABLE IF NOT EXISTS extent_shards (
                    extent_id varchar(64) NOT NULL,
                    shard_index integer NOT NULL,
                    generation integer NOT NULL,
                    state varchar(16) NOT NULL DEFAULT 'Pending',
                    storage_node_id varchar(64),
                    volume_id varchar(64),
                    policy_id varchar(64) NOT NULL,
                    scheme varchar(16) NOT NULL,
                    layout_version integer NOT NULL DEFAULT 1,
                    shard_count integer NOT NULL,
                    data_shards integer NOT NULL DEFAULT 0,
                    parity_shards integer NOT NULL DEFAULT 0,
                    min_write_shards integer NOT NULL,
                    chunk_bytes integer NOT NULL,
                    extent_size_bytes bigint NOT NULL DEFAULT 0,
                    extent_sha256 bytea,
                    size_bytes bigint NOT NULL DEFAULT 0,
                    body_sha256 bytea,
                    attempts integer NOT NULL DEFAULT 0,
                    next_attempt_utc timestamptz,
                    last_error text,
                    created_utc timestamptz NOT NULL DEFAULT now(),
                    last_update_utc timestamptz NOT NULL DEFAULT now(),
                    PRIMARY KEY (extent_id, shard_index, generation)
                );",
                @"CREATE INDEX IF NOT EXISTS ix_extent_shards_node ON extent_shards (storage_node_id, extent_id varchar_pattern_ops, shard_index, generation);",
                @"CREATE INDEX IF NOT EXISTS ix_extent_shards_unsettled ON extent_shards (state, next_attempt_utc, last_update_utc) WHERE state <> 'Durable';",
                // Rows change state once or twice in their life, at random places: keep room for that on every page.
                @"ALTER TABLE extent_shards SET (fillfactor = 85, autovacuum_vacuum_scale_factor = 0.05);",

                // Extents that no client wrote: parts, exports, manifests, expiry records. The highest active version of a name is current.
                @"CREATE SEQUENCE IF NOT EXISTS system_extents_version_seq AS bigint;",
                @"CREATE TABLE IF NOT EXISTS system_extents (
                    id varchar(64) PRIMARY KEY,
                    kind varchar(24) NOT NULL,
                    scope varchar(255) NOT NULL,
                    name varchar(255) NOT NULL DEFAULT '',
                    version bigint NOT NULL DEFAULT nextval('system_extents_version_seq'),
                    state varchar(16) NOT NULL DEFAULT 'Pending',
                    size_bytes bigint NOT NULL DEFAULT 0,
                    created_utc timestamptz NOT NULL DEFAULT now(),
                    last_update_utc timestamptz NOT NULL DEFAULT now()
                );",
                @"CREATE INDEX IF NOT EXISTS ix_system_extents_name ON system_extents (kind, scope, name, version DESC);",
                @"CREATE INDEX IF NOT EXISTS ix_system_extents_pending ON system_extents (last_update_utc) WHERE state = 'Pending';",

                @"CREATE OR REPLACE FUNCTION pepperx_release_shards(ids varchar[]) RETURNS void LANGUAGE sql AS $$
                    UPDATE extent_shards SET state = 'Deleting', attempts = 0, next_attempt_utc = now(), last_update_utc = now() WHERE extent_id = ANY(ids) AND state <> 'Deleting';
                $$;",

                // The transaction that deletes an extent gives up its shards, whichever statement deletes it. An intent row is left out:
                // the write that consumes it inserts the live row next, with the same shards. What abandons an intent says so itself.
                @"CREATE OR REPLACE FUNCTION pepperx_extents_gone() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    UPDATE extent_shards s SET state = 'Deleting', attempts = 0, next_attempt_utc = now(), last_update_utc = now()
                        FROM gone g WHERE s.extent_id = g.id AND g.state <> 'Pending' AND s.state <> 'Deleting';
                    DELETE FROM system_extents x USING gone g WHERE x.kind = 'ExpiryRecord' AND x.scope = g.id AND g.state <> 'Pending';
                    RETURN NULL;
                END;
                $$;",
                @"CREATE OR REPLACE TRIGGER trg_extents_gone AFTER DELETE ON extents REFERENCING OLD TABLE AS gone FOR EACH STATEMENT EXECUTE FUNCTION pepperx_extents_gone();",
                @"CREATE OR REPLACE FUNCTION pepperx_system_extents_gone() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    UPDATE extent_shards s SET state = 'Deleting', attempts = 0, next_attempt_utc = now(), last_update_utc = now()
                        FROM gone g WHERE s.extent_id = g.id AND s.state <> 'Deleting';
                    RETURN NULL;
                END;
                $$;",
                @"CREATE OR REPLACE TRIGGER trg_system_extents_gone AFTER DELETE ON system_extents REFERENCING OLD TABLE AS gone FOR EACH STATEMENT EXECUTE FUNCTION pepperx_system_extents_gone();",

                @"CREATE TABLE IF NOT EXISTS storage_jobs (
                    id varchar(64) PRIMARY KEY,
                    parent_job_id varchar(64) REFERENCES storage_jobs(id) ON DELETE CASCADE,
                    kind varchar(16) NOT NULL,
                    reason varchar(24) NOT NULL,
                    state varchar(16) NOT NULL DEFAULT 'Queued',
                    priority integer NOT NULL DEFAULT 100,
                    storage_node_id varchar(64),
                    volume_id varchar(64),
                    container_id varchar(64),
                    container_name varchar(255),
                    policy_id varchar(64),
                    rebalance_plan_id varchar(64),
                    extent_id varchar(64),
                    older_than_utc timestamptz,
                    plan_after varchar(64),
                    node_id varchar(64),
                    claimed_until_utc timestamptz,
                    total_extents bigint NOT NULL DEFAULT 0,
                    completed_extents bigint NOT NULL DEFAULT 0,
                    failed_extents bigint NOT NULL DEFAULT 0,
                    total_bytes bigint NOT NULL DEFAULT 0,
                    completed_bytes bigint NOT NULL DEFAULT 0,
                    planned boolean NOT NULL DEFAULT false,
                    attempts integer NOT NULL DEFAULT 0,
                    error text,
                    error_code varchar(32),
                    error_context text,
                    next_attempt_utc timestamptz NOT NULL DEFAULT now(),
                    created_utc timestamptz NOT NULL DEFAULT now(),
                    started_utc timestamptz,
                    completed_utc timestamptz,
                    last_update_utc timestamptz NOT NULL DEFAULT now()
                );",
                // One extent is worked on by one job at a time, whatever the reasons.
                @"CREATE UNIQUE INDEX IF NOT EXISTS ux_storage_jobs_extent ON storage_jobs (extent_id) WHERE extent_id IS NOT NULL AND state IN ('Queued', 'Running');",
                // One open job for each purpose: asking again gives the one that is there.
                @"CREATE UNIQUE INDEX IF NOT EXISTS ux_storage_jobs_purpose ON storage_jobs (kind, reason, COALESCE(storage_node_id, ''), COALESCE(volume_id, ''), COALESCE(container_id, ''), COALESCE(policy_id, ''), COALESCE(rebalance_plan_id, ''))
                    WHERE parent_job_id IS NULL AND state IN ('Queued', 'Running');",
                @"CREATE INDEX IF NOT EXISTS ix_storage_jobs_work ON storage_jobs (priority, created_utc) WHERE extent_id IS NOT NULL AND state IN ('Queued', 'Running');",
                @"CREATE INDEX IF NOT EXISTS ix_storage_jobs_parent ON storage_jobs (parent_job_id, state);",
                @"CREATE INDEX IF NOT EXISTS ix_storage_jobs_created ON storage_jobs (created_utc DESC, id DESC) WHERE parent_job_id IS NULL;",

                @"CREATE TABLE IF NOT EXISTS rebalance_plans (
                    id varchar(64) PRIMARY KEY,
                    state varchar(16) NOT NULL DEFAULT 'Planning',
                    tolerance_percent integer NOT NULL,
                    fill_before_min double precision NOT NULL DEFAULT 0,
                    fill_before_max double precision NOT NULL DEFAULT 0,
                    fill_after_min double precision NOT NULL DEFAULT 0,
                    fill_after_max double precision NOT NULL DEFAULT 0,
                    total_moves bigint NOT NULL DEFAULT 0,
                    completed_moves bigint NOT NULL DEFAULT 0,
                    failed_moves bigint NOT NULL DEFAULT 0,
                    total_bytes bigint NOT NULL DEFAULT 0,
                    completed_bytes bigint NOT NULL DEFAULT 0,
                    job_id varchar(64),
                    error text,
                    created_utc timestamptz NOT NULL DEFAULT now(),
                    started_utc timestamptz,
                    completed_utc timestamptz,
                    last_update_utc timestamptz NOT NULL DEFAULT now()
                );",
                @"CREATE UNIQUE INDEX IF NOT EXISTS ux_rebalance_plans_active ON rebalance_plans ((true)) WHERE state IN ('Running', 'Paused');",
                @"CREATE TABLE IF NOT EXISTS rebalance_moves (
                    id varchar(64) PRIMARY KEY,
                    plan_id varchar(64) NOT NULL REFERENCES rebalance_plans(id) ON DELETE CASCADE,
                    extent_id varchar(64) NOT NULL,
                    shard_index integer NOT NULL,
                    generation integer NOT NULL,
                    source_volume_id varchar(64) NOT NULL,
                    destination_volume_id varchar(64) NOT NULL,
                    size_bytes bigint NOT NULL,
                    state varchar(16) NOT NULL DEFAULT 'Pending',
                    node_id varchar(64),
                    claimed_until_utc timestamptz,
                    error text,
                    error_code varchar(32),
                    error_context text,
                    created_utc timestamptz NOT NULL DEFAULT now(),
                    last_update_utc timestamptz NOT NULL DEFAULT now()
                );",
                @"CREATE INDEX IF NOT EXISTS ix_rebalance_moves_plan ON rebalance_moves (plan_id, state, id);",

                // Files without a row, as the last comparison with each inventory found them.
                @"CREATE TABLE IF NOT EXISTS orphan_shards (
                    storage_node_id varchar(64) NOT NULL REFERENCES storage_nodes(id) ON DELETE CASCADE,
                    volume_id varchar(64) NOT NULL,
                    extent_id varchar(64) NOT NULL,
                    shard_index integer NOT NULL,
                    generation integer NOT NULL,
                    size_bytes bigint NOT NULL,
                    last_write_utc timestamptz NOT NULL,
                    found_utc timestamptz NOT NULL DEFAULT now(),
                    PRIMARY KEY (storage_node_id, extent_id, shard_index, generation)
                );"
            };
        }

        private static List<string> ObjectAttributes()
        {
            // S3_IMPROVEMENTS_PLAN.md S06 (D2). A pure addition: every existing object, version, and upload has no user
            // metadata, content headers, checksum, or part layout (every new column is nullable, every child table
            // starts empty), so nothing already stored changes. The fields belong to each version of an object, as tags
            // do. Every statement is idempotent.
            return new List<string>
            {
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS content_disposition text;",
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS content_encoding text;",
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS content_language text;",
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS cache_control text;",
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS expires_header text;",
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS checksum_algorithm varchar(16);",
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS checksum_value varchar(128);",
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS checksum_type varchar(16);",

                // x-amz-meta-* user metadata, one row per name, like extent_tags.
                @"CREATE TABLE IF NOT EXISTS extent_user_metadata (
                    id bigserial PRIMARY KEY,
                    extent_id varchar(64) NOT NULL REFERENCES extents(id) ON DELETE CASCADE,
                    container_id varchar(64) NOT NULL,
                    meta_key varchar(2048) NOT NULL,
                    meta_value text NOT NULL
                );",
                @"CREATE INDEX IF NOT EXISTS ix_extent_user_metadata_extent ON extent_user_metadata (extent_id);",

                // The part layout of an object assembled by a multipart upload (S14 part reads, S11 part checksums).
                @"CREATE TABLE IF NOT EXISTS extent_parts (
                    extent_id varchar(64) NOT NULL REFERENCES extents(id) ON DELETE CASCADE,
                    part_number integer NOT NULL,
                    size_bytes bigint NOT NULL,
                    checksum varchar(128),
                    PRIMARY KEY (extent_id, part_number)
                );",

                // What CreateMultipartUpload gives the completed object, and each staged part's checksum.
                @"ALTER TABLE multipart_uploads ADD COLUMN IF NOT EXISTS content_disposition text;",
                @"ALTER TABLE multipart_uploads ADD COLUMN IF NOT EXISTS content_encoding text;",
                @"ALTER TABLE multipart_uploads ADD COLUMN IF NOT EXISTS content_language text;",
                @"ALTER TABLE multipart_uploads ADD COLUMN IF NOT EXISTS cache_control text;",
                @"ALTER TABLE multipart_uploads ADD COLUMN IF NOT EXISTS expires_header text;",
                @"ALTER TABLE multipart_uploads ADD COLUMN IF NOT EXISTS checksum_algorithm varchar(16);",
                @"ALTER TABLE multipart_uploads ADD COLUMN IF NOT EXISTS checksum_type varchar(16);",
                @"CREATE TABLE IF NOT EXISTS multipart_upload_user_metadata (
                    id bigserial PRIMARY KEY,
                    upload_id varchar(64) NOT NULL REFERENCES multipart_uploads(id) ON DELETE CASCADE,
                    meta_key varchar(2048) NOT NULL,
                    meta_value text NOT NULL
                );",
                @"CREATE INDEX IF NOT EXISTS ix_multipart_upload_user_metadata_upload ON multipart_upload_user_metadata (upload_id);",
                @"ALTER TABLE multipart_parts ADD COLUMN IF NOT EXISTS checksum varchar(128);"
            };
        }

        private static List<string> ObjectVersioning()
        {
            // S3_VERSIONING_PLAN.md V0/V1. A pure addition: every existing container is unversioned with no retention
            // and zero versioning counters, and every existing extent is the null version (version_id 'null', not a
            // marker, never noncurrent). version_seq orders the versions of a key cluster-wide; existing rows take
            // distinct values from the sequence as the column is added. Every statement is idempotent.
            return new List<string>
            {
                @"ALTER TABLE containers ADD COLUMN IF NOT EXISTS versioning_state varchar(16) NOT NULL DEFAULT 'Unversioned';",
                @"ALTER TABLE containers ADD COLUMN IF NOT EXISTS noncurrent_version_expiration_days integer;",
                @"ALTER TABLE containers ADD COLUMN IF NOT EXISTS newer_noncurrent_versions integer;",
                @"ALTER TABLE containers ADD COLUMN IF NOT EXISTS expired_object_delete_marker_cleanup boolean NOT NULL DEFAULT false;",
                @"ALTER TABLE containers ADD COLUMN IF NOT EXISTS noncurrent_version_count bigint NOT NULL DEFAULT 0;",
                @"ALTER TABLE containers ADD COLUMN IF NOT EXISTS noncurrent_bytes bigint NOT NULL DEFAULT 0;",
                @"ALTER TABLE containers ADD COLUMN IF NOT EXISTS delete_marker_count bigint NOT NULL DEFAULT 0;",

                @"CREATE SEQUENCE IF NOT EXISTS extents_version_seq AS bigint;",
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS version_id varchar(64) NOT NULL DEFAULT 'null';",
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS version_seq bigint NOT NULL DEFAULT nextval('extents_version_seq');",
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS is_delete_marker boolean NOT NULL DEFAULT false;",
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS noncurrent_since_utc timestamptz;",
                @"ALTER SEQUENCE extents_version_seq OWNED BY extents.version_seq;",

                // A backup taken with every version (BackupCreateRequest.IncludeVersions) says so when read back.
                @"ALTER TABLE backups ADD COLUMN IF NOT EXISTS include_versions boolean NOT NULL DEFAULT false;",

                // Version lookups by ID and ListObjectVersions (key order, newest first within a key).
                @"CREATE INDEX IF NOT EXISTS ix_extents_versions ON extents (container_id, object_key, version_seq DESC);"
            };
        }

        private static List<string> NativeDataTypesWithBackups()
        {
            List<string> statements = NativeDataTypes();
            statements.AddRange(BinaryKeyColumns());
            statements.AddRange(BackupsAndReferences());
            statements.AddRange(QueryEngineChangeLog());
            statements.AddRange(AnalyticsTables());
            return statements;
        }

        private static List<string> QueryEngineChangeLog()
        {
            // D32 (M11E-08). Migration 7 is unreleased, so the Query Engine's catalog version and change log join it;
            // every statement is idempotent. Triggers on extents log each hash or JSON key a transaction writes,
            // renames, expires, or deletes (when its container has an index), with the transaction id, so every
            // node's index cache sees every committed write on any protocol without the write paths knowing.
            return new List<string>
            {
                @"ALTER TABLE search_synonyms ADD COLUMN IF NOT EXISTS ordinal bigserial;",
                @"CREATE TABLE IF NOT EXISTS search_catalog (
                    container_id varchar(64) PRIMARY KEY,
                    version bigint NOT NULL DEFAULT 0
                );",
                @"CREATE TABLE IF NOT EXISTS search_changes (
                    container_id varchar(64) NOT NULL,
                    object_key bytea NOT NULL,
                    xid xid8 NOT NULL,
                    changed_utc timestamptz NOT NULL DEFAULT now(),
                    PRIMARY KEY (container_id, object_key)
                );",
                @"CREATE INDEX IF NOT EXISTS ix_search_changes_xid ON search_changes (container_id, xid);",
                @"CREATE INDEX IF NOT EXISTS ix_search_changes_age ON search_changes (changed_utc);",
                @"CREATE OR REPLACE FUNCTION pepperx_search_log() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'INSERT' OR TG_OP = 'UPDATE' THEN
                        IF EXISTS (SELECT 1 FROM search_indexes WHERE container_id = NEW.container_id) THEN
                            INSERT INTO search_changes (container_id, object_key, xid, changed_utc)
                            VALUES (NEW.container_id, NEW.object_key, pg_current_xact_id(), now())
                            ON CONFLICT (container_id, object_key) DO UPDATE SET xid = EXCLUDED.xid, changed_utc = EXCLUDED.changed_utc;
                        END IF;
                    END IF;
                    IF TG_OP = 'DELETE' OR (TG_OP = 'UPDATE' AND (OLD.object_key <> NEW.object_key OR OLD.container_id <> NEW.container_id)) THEN
                        IF EXISTS (SELECT 1 FROM search_indexes WHERE container_id = OLD.container_id) THEN
                            INSERT INTO search_changes (container_id, object_key, xid, changed_utc)
                            VALUES (OLD.container_id, OLD.object_key, pg_current_xact_id(), now())
                            ON CONFLICT (container_id, object_key) DO UPDATE SET xid = EXCLUDED.xid, changed_utc = EXCLUDED.changed_utc;
                        END IF;
                    END IF;
                    RETURN NULL;
                END;
                $$;",
                @"CREATE OR REPLACE TRIGGER trg_extents_search_insert AFTER INSERT ON extents FOR EACH ROW
                    WHEN (NEW.value_type IN (1, 6)) EXECUTE FUNCTION pepperx_search_log();",
                @"CREATE OR REPLACE TRIGGER trg_extents_search_delete AFTER DELETE ON extents FOR EACH ROW
                    WHEN (OLD.value_type IN (1, 6)) EXECUTE FUNCTION pepperx_search_log();",
                @"CREATE OR REPLACE TRIGGER trg_extents_search_update AFTER UPDATE OF state, version, object_key, container_id, expires_utc, value_type ON extents FOR EACH ROW
                    WHEN (OLD.value_type IN (1, 6) OR NEW.value_type IN (1, 6)) EXECUTE FUNCTION pepperx_search_log();"
            };
        }

        private static List<string> BinaryKeyColumns()
        {
            // D39 (M24-04). Keys are byte strings: extents.object_key becomes bytea (search_changes.object_key and
            // ts_rules.destination_key are created as bytea). v0.1.4 keys keep their exact bytes through
            // convert_to(..., 'UTF8'). The two indexes that cannot take bytea (text_pattern_ops, hashtext(text)) are
            // dropped first and recreated over bytea. This runs before QueryEngineChangeLog: PostgreSQL refuses to
            // change the type of a column named in a trigger's column list. The ALTER rewrites extents under an
            // exclusive lock on upgrade. Every statement is idempotent.
            return new List<string>
            {
                @"DROP INDEX IF EXISTS ix_extents_container_state_key;",
                @"DROP INDEX IF EXISTS ix_extents_scan;",
                @"DO $$ BEGIN
                    IF (SELECT data_type FROM information_schema.columns
                        WHERE table_schema = current_schema() AND table_name = 'extents' AND column_name = 'object_key') <> 'bytea' THEN
                        ALTER TABLE extents ALTER COLUMN object_key TYPE bytea USING convert_to(object_key, 'UTF8');
                    END IF;
                END $$;",
                // Listing, prefix ranges, and ORDER BY object_key (unsigned byte order).
                @"CREATE INDEX IF NOT EXISTS ix_extents_container_state_key ON extents (container_id, state, object_key);",
                // Key-space SCAN and RANDOMKEY: the cursor is a 32-bit hash of the key's bytes, so a page is an index
                // range read rather than a pass over the container. The expression must match EngineQueries exactly.
                @"CREATE INDEX IF NOT EXISTS ix_extents_scan ON extents (container_id, ((hashtext(encode(object_key, 'hex'))::bigint & 4294967295)), object_key) WHERE state = 'Active';"
            };
        }

        private static List<string> BackupsAndReferences()
        {
            // D37 (M8A-01). Migration 7 is unreleased, so backups and extent references join it. Every statement is
            // idempotent, so a database already at an earlier build of migration 7 is not re-run; the version
            // gate applies them to fresh and v0.1.4 databases alike.
            return new List<string>
            {
                // An extent row can outlive its container: a backup may still reference the extent after the
                // container is deleted. The application checks the container when it makes a row live instead
                // (PostgresqlExtentMethods.InsertExtentAsync), so no live row ever points at a missing container.
                @"ALTER TABLE extents DROP CONSTRAINT IF EXISTS extents_container_id_fkey;",

                // Snapshot extents: one row per snapshot of a structured value (state 'Snapshot' while it is the
                // value's current snapshot), naming the live value it was taken from.
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS source_extent_id varchar(64);",
                @"CREATE INDEX IF NOT EXISTS ix_extents_source ON extents (source_extent_id) WHERE source_extent_id IS NOT NULL;",

                // A row restored from a backup shares the file of the extent it was restored from. The owner cannot
                // be dropped while a sharing row exists, and the reference check finds sharing rows by this index.
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS file_extent_id varchar(64) REFERENCES extents(id) ON DELETE RESTRICT;",
                @"CREATE INDEX IF NOT EXISTS ix_extents_file_extent ON extents (file_extent_id) WHERE file_extent_id IS NOT NULL;",

                // The janitor's two scans: intent rows past their timeout, and retained extents whose last reference
                // went away.
                @"CREATE INDEX IF NOT EXISTS ix_extents_pending ON extents (last_update_utc) WHERE state = 'Pending';",
                @"CREATE INDEX IF NOT EXISTS ix_extents_retained ON extents (id) WHERE state = 'Retained';",

                @"CREATE TABLE IF NOT EXISTS backups (
                    id varchar(64) PRIMARY KEY,
                    name varchar(255) NOT NULL,
                    container_id varchar(64),
                    container_name varchar(255),
                    state varchar(16) NOT NULL,
                    node_id varchar(64),
                    created_utc timestamptz NOT NULL DEFAULT now(),
                    completed_utc timestamptz,
                    expires_utc timestamptz,
                    object_count bigint NOT NULL DEFAULT 0,
                    total_bytes bigint NOT NULL DEFAULT 0,
                    extent_count bigint NOT NULL DEFAULT 0,
                    planned_objects bigint NOT NULL DEFAULT 0,
                    processed_objects bigint NOT NULL DEFAULT 0,
                    export_location text,
                    error text,
                    last_update_utc timestamptz NOT NULL DEFAULT now()
                );",
                @"CREATE INDEX IF NOT EXISTS ix_backups_created ON backups (created_utc DESC, id DESC);",
                @"CREATE INDEX IF NOT EXISTS ix_backups_expires ON backups (expires_utc) WHERE expires_utc IS NOT NULL;",

                // Deleting a backup releases its references (CASCADE); the database refuses to drop an extent a
                // backup still needs (RESTRICT). Whether an extent is referenced is computed with indexed EXISTS
                // checks, never stored, so it cannot drift after a crash.
                @"CREATE TABLE IF NOT EXISTS backup_extents (
                    backup_id varchar(64) NOT NULL REFERENCES backups(id) ON DELETE CASCADE,
                    extent_id varchar(64) NOT NULL REFERENCES extents(id) ON DELETE RESTRICT,
                    PRIMARY KEY (backup_id, extent_id)
                );",
                @"CREATE INDEX IF NOT EXISTS ix_backup_extents_extent ON backup_extents (extent_id);"
            };
        }

        private static List<string> SnapshotsAndClones()
        {
            return new List<string>
            {
                @"CREATE TABLE IF NOT EXISTS snapshots (
                    id varchar(64) PRIMARY KEY,
                    container_id varchar(64) NOT NULL,
                    container_name varchar(255) NOT NULL,
                    name varchar(255) NOT NULL,
                    description text,
                    state varchar(16) NOT NULL,
                    kind varchar(16) NOT NULL,
                    node_id varchar(64),
                    as_of_utc timestamptz,
                    completed_utc timestamptz,
                    expires_utc timestamptz,
                    object_count bigint NOT NULL DEFAULT 0,
                    version_count bigint NOT NULL DEFAULT 0,
                    total_bytes bigint NOT NULL DEFAULT 0,
                    exclusive_bytes bigint,
                    exclusive_utc timestamptz,
                    schedule_id varchar(64),
                    capture_stall_ms double precision NOT NULL DEFAULT 0,
                    manifest_location text,
                    error text,
                    created_utc timestamptz NOT NULL DEFAULT now(),
                    last_update_utc timestamptz NOT NULL DEFAULT now()
                );",
                @"CREATE UNIQUE INDEX IF NOT EXISTS ux_snapshots_container_name ON snapshots (container_id, name);",
                @"CREATE INDEX IF NOT EXISTS ix_snapshots_container ON snapshots (container_id, id DESC);",
                @"CREATE INDEX IF NOT EXISTS ix_snapshots_expires ON snapshots (expires_utc) WHERE expires_utc IS NOT NULL;",
                // The reclaimer asks, for every extent it would destroy, whether a capture of its container is running (so the
                // extent is kept until the capture has referenced what it needs). The partial index keeps that one lookup.
                @"CREATE INDEX IF NOT EXISTS ix_snapshots_capturing ON snapshots (container_id) WHERE state = 'Capturing';",

                // One row per key and version a snapshot holds. The record is the object's metadata at the snapshot's instant (the
                // same record a backup exports); extent_id holds its payload (a string's own extent, a structured value's snapshot
                // file) so the reclaimer keeps it, and is null for a delete marker. Deleting a snapshot drops its rows (CASCADE);
                // the database refuses to drop an extent a snapshot still holds (RESTRICT).
                @"CREATE TABLE IF NOT EXISTS snapshot_entries (
                    snapshot_id varchar(64) NOT NULL REFERENCES snapshots(id) ON DELETE CASCADE,
                    object_key bytea NOT NULL,
                    version_seq bigint NOT NULL,
                    state varchar(16) NOT NULL,
                    value_type smallint NOT NULL,
                    extent_id varchar(64) REFERENCES extents(id) ON DELETE RESTRICT,
                    size_bytes bigint NOT NULL DEFAULT 0,
                    expires_utc timestamptz,
                    record jsonb NOT NULL,
                    PRIMARY KEY (snapshot_id, object_key, version_seq)
                );",
                @"CREATE INDEX IF NOT EXISTS ix_snapshot_entries_current ON snapshot_entries (snapshot_id, object_key) WHERE state = 'Active';",
                @"CREATE INDEX IF NOT EXISTS ix_snapshot_entries_extent ON snapshot_entries (extent_id) WHERE extent_id IS NOT NULL;",

                @"CREATE TABLE IF NOT EXISTS snapshot_schedules (
                    id varchar(64) PRIMARY KEY,
                    container_id varchar(64) NOT NULL,
                    container_name varchar(255) NOT NULL,
                    name varchar(64) NOT NULL,
                    cron varchar(128) NOT NULL,
                    keep_last integer,
                    keep_hourly integer,
                    keep_daily integer,
                    keep_weekly integer,
                    enabled boolean NOT NULL DEFAULT true,
                    next_run_utc timestamptz,
                    last_run_utc timestamptz,
                    last_snapshot_id varchar(64),
                    last_error text,
                    created_utc timestamptz NOT NULL DEFAULT now(),
                    last_update_utc timestamptz NOT NULL DEFAULT now()
                );",
                @"CREATE UNIQUE INDEX IF NOT EXISTS ux_snapshot_schedules_container_name ON snapshot_schedules (container_id, name);",
                @"CREATE INDEX IF NOT EXISTS ix_snapshot_schedules_due ON snapshot_schedules (next_run_utc) WHERE enabled;",

                @"CREATE TABLE IF NOT EXISTS clones (
                    container_id varchar(64) PRIMARY KEY,
                    container_name varchar(255) NOT NULL,
                    source_container_id varchar(64) NOT NULL,
                    source_container_name varchar(255) NOT NULL,
                    source_snapshot_id varchar(64) NOT NULL,
                    source_snapshot_name varchar(255) NOT NULL,
                    implicit_snapshot boolean NOT NULL DEFAULT false,
                    keep_snapshot boolean NOT NULL DEFAULT false,
                    state varchar(16) NOT NULL,
                    total_objects bigint NOT NULL DEFAULT 0,
                    copied_objects bigint NOT NULL DEFAULT 0,
                    copied_bytes bigint NOT NULL DEFAULT 0,
                    failed_objects bigint NOT NULL DEFAULT 0,
                    error text,
                    node_id varchar(64),
                    created_utc timestamptz NOT NULL DEFAULT now(),
                    completed_utc timestamptz,
                    last_update_utc timestamptz NOT NULL DEFAULT now()
                );",
                @"CREATE INDEX IF NOT EXISTS ix_clones_source ON clones (source_container_id, created_utc DESC);",
                @"CREATE INDEX IF NOT EXISTS ix_clones_copying ON clones (last_update_utc) WHERE state = 'Copying';"
            };
        }

        private static List<string> NativeDataTypes()
        {
            return new List<string>
            {
                // Every existing row is a string (value_type 0) at version 0, so the migration is a pure
                // addition for a v0.1.4 database. size_bytes of a structured value carries its member bytes,
                // so container byte counters keep meaning "bytes held".
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS value_type smallint NOT NULL DEFAULT 0;",
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS version bigint NOT NULL DEFAULT 0;",
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS member_count bigint NOT NULL DEFAULT 0;",
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS member_bytes bigint NOT NULL DEFAULT 0;",
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS snapshot_utc timestamptz;",
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS encoding_hint varchar(16);",
                // Snapshot pickup: live structured values whose snapshot is missing or older than their last
                // change. Proportional to the dirty set, not to the table.
                @"CREATE INDEX IF NOT EXISTS ix_extents_snapshot_stale ON extents (last_update_utc) WHERE state = 'Active' AND value_type <> 0 AND (snapshot_utc IS NULL OR snapshot_utc < last_update_utc);",
                // The key-space SCAN index (ix_extents_scan) is created in BinaryKeyColumns, once object_key is bytea.

                // Core Redis types. Member values are bytea and binary-safe; every table is keyed by the
                // extent id of the value's extents row and cascades from it, so purging the row purges the value.
                @"CREATE TABLE IF NOT EXISTS hash_fields (
                    extent_id varchar(64) NOT NULL REFERENCES extents(id) ON DELETE CASCADE,
                    field bytea NOT NULL,
                    value bytea NOT NULL,
                    expires_utc timestamptz,
                    ordinal bigserial,
                    PRIMARY KEY (extent_id, field)
                );",
                @"CREATE INDEX IF NOT EXISTS ix_hash_fields_expiry ON hash_fields (expires_utc) WHERE expires_utc IS NOT NULL;",

                @"CREATE TABLE IF NOT EXISTS list_items (
                    extent_id varchar(64) NOT NULL REFERENCES extents(id) ON DELETE CASCADE,
                    position bigint NOT NULL,
                    value bytea NOT NULL,
                    PRIMARY KEY (extent_id, position)
                );",

                @"CREATE TABLE IF NOT EXISTS set_members (
                    extent_id varchar(64) NOT NULL REFERENCES extents(id) ON DELETE CASCADE,
                    member bytea NOT NULL,
                    PRIMARY KEY (extent_id, member)
                );",
                // Set-member expiry (D36): null when the member does not expire. The first index serves the
                // sweeper's due-member scan, the second the per-set purge on access.
                @"ALTER TABLE set_members ADD COLUMN IF NOT EXISTS expires_utc timestamptz NULL;",
                @"CREATE INDEX IF NOT EXISTS ix_set_members_expiry ON set_members (expires_utc) WHERE expires_utc IS NOT NULL;",
                @"CREATE INDEX IF NOT EXISTS ix_set_members_expiring ON set_members (extent_id) WHERE expires_utc IS NOT NULL;",

                @"CREATE TABLE IF NOT EXISTS zset_members (
                    extent_id varchar(64) NOT NULL REFERENCES extents(id) ON DELETE CASCADE,
                    member bytea NOT NULL,
                    score double precision NOT NULL,
                    PRIMARY KEY (extent_id, member)
                );",
                @"CREATE INDEX IF NOT EXISTS ix_zset_order ON zset_members (extent_id, score, member);",

                // Stream ids are two unsigned 64-bit parts. Each part is stored order-preserving in a signed
                // bigint with its sign bit flipped (see PostgresqlStreamMethods), so ORDER BY matches Redis.
                @"CREATE TABLE IF NOT EXISTS stream_entries (
                    extent_id varchar(64) NOT NULL REFERENCES extents(id) ON DELETE CASCADE,
                    id_ms bigint NOT NULL,
                    id_seq bigint NOT NULL,
                    fields bytea NOT NULL,
                    PRIMARY KEY (extent_id, id_ms, id_seq)
                );",
                @"CREATE TABLE IF NOT EXISTS stream_meta (
                    extent_id varchar(64) PRIMARY KEY REFERENCES extents(id) ON DELETE CASCADE,
                    last_id_ms bigint NOT NULL,
                    last_id_seq bigint NOT NULL,
                    max_deleted_ms bigint NOT NULL,
                    max_deleted_seq bigint NOT NULL,
                    entries_added bigint NOT NULL DEFAULT 0
                );",
                @"CREATE TABLE IF NOT EXISTS stream_groups (
                    extent_id varchar(64) NOT NULL REFERENCES extents(id) ON DELETE CASCADE,
                    name bytea NOT NULL,
                    last_delivered_ms bigint NOT NULL,
                    last_delivered_seq bigint NOT NULL,
                    entries_read bigint,
                    PRIMARY KEY (extent_id, name)
                );",
                @"CREATE TABLE IF NOT EXISTS stream_consumers (
                    extent_id varchar(64) NOT NULL,
                    group_name bytea NOT NULL,
                    name bytea NOT NULL,
                    seen_utc timestamptz NOT NULL DEFAULT now(),
                    active_utc timestamptz,
                    PRIMARY KEY (extent_id, group_name, name),
                    FOREIGN KEY (extent_id, group_name) REFERENCES stream_groups(extent_id, name) ON DELETE CASCADE
                );",
                // A pending entry belongs to a consumer: deleting the consumer (XGROUP DELCONSUMER) or its group
                // deletes its pending entries, as Redis does.
                @"CREATE TABLE IF NOT EXISTS stream_pending (
                    extent_id varchar(64) NOT NULL,
                    group_name bytea NOT NULL,
                    id_ms bigint NOT NULL,
                    id_seq bigint NOT NULL,
                    consumer bytea NOT NULL,
                    delivered_unix_ms bigint NOT NULL,
                    delivery_count bigint NOT NULL DEFAULT 1,
                    PRIMARY KEY (extent_id, group_name, id_ms, id_seq),
                    FOREIGN KEY (extent_id, group_name, consumer) REFERENCES stream_consumers(extent_id, group_name, name) ON DELETE CASCADE
                );",
                @"CREATE INDEX IF NOT EXISTS ix_stream_pending_consumer ON stream_pending (extent_id, group_name, consumer, id_ms, id_seq);",

                // JSON (D28): the canonical document text.
                @"CREATE TABLE IF NOT EXISTS json_documents (
                    extent_id varchar(64) PRIMARY KEY REFERENCES extents(id) ON DELETE CASCADE,
                    document bytea NOT NULL
                );",

                // Probabilistic types (D29): parameters and counters, and the sketch bytes in 1 MiB pages.
                @"CREATE TABLE IF NOT EXISTS sketch_meta (
                    extent_id varchar(64) PRIMARY KEY REFERENCES extents(id) ON DELETE CASCADE,
                    kind smallint NOT NULL,
                    parameters jsonb NOT NULL DEFAULT '{}',
                    counters jsonb NOT NULL DEFAULT '{}',
                    page_size_bytes integer NOT NULL DEFAULT 1048576,
                    total_bytes bigint NOT NULL DEFAULT 0
                );",
                @"CREATE TABLE IF NOT EXISTS sketch_pages (
                    extent_id varchar(64) NOT NULL REFERENCES extents(id) ON DELETE CASCADE,
                    page_number integer NOT NULL,
                    page bytea NOT NULL,
                    PRIMARY KEY (extent_id, page_number)
                );",

                // Time series (D30).
                @"CREATE TABLE IF NOT EXISTS ts_samples (
                    extent_id varchar(64) NOT NULL REFERENCES extents(id) ON DELETE CASCADE,
                    ts bigint NOT NULL,
                    value double precision NOT NULL,
                    PRIMARY KEY (extent_id, ts)
                );",
                @"CREATE TABLE IF NOT EXISTS ts_meta (
                    extent_id varchar(64) PRIMARY KEY REFERENCES extents(id) ON DELETE CASCADE,
                    retention_ms bigint NOT NULL DEFAULT 0,
                    chunk_size_bytes integer NOT NULL DEFAULT 4096,
                    duplicate_policy varchar(16),
                    ignore_max_time_diff_ms bigint NOT NULL DEFAULT 0,
                    ignore_max_val_diff double precision NOT NULL DEFAULT 0,
                    encoding varchar(16) NOT NULL DEFAULT 'COMPRESSED',
                    total_samples bigint NOT NULL DEFAULT 0,
                    first_ts bigint,
                    last_ts bigint
                );",
                @"CREATE TABLE IF NOT EXISTS ts_labels (
                    extent_id varchar(64) NOT NULL REFERENCES extents(id) ON DELETE CASCADE,
                    container_id varchar(64) NOT NULL,
                    name text NOT NULL,
                    value text NOT NULL,
                    PRIMARY KEY (extent_id, name)
                );",
                @"CREATE INDEX IF NOT EXISTS ix_ts_labels_lookup ON ts_labels (container_id, name, value, extent_id);",
                @"CREATE TABLE IF NOT EXISTS ts_rules (
                    source_extent_id varchar(64) NOT NULL REFERENCES extents(id) ON DELETE CASCADE,
                    destination_key bytea NOT NULL,
                    aggregator varchar(16) NOT NULL,
                    bucket_duration_ms bigint NOT NULL,
                    alignment_ms bigint NOT NULL DEFAULT 0,
                    PRIMARY KEY (source_extent_id, destination_key)
                );",
                // M11C-02: a rule's open-bucket state (CompactionRule.WriteState) so compaction continues across
                // commands and nodes, and the order labels and rules were given in (TS.INFO lists them that way).
                @"ALTER TABLE ts_rules ADD COLUMN IF NOT EXISTS state bytea;",
                @"ALTER TABLE ts_rules ADD COLUMN IF NOT EXISTS position integer NOT NULL DEFAULT 0;",
                @"ALTER TABLE ts_labels ADD COLUMN IF NOT EXISTS position integer NOT NULL DEFAULT 0;",
                @"CREATE INDEX IF NOT EXISTS ix_ts_rules_destination ON ts_rules (destination_key);",

                // Vector sets (D31).
                @"CREATE TABLE IF NOT EXISTS vset_meta (
                    extent_id varchar(64) PRIMARY KEY REFERENCES extents(id) ON DELETE CASCADE,
                    dimensions integer NOT NULL,
                    reduced_dimensions integer,
                    quantization varchar(8) NOT NULL DEFAULT 'Q8',
                    projection bytea,
                    m integer NOT NULL DEFAULT 16,
                    ef_construction integer NOT NULL DEFAULT 200
                );",
                @"CREATE TABLE IF NOT EXISTS vset_elements (
                    extent_id varchar(64) NOT NULL REFERENCES extents(id) ON DELETE CASCADE,
                    element bytea NOT NULL,
                    vector bytea NOT NULL,
                    attributes bytea,
                    PRIMARY KEY (extent_id, element)
                );",

                // Query Engine (D32). Index rows cascade from their container; posting rows cascade from both the
                // index and the indexed value.
                @"CREATE TABLE IF NOT EXISTS search_indexes (
                    id varchar(64) PRIMARY KEY,
                    container_id varchar(64) NOT NULL REFERENCES containers(id) ON DELETE CASCADE,
                    name varchar(512) NOT NULL,
                    definition jsonb NOT NULL DEFAULT '{}',
                    state varchar(16) NOT NULL DEFAULT 'Indexing',
                    aliases text[] NOT NULL DEFAULT '{}',
                    created_utc timestamptz NOT NULL DEFAULT now(),
                    last_update_utc timestamptz NOT NULL DEFAULT now()
                );",
                @"CREATE UNIQUE INDEX IF NOT EXISTS ux_search_indexes_name ON search_indexes (container_id, name);",
                @"CREATE TABLE IF NOT EXISTS search_terms (
                    index_id varchar(64) NOT NULL REFERENCES search_indexes(id) ON DELETE CASCADE,
                    field varchar(512) NOT NULL,
                    term text NOT NULL,
                    extent_id varchar(64) NOT NULL REFERENCES extents(id) ON DELETE CASCADE,
                    frequency integer NOT NULL DEFAULT 1,
                    positions integer[] NOT NULL DEFAULT '{}',
                    PRIMARY KEY (index_id, field, term, extent_id)
                );",
                @"CREATE INDEX IF NOT EXISTS ix_search_terms_extent ON search_terms (extent_id);",
                @"CREATE TABLE IF NOT EXISTS search_numeric (
                    index_id varchar(64) NOT NULL REFERENCES search_indexes(id) ON DELETE CASCADE,
                    field varchar(512) NOT NULL,
                    extent_id varchar(64) NOT NULL REFERENCES extents(id) ON DELETE CASCADE,
                    value double precision NOT NULL
                );",
                @"CREATE INDEX IF NOT EXISTS ix_search_numeric_value ON search_numeric (index_id, field, value);",
                @"CREATE INDEX IF NOT EXISTS ix_search_numeric_extent ON search_numeric (extent_id);",
                @"CREATE TABLE IF NOT EXISTS search_tags (
                    index_id varchar(64) NOT NULL REFERENCES search_indexes(id) ON DELETE CASCADE,
                    field varchar(512) NOT NULL,
                    tag text NOT NULL,
                    extent_id varchar(64) NOT NULL REFERENCES extents(id) ON DELETE CASCADE,
                    PRIMARY KEY (index_id, field, tag, extent_id)
                );",
                @"CREATE INDEX IF NOT EXISTS ix_search_tags_extent ON search_tags (extent_id);",
                @"CREATE TABLE IF NOT EXISTS search_geo (
                    index_id varchar(64) NOT NULL REFERENCES search_indexes(id) ON DELETE CASCADE,
                    field varchar(512) NOT NULL,
                    extent_id varchar(64) NOT NULL REFERENCES extents(id) ON DELETE CASCADE,
                    geohash bigint NOT NULL,
                    longitude double precision NOT NULL,
                    latitude double precision NOT NULL
                );",
                @"CREATE INDEX IF NOT EXISTS ix_search_geo_hash ON search_geo (index_id, field, geohash);",
                @"CREATE INDEX IF NOT EXISTS ix_search_geo_extent ON search_geo (extent_id);",
                @"CREATE TABLE IF NOT EXISTS search_vectors (
                    index_id varchar(64) NOT NULL REFERENCES search_indexes(id) ON DELETE CASCADE,
                    field varchar(512) NOT NULL,
                    extent_id varchar(64) NOT NULL REFERENCES extents(id) ON DELETE CASCADE,
                    vector bytea NOT NULL,
                    PRIMARY KEY (index_id, field, extent_id)
                );",
                @"CREATE INDEX IF NOT EXISTS ix_search_vectors_extent ON search_vectors (extent_id);",
                @"CREATE TABLE IF NOT EXISTS search_documents (
                    index_id varchar(64) NOT NULL REFERENCES search_indexes(id) ON DELETE CASCADE,
                    extent_id varchar(64) NOT NULL REFERENCES extents(id) ON DELETE CASCADE,
                    document_length integer NOT NULL DEFAULT 0,
                    score double precision NOT NULL DEFAULT 1,
                    payload bytea,
                    PRIMARY KEY (index_id, extent_id)
                );",
                @"CREATE INDEX IF NOT EXISTS ix_search_documents_extent ON search_documents (extent_id);",
                @"CREATE TABLE IF NOT EXISTS search_dictionaries (
                    container_id varchar(64) NOT NULL REFERENCES containers(id) ON DELETE CASCADE,
                    dictionary varchar(512) NOT NULL,
                    term text NOT NULL,
                    PRIMARY KEY (container_id, dictionary, term)
                );",
                @"CREATE TABLE IF NOT EXISTS search_synonyms (
                    index_id varchar(64) NOT NULL REFERENCES search_indexes(id) ON DELETE CASCADE,
                    group_id varchar(512) NOT NULL,
                    term text NOT NULL,
                    PRIMARY KEY (index_id, group_id, term)
                );"
            };
        }

        private static List<string> AnalyticsTables()
        {
            // M25-04. Analytics rollups of every tier (1, 15, 60, 360 minutes), one row set per node and bucket,
            // written only by the owning node. Each flush also writes cube rows: per protocol with operation '' and
            // all protocols with protocol 0 (always present for a flushed minute, so it marks the node's last
            // flush). No foreign keys: a container id can be "(other)" and rows outlive deleted containers until
            // retention removes them. Histograms use AnalyticsHistogramCodec. Every statement is idempotent.
            return new List<string>
            {
                @"CREATE TABLE IF NOT EXISTS analytics_rollups (
                    tier smallint NOT NULL,
                    bucket_utc timestamptz NOT NULL,
                    node_id varchar(64) NOT NULL,
                    protocol smallint NOT NULL,
                    operation varchar(160) NOT NULL,
                    status_class smallint NOT NULL,
                    request_count bigint NOT NULL,
                    bytes_in bigint NOT NULL,
                    bytes_out bigint NOT NULL,
                    ttfb_sum_us bigint NOT NULL,
                    total_sum_us bigint NOT NULL,
                    total_max_us bigint NOT NULL,
                    ttfb_histogram bytea NOT NULL,
                    total_histogram bytea NOT NULL,
                    request_size_histogram bytea NOT NULL,
                    response_size_histogram bytea NOT NULL,
                    PRIMARY KEY (tier, bucket_utc, node_id, protocol, operation, status_class)
                );",
                @"CREATE TABLE IF NOT EXISTS analytics_container_rollups (
                    tier smallint NOT NULL,
                    bucket_utc timestamptz NOT NULL,
                    node_id varchar(64) NOT NULL,
                    container_id varchar(64) NOT NULL,
                    protocol smallint NOT NULL,
                    request_count bigint NOT NULL,
                    error_count bigint NOT NULL,
                    server_error_count bigint NOT NULL DEFAULT 0,
                    bytes_in bigint NOT NULL,
                    bytes_out bigint NOT NULL,
                    total_sum_us bigint NOT NULL,
                    total_histogram bytea NOT NULL,
                    PRIMARY KEY (tier, bucket_utc, node_id, container_id, protocol)
                );",
                @"CREATE TABLE IF NOT EXISTS analytics_samples (
                    tier smallint NOT NULL,
                    bucket_utc timestamptz NOT NULL,
                    scope_node_id varchar(64) NOT NULL,
                    metric smallint NOT NULL,
                    dimension varchar(160) NOT NULL DEFAULT '',
                    value_last bigint NOT NULL,
                    value_min bigint NOT NULL,
                    value_max bigint NOT NULL,
                    value_sum bigint NOT NULL,
                    sample_count int NOT NULL,
                    PRIMARY KEY (tier, bucket_utc, scope_node_id, metric, dimension)
                );",
                @"CREATE TABLE IF NOT EXISTS analytics_dimension_counts (
                    tier smallint NOT NULL,
                    bucket_utc timestamptz NOT NULL,
                    node_id varchar(64) NOT NULL,
                    kind smallint NOT NULL,
                    protocol smallint NOT NULL,
                    value varchar(160) NOT NULL,
                    count bigint NOT NULL,
                    PRIMARY KEY (tier, bucket_utc, node_id, kind, protocol, value)
                );",
                @"CREATE TABLE IF NOT EXISTS analytics_slow_requests (
                    id varchar(64) PRIMARY KEY,
                    node_id varchar(64) NOT NULL,
                    created_utc timestamptz NOT NULL,
                    protocol smallint NOT NULL,
                    operation varchar(160) NOT NULL,
                    container_id varchar(64),
                    container_name varchar(160),
                    object_key bytea,
                    status_class smallint NOT NULL,
                    status_code int NOT NULL,
                    ttfb_us bigint NOT NULL,
                    total_us bigint NOT NULL,
                    bytes_in bigint NOT NULL,
                    bytes_out bigint NOT NULL,
                    client varchar(160)
                );",
                @"CREATE INDEX IF NOT EXISTS ix_analytics_slow_created ON analytics_slow_requests (created_utc DESC);",
                @"CREATE TABLE IF NOT EXISTS analytics_top_keys (
                    tier smallint NOT NULL,
                    bucket_utc timestamptz NOT NULL,
                    node_id varchar(64) NOT NULL,
                    container_id varchar(64) NOT NULL,
                    object_key bytea NOT NULL,
                    count bigint NOT NULL,
                    error_bound bigint NOT NULL,
                    complete boolean NOT NULL DEFAULT false,
                    PRIMARY KEY (tier, bucket_utc, node_id, container_id, object_key)
                );"
            };
        }

        // A container's counters in several rows, so that concurrent writes to one container do not queue for its row (see
        // ContainerCounterQueries). What the columns of containers hold stays there and is added to the sum. Room is left in
        // each page so that an update stays on it and needs no index entry.
        private static List<string> ContainerCounterSlots()
        {
            return new List<string>
            {
                @"CREATE TABLE IF NOT EXISTS container_counters (
                    container_id varchar(64) NOT NULL REFERENCES containers(id) ON DELETE CASCADE,
                    slot smallint NOT NULL,
                    object_count bigint NOT NULL DEFAULT 0,
                    total_bytes bigint NOT NULL DEFAULT 0,
                    noncurrent_version_count bigint NOT NULL DEFAULT 0,
                    noncurrent_bytes bigint NOT NULL DEFAULT 0,
                    delete_marker_count bigint NOT NULL DEFAULT 0,
                    last_update_utc timestamptz NOT NULL DEFAULT now(),
                    PRIMARY KEY (container_id, slot)
                ) WITH (fillfactor = 50);"
            };
        }

        // The source of truth for EVALSHA on every node. A scope keeps the scripts of one tenant apart; the empty one is the
        // server's own. A row without "loaded" comes from EVAL and is deleted when the scope has too many.
        private static List<string> Scripts()
        {
            return new List<string>
            {
                @"CREATE TABLE IF NOT EXISTS scripts (
                    scope varchar(128) NOT NULL,
                    sha varchar(40) NOT NULL,
                    body bytea NOT NULL,
                    loaded boolean NOT NULL,
                    created_utc timestamptz NOT NULL DEFAULT now(),
                    last_used_utc timestamptz NOT NULL DEFAULT now(),
                    PRIMARY KEY (scope, sha)
                );",
                @"CREATE INDEX IF NOT EXISTS ix_scripts_last_used ON scripts (scope, last_used_utc) WHERE NOT loaded;"
            };
        }

        // The change log is written when the writing transaction commits (constraint triggers, under names of their own so that
        // replaying migration 7 does not meet them), and an index is created under a lock that a committing writer
        // of its container takes when it sees no index. So every write that is not visible in the snapshot of FT.CREATE is in the log, also
        // one whose transaction began before the index existed. Each row counts the writes of its key, from which every node computes the
        // same max_doc_id; an index keeps what was created with it (doc_base, the snapshot, the creation time) and what pruning removed.
        private static List<string> SearchChangesAtCommit()
        {
            return new List<string>
            {
                @"ALTER TABLE search_changes ADD COLUMN IF NOT EXISTS writes bigint NOT NULL DEFAULT 0;",
                @"ALTER TABLE search_changes ADD COLUMN IF NOT EXISTS value_type smallint;",
                @"ALTER TABLE search_indexes ADD COLUMN IF NOT EXISTS target smallint;",
                @"ALTER TABLE search_indexes ADD COLUMN IF NOT EXISTS prefixes bytea[];",
                @"ALTER TABLE search_indexes ADD COLUMN IF NOT EXISTS created_snapshot text;",
                @"ALTER TABLE search_indexes ADD COLUMN IF NOT EXISTS doc_base bigint;",
                @"ALTER TABLE search_indexes ADD COLUMN IF NOT EXISTS doc_pruned bigint NOT NULL DEFAULT 0;",
                @"CREATE OR REPLACE FUNCTION pepperx_search_indexed(c varchar) RETURNS boolean LANGUAGE plpgsql AS $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM search_indexes WHERE container_id = c) THEN
                        RETURN true;
                    END IF;
                    PERFORM pg_advisory_xact_lock_shared(1349552211, hashtext(c));
                    RETURN EXISTS (SELECT 1 FROM search_indexes WHERE container_id = c);
                END;
                $$;",
                @"CREATE OR REPLACE FUNCTION pepperx_search_log() RETURNS trigger LANGUAGE plpgsql AS $$
                DECLARE
                    counted bigint := 0;
                BEGIN
                    IF TG_OP = 'INSERT' OR TG_OP = 'UPDATE' THEN
                        IF pepperx_search_indexed(NEW.container_id) THEN
                            -- A command that changes a live value bumps its version once; one that creates it inserts the row and
                            -- then bumps it. A change of the expiry alone (EXPIRE, PERSIST) does not count, as in Redis.
                            IF TG_OP = 'UPDATE' AND NEW.state = 'Active' AND OLD.state = 'Active' AND NEW.version > OLD.version
                                AND OLD.object_key = NEW.object_key AND OLD.expires_utc IS NOT DISTINCT FROM NEW.expires_utc THEN
                                counted := 1;
                            END IF;
                            INSERT INTO search_changes (container_id, object_key, xid, changed_utc, writes, value_type)
                            VALUES (NEW.container_id, NEW.object_key, pg_current_xact_id(), now(), counted, NEW.value_type)
                            ON CONFLICT (container_id, object_key) DO UPDATE SET xid = EXCLUDED.xid, changed_utc = EXCLUDED.changed_utc,
                                writes = search_changes.writes + EXCLUDED.writes, value_type = EXCLUDED.value_type;
                        END IF;
                    END IF;
                    IF TG_OP = 'DELETE' OR (TG_OP = 'UPDATE' AND (OLD.object_key <> NEW.object_key OR OLD.container_id <> NEW.container_id)) THEN
                        IF pepperx_search_indexed(OLD.container_id) THEN
                            INSERT INTO search_changes (container_id, object_key, xid, changed_utc, writes, value_type)
                            VALUES (OLD.container_id, OLD.object_key, pg_current_xact_id(), now(), 0, OLD.value_type)
                            ON CONFLICT (container_id, object_key) DO UPDATE SET xid = EXCLUDED.xid, changed_utc = EXCLUDED.changed_utc;
                        END IF;
                    END IF;
                    RETURN NULL;
                END;
                $$;",
                @"DROP TRIGGER IF EXISTS trg_extents_search_insert ON extents;",
                @"DROP TRIGGER IF EXISTS trg_extents_search_delete ON extents;",
                @"DROP TRIGGER IF EXISTS trg_extents_search_update ON extents;",
                @"DROP TRIGGER IF EXISTS trg_extents_search_commit_insert ON extents;",
                @"DROP TRIGGER IF EXISTS trg_extents_search_commit_delete ON extents;",
                @"DROP TRIGGER IF EXISTS trg_extents_search_commit_update ON extents;",
                @"CREATE CONSTRAINT TRIGGER trg_extents_search_commit_insert AFTER INSERT ON extents DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
                    WHEN (NEW.value_type IN (1, 6)) EXECUTE FUNCTION pepperx_search_log();",
                @"CREATE CONSTRAINT TRIGGER trg_extents_search_commit_delete AFTER DELETE ON extents DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
                    WHEN (OLD.value_type IN (1, 6)) EXECUTE FUNCTION pepperx_search_log();",
                @"CREATE CONSTRAINT TRIGGER trg_extents_search_commit_update AFTER UPDATE OF state, version, object_key, container_id, expires_utc, value_type ON extents
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
                    WHEN (OLD.value_type IN (1, 6) OR NEW.value_type IN (1, 6)) EXECUTE FUNCTION pepperx_search_log();"
            };
        }

        // Follow-ups to migration 14. A row remembers the last write that indexed its key (indexed_xid), so that an index created with
        // SKIPINITIALSCAN holds exactly the keys written after it, and its rows are kept while their keys live. A write counts only when it
        // leaves a document to index: not the HDEL that empties a hash, nor a command its session names quiet (HPERSIST), as in Redis.
        // A transaction that is not READ COMMITTED cannot see an index created after its snapshot, so it logs every change. A
        // transaction that knows a container has no index, and holds the lock that keeps one from being created (a FLUSHDB, or the
        // first change it logged nothing for), names the container in pepperx.search_none: its changes there are not queued at all.
        private static List<string> SearchIndexingWrites()
        {
            return new List<string>
            {
                @"ALTER TABLE search_changes ADD COLUMN IF NOT EXISTS indexed_xid xid8;",
                @"UPDATE search_changes SET indexed_xid = xid WHERE writes > 0 AND indexed_xid IS NULL;",
                @"ALTER TABLE search_indexes ADD COLUMN IF NOT EXISTS skip_scan boolean NOT NULL DEFAULT false;",
                @"CREATE OR REPLACE FUNCTION pepperx_search_indexed(c varchar) RETURNS boolean LANGUAGE plpgsql AS $$
                DECLARE
                    none text := COALESCE(current_setting('pepperx.search_none', true), '');
                BEGIN
                    IF strpos(none, ' ' || c || ' ') > 0 THEN
                        RETURN false;
                    END IF;
                    IF EXISTS (SELECT 1 FROM search_indexes WHERE container_id = c) THEN
                        RETURN true;
                    END IF;
                    IF current_setting('transaction_isolation') <> 'read committed' THEN
                        RETURN true;
                    END IF;
                    PERFORM pg_advisory_xact_lock_shared(1349552211, hashtext(c));
                    IF EXISTS (SELECT 1 FROM search_indexes WHERE container_id = c) THEN
                        RETURN true;
                    END IF;
                    PERFORM set_config('pepperx.search_none', none || ' ' || c || ' ', true);
                    RETURN false;
                END;
                $$;",
                @"CREATE OR REPLACE FUNCTION pepperx_search_log() RETURNS trigger LANGUAGE plpgsql AS $$
                DECLARE
                    counted bigint := 0;
                    indexed boolean := false;
                BEGIN
                    -- Snapshot files, noncurrent versions, and deleted values have rows with the same key. Only the live row is indexed.
                    IF (TG_OP = 'INSERT' AND NEW.state <> 'Active') OR (TG_OP = 'UPDATE' AND OLD.state <> 'Active' AND NEW.state <> 'Active') THEN
                        RETURN NULL;
                    END IF;
                    -- A row that becomes live is a new value of the key: of a command, of a backup, or of an earlier version.
                    IF TG_OP = 'INSERT' THEN
                        indexed := true;
                    ELSIF TG_OP = 'UPDATE' THEN
                        indexed := OLD.state <> 'Active';
                    END IF;
                    IF TG_OP = 'INSERT' OR TG_OP = 'UPDATE' THEN
                        IF pepperx_search_indexed(NEW.container_id) THEN
                            -- A command that changes a live value bumps its version once; one that creates it inserts the row and
                            -- then bumps it. A change of the expiry alone (EXPIRE, PERSIST), the change that empties a hash, and a
                            -- change the session named quiet do not count, as in Redis.
                            IF TG_OP = 'UPDATE' AND NEW.state = 'Active' AND OLD.state = 'Active' AND NEW.version > OLD.version
                                AND OLD.object_key = NEW.object_key AND OLD.expires_utc IS NOT DISTINCT FROM NEW.expires_utc
                                AND (NEW.value_type <> 1 OR NEW.member_count > 0)
                                AND strpos(COALESCE(current_setting('pepperx.search_quiet', true), ''), ' ' || NEW.id || ':' || NEW.version || ' ') = 0 THEN
                                counted := 1;
                            END IF;
                            INSERT INTO search_changes (container_id, object_key, xid, changed_utc, writes, value_type, indexed_xid)
                            VALUES (NEW.container_id, NEW.object_key, pg_current_xact_id(), now(), counted, NEW.value_type,
                                CASE WHEN indexed OR counted > 0 THEN pg_current_xact_id() END)
                            ON CONFLICT (container_id, object_key) DO UPDATE SET xid = EXCLUDED.xid, changed_utc = EXCLUDED.changed_utc,
                                writes = search_changes.writes + EXCLUDED.writes, value_type = EXCLUDED.value_type,
                                indexed_xid = CASE WHEN NEW.state <> 'Active' THEN NULL ELSE COALESCE(EXCLUDED.indexed_xid, search_changes.indexed_xid) END;
                        END IF;
                    END IF;
                    IF TG_OP = 'DELETE' OR (TG_OP = 'UPDATE' AND (OLD.object_key <> NEW.object_key OR OLD.container_id <> NEW.container_id)) THEN
                        IF pepperx_search_indexed(OLD.container_id) THEN
                            INSERT INTO search_changes (container_id, object_key, xid, changed_utc, writes, value_type)
                            VALUES (OLD.container_id, OLD.object_key, pg_current_xact_id(), now(), 0, OLD.value_type)
                            ON CONFLICT (container_id, object_key) DO UPDATE SET xid = EXCLUDED.xid, changed_utc = EXCLUDED.changed_utc,
                                indexed_xid = CASE WHEN TG_OP = 'UPDATE' THEN NULL ELSE search_changes.indexed_xid END;
                        END IF;
                    END IF;
                    RETURN NULL;
                END;
                $$;",
                @"DROP TRIGGER IF EXISTS trg_extents_search_commit_insert ON extents;",
                @"DROP TRIGGER IF EXISTS trg_extents_search_commit_delete ON extents;",
                @"DROP TRIGGER IF EXISTS trg_extents_search_commit_update ON extents;",
                @"CREATE CONSTRAINT TRIGGER trg_extents_search_commit_insert AFTER INSERT ON extents DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
                    WHEN (NEW.value_type IN (1, 6) AND strpos(COALESCE(current_setting('pepperx.search_none', true), ''), ' ' || NEW.container_id || ' ') = 0)
                    EXECUTE FUNCTION pepperx_search_log();",
                @"CREATE CONSTRAINT TRIGGER trg_extents_search_commit_delete AFTER DELETE ON extents DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
                    WHEN (OLD.value_type IN (1, 6) AND strpos(COALESCE(current_setting('pepperx.search_none', true), ''), ' ' || OLD.container_id || ' ') = 0)
                    EXECUTE FUNCTION pepperx_search_log();",
                @"CREATE CONSTRAINT TRIGGER trg_extents_search_commit_update AFTER UPDATE OF state, version, object_key, container_id, expires_utc, value_type ON extents
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
                    WHEN ((OLD.value_type IN (1, 6) OR NEW.value_type IN (1, 6))
                        AND (strpos(COALESCE(current_setting('pepperx.search_none', true), ''), ' ' || NEW.container_id || ' ') = 0
                            OR strpos(COALESCE(current_setting('pepperx.search_none', true), ''), ' ' || OLD.container_id || ' ') = 0))
                    EXECUTE FUNCTION pepperx_search_log();"
            };
        }

        // The epoch grows with each change of a scope's libraries. Its row stays when the last library goes, so that a node
        // never takes an old copy for the current one.
        private static List<string> Functions()
        {
            return new List<string>
            {
                @"CREATE TABLE IF NOT EXISTS function_epochs (
                    scope varchar(128) PRIMARY KEY,
                    epoch bigint NOT NULL
                );",
                @"CREATE TABLE IF NOT EXISTS function_libraries (
                    scope varchar(128) NOT NULL,
                    name text NOT NULL,
                    engine varchar(32) NOT NULL,
                    functions text[] NOT NULL,
                    code bytea NOT NULL,
                    created_utc timestamptz NOT NULL DEFAULT now(),
                    updated_utc timestamptz NOT NULL DEFAULT now(),
                    PRIMARY KEY (scope, name)
                );"
            };
        }

        // The marks of SKIPINITIALSCAN as catalog versions, which a dump carries along, in place of transaction ids, which are those of one
        // cluster. An index has the version its creation gave the container's catalog (created_version), and a logged key the version its
        // last indexing write saw (indexed_version). The index holds the key when indexed_version >= created_version.
        //
        // Why a write that commits after FT.CREATE never has a lower mark than the index:
        // - FT.CREATE holds the container's creation lock exclusively until it has committed. A READ COMMITTED write takes the lock shared
        //   in its trigger, at its commit, and holds it until it has committed. So one of the two commits before the other takes the lock.
        // - Each statement of a trigger has a snapshot of its own. If FT.CREATE was first, the statement after the lock sees its version,
        //   which only ever rises: the mark is at least the index's. How long ago the write began does not matter.
        // - If the write was first, it committed before FT.CREATE did: the key was there already, and a lower mark is right.
        // - A REPEATABLE READ or SERIALIZABLE write sees the catalog as of its first statement, and takes no lock. Its mark is lower only
        //   if that statement ran before FT.CREATE committed, so before FT.CREATE answered. Then the two ran at the same time, and the
        //   write counts as the first. Such transactions (backups, object writes, the sweeper, when the server's default is not READ
        //   COMMITTED) serve one request each. RESP commands, which can join an open transaction, are always READ COMMITTED.
        // - A mark never falls while the key lives (GREATEST), whatever order the writes of a key log in.
        //
        // The marks there are become versions that give each index the same keys. An index created later sees at least what an earlier one
        // saw, so in the order of their snapshots each key belongs to the first few: its mark is the last index that holds it. The versions
        // end at the catalog's present one, so every later index and write comes after them. Both forms of migration 15 left these columns.
        private static List<string> SearchVersionMarks()
        {
            return new List<string>
            {
                // In the order in which writers take them, and first, so that nothing here waits while it holds something they need.
                @"LOCK TABLE extents, search_indexes, search_catalog, search_changes IN ACCESS EXCLUSIVE MODE;",
                @"ALTER TABLE search_indexes ADD COLUMN IF NOT EXISTS created_version bigint;",
                @"ALTER TABLE search_changes ADD COLUMN IF NOT EXISTS indexed_version bigint;",
                @"WITH ranked AS (
                    SELECT i.id, COALESCE(c.version, 0) - count(*) OVER (PARTITION BY i.container_id) + row_number() OVER (PARTITION BY i.container_id
                        ORDER BY pg_snapshot_xmax(i.created_snapshot::pg_snapshot),
                            (SELECT count(*) FROM pg_snapshot_xip(i.created_snapshot::pg_snapshot)) DESC, i.created_utc, i.id) AS v
                    FROM search_indexes i LEFT JOIN search_catalog c ON c.container_id = i.container_id WHERE i.created_snapshot IS NOT NULL)
                UPDATE search_indexes i SET created_version = r.v FROM ranked r WHERE r.id = i.id AND i.created_version IS NULL;",
                @"UPDATE search_changes g SET indexed_version = (SELECT max(i.created_version) FROM search_indexes i WHERE i.container_id = g.container_id
                    AND i.created_snapshot IS NOT NULL AND NOT pg_visible_in_snapshot(g.indexed_xid, i.created_snapshot::pg_snapshot))
                WHERE g.indexed_xid IS NOT NULL AND g.indexed_version IS NULL;",
                @"ALTER TABLE search_indexes DROP COLUMN created_snapshot;",
                @"ALTER TABLE search_changes DROP COLUMN indexed_xid;",
                @"CREATE OR REPLACE FUNCTION pepperx_search_indexed(c varchar) RETURNS boolean LANGUAGE plpgsql AS $$
                DECLARE
                    none text := COALESCE(current_setting('pepperx.search_none', true), '');
                BEGIN
                    IF strpos(none, ' ' || c || ' ') > 0 THEN
                        RETURN false;
                    END IF;
                    IF current_setting('transaction_isolation') <> 'read committed' THEN
                        RETURN true;
                    END IF;
                    PERFORM pg_advisory_xact_lock_shared(1349552211, hashtext(c));
                    IF EXISTS (SELECT 1 FROM search_indexes WHERE container_id = c) THEN
                        RETURN true;
                    END IF;
                    PERFORM set_config('pepperx.search_none', none || ' ' || c || ' ', true);
                    RETURN false;
                END;
                $$;",
                @"CREATE OR REPLACE FUNCTION pepperx_search_log() RETURNS trigger LANGUAGE plpgsql AS $$
                DECLARE
                    counted bigint := 0;
                    indexed boolean := false;
                BEGIN
                    -- Snapshot files, noncurrent versions, and deleted values have rows with the same key. Only the live row is indexed.
                    IF (TG_OP = 'INSERT' AND NEW.state <> 'Active') OR (TG_OP = 'UPDATE' AND OLD.state <> 'Active' AND NEW.state <> 'Active') THEN
                        RETURN NULL;
                    END IF;
                    -- A row that becomes live is a new value of the key: of a command, of a backup, or of an earlier version.
                    IF TG_OP = 'INSERT' THEN
                        indexed := true;
                    ELSIF TG_OP = 'UPDATE' THEN
                        indexed := OLD.state <> 'Active';
                    END IF;
                    IF TG_OP = 'INSERT' OR TG_OP = 'UPDATE' THEN
                        IF pepperx_search_indexed(NEW.container_id) THEN
                            -- A command that changes a live value bumps its version once; one that creates it inserts the row and
                            -- then bumps it. A change of the expiry alone (EXPIRE, PERSIST), the change that empties a hash, and a
                            -- change the session named quiet do not count, as in Redis.
                            IF TG_OP = 'UPDATE' AND NEW.state = 'Active' AND OLD.state = 'Active' AND NEW.version > OLD.version
                                AND OLD.object_key = NEW.object_key AND OLD.expires_utc IS NOT DISTINCT FROM NEW.expires_utc
                                AND (NEW.value_type <> 1 OR NEW.member_count > 0)
                                AND strpos(COALESCE(current_setting('pepperx.search_quiet', true), ''), ' ' || NEW.id || ':' || NEW.version || ' ') = 0 THEN
                                counted := 1;
                            END IF;
                            INSERT INTO search_changes (container_id, object_key, xid, changed_utc, writes, value_type, indexed_version)
                            VALUES (NEW.container_id, NEW.object_key, pg_current_xact_id(), now(), counted, NEW.value_type,
                                CASE WHEN indexed OR counted > 0 THEN
                                    COALESCE((SELECT c.version FROM search_catalog c WHERE c.container_id = NEW.container_id), 0) END)
                            ON CONFLICT (container_id, object_key) DO UPDATE SET xid = EXCLUDED.xid, changed_utc = EXCLUDED.changed_utc,
                                writes = search_changes.writes + EXCLUDED.writes, value_type = EXCLUDED.value_type,
                                indexed_version = CASE WHEN NEW.state <> 'Active' THEN NULL ELSE GREATEST(EXCLUDED.indexed_version, search_changes.indexed_version) END;
                        END IF;
                    END IF;
                    IF TG_OP = 'DELETE' OR (TG_OP = 'UPDATE' AND (OLD.object_key <> NEW.object_key OR OLD.container_id <> NEW.container_id)) THEN
                        IF pepperx_search_indexed(OLD.container_id) THEN
                            INSERT INTO search_changes (container_id, object_key, xid, changed_utc, writes, value_type)
                            VALUES (OLD.container_id, OLD.object_key, pg_current_xact_id(), now(), 0, OLD.value_type)
                            ON CONFLICT (container_id, object_key) DO UPDATE SET xid = EXCLUDED.xid, changed_utc = EXCLUDED.changed_utc,
                                indexed_version = CASE WHEN TG_OP = 'UPDATE' THEN NULL ELSE search_changes.indexed_version END;
                        END IF;
                    END IF;
                    RETURN NULL;
                END;
                $$;",
                @"DROP TRIGGER IF EXISTS trg_extents_search_commit_insert ON extents;",
                @"DROP TRIGGER IF EXISTS trg_extents_search_commit_delete ON extents;",
                @"DROP TRIGGER IF EXISTS trg_extents_search_commit_update ON extents;",
                @"CREATE CONSTRAINT TRIGGER trg_extents_search_commit_insert AFTER INSERT ON extents DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
                    WHEN (NEW.value_type IN (1, 6) AND strpos(COALESCE(current_setting('pepperx.search_none', true), ''), ' ' || NEW.container_id || ' ') = 0)
                    EXECUTE FUNCTION pepperx_search_log();",
                @"CREATE CONSTRAINT TRIGGER trg_extents_search_commit_delete AFTER DELETE ON extents DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
                    WHEN (OLD.value_type IN (1, 6) AND strpos(COALESCE(current_setting('pepperx.search_none', true), ''), ' ' || OLD.container_id || ' ') = 0)
                    EXECUTE FUNCTION pepperx_search_log();",
                @"CREATE CONSTRAINT TRIGGER trg_extents_search_commit_update AFTER UPDATE OF state, version, object_key, container_id, expires_utc, value_type ON extents
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
                    WHEN ((OLD.value_type IN (1, 6) OR NEW.value_type IN (1, 6))
                        AND (strpos(COALESCE(current_setting('pepperx.search_none', true), ''), ' ' || NEW.container_id || ' ') = 0
                            OR strpos(COALESCE(current_setting('pepperx.search_none', true), ''), ' ' || OLD.container_id || ' ') = 0))
                    EXECUTE FUNCTION pepperx_search_log();"
            };
        }

        #endregion
    }
}
