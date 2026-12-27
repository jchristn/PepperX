namespace PepperX.Core.Database.Postgresql
{
    using System.Collections.Generic;

    /// <summary>
    /// Migration 44 (archive/FILE_PROTOCOLS_PLAN.md FP25): what a file client needs to browse a snapshot. The folders of a snapshot with
    /// their object IDs, so that a live folder finds itself in a snapshot under the name it had then, and an index that finds an
    /// entry by the hash of its key, which is what a file handle of a snapshot carries.
    /// </summary>
    internal static class PostgresqlSnapshotTreeSchema
    {
        #region Internal-Members

        /// <summary>
        /// Schema version.
        /// </summary>
        internal const int MigrationVersion = 44;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The statements of migration 44.
        /// </summary>
        /// <returns>Statements, in order.</returns>
        internal static List<string> Migration()
        {
            return new List<string>
            {
                // The container's root has the path '' and, when they were set, its own mode, owner, and time.
                @"CREATE TABLE IF NOT EXISTS snapshot_folders (
                    snapshot_id varchar(64) NOT NULL REFERENCES snapshots(id) ON DELETE CASCADE,
                    object_id bigint NOT NULL,
                    path bytea NOT NULL,
                    mode integer,
                    uid bigint,
                    gid bigint,
                    modified_utc timestamptz,
                    PRIMARY KEY (snapshot_id, object_id)
                );",
                @"CREATE INDEX IF NOT EXISTS ix_snapshot_folders_object ON snapshot_folders (object_id);",
                @"CREATE INDEX IF NOT EXISTS ix_snapshot_entries_hash ON snapshot_entries (snapshot_id, substring(sha256(object_key) FROM 1 FOR 16)) WHERE state = 'Active';",

                // Snapshots taken before this version recorded only the folders that are objects of their own. A folder that was
                // there only because of the names under it is not found from its live folder in those; it is from a folder above.
                @"INSERT INTO snapshot_folders (snapshot_id, object_id, path)
                    SELECT se.snapshot_id, (se.record->>'ObjectId')::bigint, substring(se.object_key FROM 1 FOR length(se.object_key) - 1)
                    FROM snapshot_entries se
                    WHERE se.state = 'Active' AND length(se.object_key) > 1 AND substring(se.object_key FROM length(se.object_key) FOR 1) = '\x2f'::bytea
                        AND COALESCE((se.record->>'ObjectId')::bigint, 0) > 0
                    ON CONFLICT DO NOTHING;",
                // What the root folder's mode and owner were then is not known; what they are now is the nearest answer.
                @"INSERT INTO snapshot_folders (snapshot_id, object_id, path, mode, uid, gid)
                    SELECT s.id, c.root_object_id, ''::bytea, r.mode, r.uid, r.gid FROM snapshots s JOIN containers c ON c.id = s.container_id
                    LEFT JOIN fs_root_attributes r ON r.container_id = c.id
                    WHERE s.state = 'Ready' AND c.root_object_id IS NOT NULL
                    ON CONFLICT DO NOTHING;"
            };
        }

        #endregion
    }
}
