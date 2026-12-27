namespace PepperX.Core.Database.Postgresql
{
    using System.Collections.Generic;

    /// <summary>
    /// Migration 45 (archive/FILE_PROTOCOLS_PLAN.md FP16.6): an administrator can release what a client of a file protocol holds. Who opened an
    /// SMB file, and the orders to the servers that serve the clients. Additive; moves no data.
    /// </summary>
    internal static class PostgresqlFileHoldSchema
    {
        #region Internal-Members

        /// <summary>
        /// Schema version.
        /// </summary>
        internal const int MigrationVersion = 45;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The statements. Every one is idempotent.
        /// </summary>
        /// <returns>Statements, in order.</returns>
        internal static List<string> Migration()
        {
            return new List<string>
            {
                // The user and address of an SMB client, whose key is only a GUID.
                @"ALTER TABLE fs_opens ADD COLUMN IF NOT EXISTS client_name text NULL;",

                // Released is null until the instance that serves the client answered.
                @"CREATE TABLE IF NOT EXISTS fs_hold_releases (
                    id bigserial PRIMARY KEY,
                    instance_id varchar(256) NOT NULL,
                    protocol varchar(8) NOT NULL,
                    hold_id varchar(64) NOT NULL,
                    kind varchar(8) NOT NULL,
                    created_utc timestamptz NOT NULL,
                    released boolean NULL,
                    message text NULL
                );",
                @"CREATE UNIQUE INDEX IF NOT EXISTS ux_fs_hold_releases_open ON fs_hold_releases (hold_id) WHERE released IS NULL;",
                @"CREATE INDEX IF NOT EXISTS ix_fs_hold_releases_instance ON fs_hold_releases (instance_id) WHERE released IS NULL;",
                @"CREATE INDEX IF NOT EXISTS ix_fs_hold_releases_created ON fs_hold_releases (created_utc);"
            };
        }

        #endregion
    }
}
