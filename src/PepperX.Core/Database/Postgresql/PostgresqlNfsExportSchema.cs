namespace PepperX.Core.Database.Postgresql
{
    using System.Collections.Generic;

    /// <summary>
    /// Migration 27: NFS exports and the cluster's NFS filehandle secret (archive/FILE_PROTOCOLS_PLAN.md FP7.2). New tables only.
    /// </summary>
    internal static class PostgresqlNfsExportSchema
    {
        /// <summary>
        /// Schema version of this migration.
        /// </summary>
        internal const int MigrationVersion = 27;

        /// <summary>
        /// The statements.
        /// </summary>
        /// <returns>Statements.</returns>
        internal static List<string> Migration()
        {
            return new List<string>
            {
                // An export names its folder by object ID, so it follows renames; deleting the container deletes its exports.
                @"CREATE TABLE IF NOT EXISTS nfs_exports (
                    id varchar(64) PRIMARY KEY,
                    name varchar(64) NOT NULL,
                    container_id varchar(64) NOT NULL REFERENCES containers(id) ON DELETE CASCADE,
                    object_id bigint NOT NULL DEFAULT 0,
                    client_networks text[] NOT NULL,
                    read_only boolean NOT NULL DEFAULT false,
                    squash varchar(8) NOT NULL DEFAULT 'Root',
                    anonymous_uid bigint NOT NULL DEFAULT 65534,
                    anonymous_gid bigint NOT NULL DEFAULT 65534,
                    require_tls boolean NOT NULL DEFAULT false,
                    last_client_address varchar(64),
                    last_client_utc timestamptz,
                    created_utc timestamptz NOT NULL DEFAULT now(),
                    last_update_utc timestamptz NOT NULL DEFAULT now()
                );",
                @"CREATE UNIQUE INDEX IF NOT EXISTS idx_nfs_exports_name ON nfs_exports (lower(name));",
                @"CREATE INDEX IF NOT EXISTS idx_nfs_exports_container ON nfs_exports (container_id);",
                // One row: the secret NFS filehandles are authenticated with, shared by every controller.
                @"CREATE TABLE IF NOT EXISTS nfs_server (
                    id integer PRIMARY KEY CHECK (id = 1),
                    file_handle_secret bytea NOT NULL,
                    created_utc timestamptz NOT NULL DEFAULT now()
                );"
            };
        }
    }
}
