namespace PepperX.Core.Database.Postgresql
{
    using System.Collections.Generic;

    /// <summary>
    /// Migration 46 (FILE_PROTOCOLS_PLAN.md FP26): which format the manifest of a snapshot in storage has. Format 2 has the pieces of
    /// piece-list objects, without which a rebuild from storage cannot give them back to the snapshot. And purge records for deleted
    /// versions that only a snapshot or a backup keeps.
    /// </summary>
    internal static class PostgresqlSnapshotManifestSchema
    {
        #region Internal-Members

        /// <summary>
        /// Schema version.
        /// </summary>
        internal const int MigrationVersion = 46;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The statements of migration 46.
        /// </summary>
        /// <returns>Statements, in order.</returns>
        internal static List<string> Migration()
        {
            return new List<string>
            {
                // 0 for every snapshot that is there, and for those an older controller takes during a rolling upgrade: the
                // SnapshotManifests job looks at them.
                @"ALTER TABLE snapshots ADD COLUMN IF NOT EXISTS manifest_format smallint NOT NULL DEFAULT 0;",
                @"CREATE INDEX IF NOT EXISTS ix_snapshots_old_manifest ON snapshots (id) WHERE state = 'Ready' AND manifest_format < 2;",

                // A deleted version that a snapshot or a backup keeps has no purge record until its row goes, and a rebuild would make it a
                // version of its object again. The record is queued as soon as the row is only kept for them.
                @"CREATE OR REPLACE FUNCTION pepperx_manifest_retained() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    INSERT INTO manifest_queue (container_id, object_id, record) VALUES (NEW.container_id, NEW.object_id,
                        jsonb_build_object('Kind', 'Purge', 'ObjectId', NEW.object_id, 'ContainerId', NEW.container_id,
                            'VersionRowId', NEW.id, 'ChangeCounter', NEW.version));
                    RETURN NULL;
                END;
                $$;",
                @"DROP TRIGGER IF EXISTS trg_extents_manifest_retained ON extents;",
                @"CREATE TRIGGER trg_extents_manifest_retained AFTER UPDATE OF state ON extents
                    FOR EACH ROW WHEN (NEW.manifested AND NEW.state = 'Retained' AND OLD.state <> 'Retained') EXECUTE FUNCTION pepperx_manifest_retained();",
                @"INSERT INTO manifest_queue (container_id, object_id, record)
                    SELECT container_id, object_id, jsonb_build_object('Kind', 'Purge', 'ObjectId', object_id, 'ContainerId', container_id, 'VersionRowId', id, 'ChangeCounter', version)
                    FROM extents WHERE state = 'Retained' AND manifested;"
            };
        }

        #endregion
    }
}
