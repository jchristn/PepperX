namespace PepperX.Core.Database.Postgresql
{
    using System.Collections.Generic;

    /// <summary>
    /// Migration 40 (archive/FILE_PROTOCOLS_PLAN.md FP9.8, FP10.6): file protocol state of servers that are not controllers, such as
    /// Warden. Two new tables and nullable columns; moves no data.
    /// </summary>
    internal static class PostgresqlFileStateOwnerSchema
    {
        #region Internal-Members

        /// <summary>
        /// Schema version.
        /// </summary>
        internal const int MigrationVersion = 40;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The statements. Every one is idempotent.
        /// </summary>
        /// <returns>Statements.</returns>
        internal static List<string> Migration()
        {
            return new List<string>
            {
                // Who may use an instance that registered over the network. The secret proves a restarted server is the same one; the
                // token belongs to one registration, so an older process of the same instance is shut out. Both are SHA-256 hashes. The row
                // outlives the instance's lease, so nobody else can take its ID.
                @"CREATE TABLE IF NOT EXISTS fs_state_owners (
                    protocol varchar(8) NOT NULL,
                    instance_id varchar(256) NOT NULL,
                    secret_hash bytea NOT NULL,
                    token_hash bytea NOT NULL,
                    updated_utc timestamptz NOT NULL,
                    PRIMARY KEY (protocol, instance_id)
                );",

                // The last change applied to one item (the ranges of one lock owner on one file, or one open), so a request that arrives
                // after a later one of the same item changes nothing.
                @"CREATE TABLE IF NOT EXISTS fs_state_sequences (
                    instance_id varchar(256) NOT NULL,
                    item text NOT NULL,
                    sequence bigint NOT NULL,
                    updated_utc timestamptz NOT NULL,
                    PRIMARY KEY (instance_id, item)
                );",
                @"CREATE INDEX IF NOT EXISTS ix_fs_state_sequences_updated ON fs_state_sequences (updated_utc);",

                // The identity that may reclaim an NLM lock taken through such a server; null: the caller's name, as on a controller.
                @"ALTER TABLE fs_locks ADD COLUMN IF NOT EXISTS identity text NULL;",

                // Who marked an SMB file for deletion through such a server, so the server that closes it last deletes it as that caller.
                @"ALTER TABLE fs_smb_files ADD COLUMN IF NOT EXISTS delete_by text NULL;"
            };
        }

        #endregion
    }
}
