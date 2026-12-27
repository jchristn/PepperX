namespace PepperX.Core.Database.Postgresql
{
    using System.Collections.Generic;

    /// <summary>
    /// Migration 46 (archive/FILE_PROTOCOLS_PLAN.md FP26): which format the manifest of a snapshot in storage has. Format 2 has the pieces of
    /// piece-list objects, without which a rebuild from storage cannot give them back to the snapshot. And purge records for deleted
    /// versions that only a snapshot or a backup keeps. And <c>manifest_waits</c>: replaced data that a rebuild from storage needs until
    /// the manifest records of its replacement are in storage.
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
                    FROM extents WHERE state = 'Retained' AND manifested;",

                // The extent waits while a record that transaction xid queued for object_id (the replacement) is in manifest_queue, unless
                // the replacement is deleted: then a rebuild has nothing to give back in its place. The
                // transaction, not the ID of the record: a rename queues its record at the commit, and one transaction can queue it twice.
                // Rows of an extent that is gone are removed with the others of the container, once their records are written.
                @"CREATE TABLE IF NOT EXISTS manifest_waits (
                    extent_id varchar(64) NOT NULL,
                    object_id bigint NOT NULL,
                    xid xid8 NOT NULL,
                    container_id varchar(64) NOT NULL,
                    PRIMARY KEY (extent_id, object_id, xid)
                );",
                @"CREATE INDEX IF NOT EXISTS ix_manifest_waits_container ON manifest_waits (container_id);",
                @"CREATE INDEX IF NOT EXISTS ix_manifest_waits_object ON manifest_waits (object_id);",

                // The version rows replaced wait for the records that this transaction queues for object oid. A record of its content says all
                // there is to know. A rename's does not (whole = false): what was renamed may have its last content record still queued.
                // What waits for the object that is replaced waits for the replacement too: storage may still describe the one before both.
                @"CREATE OR REPLACE FUNCTION pepperx_manifest_wait(replaced varchar[], oid bigint, whole boolean) RETURNS void LANGUAGE plpgsql SET enable_seqscan = off AS $$
                BEGIN
                    INSERT INTO manifest_waits (extent_id, object_id, xid, container_id)
                        SELECT r.id, oid, w.xid, r.container_id FROM (
                            SELECT e.id, e.container_id FROM extents e WHERE e.id = ANY(replaced) AND e.value_type = 0 AND e.content_form IN (0, 2)
                            UNION
                            SELECT b.extent_id, b.container_id FROM extents e JOIN manifest_waits b ON b.object_id = e.object_id
                                WHERE e.id = ANY(replaced) AND e.object_id <> oid) r CROSS JOIN (
                            SELECT pg_current_xact_id() AS xid
                            UNION
                            (SELECT q.xid FROM manifest_queue q WHERE NOT whole AND q.object_id = oid AND q.record->>'Kind' = 'Object' ORDER BY q.id DESC LIMIT 1)) w
                        WHERE oid IS NOT NULL
                        ON CONFLICT DO NOTHING;
                END;
                $$;",

                // The row of a replaced piece list need not stay: its data extents wait in its place, except those that the live version of the
                // replacement names itself. They may have been written for another object, which is gone (a copy).
                @"CREATE OR REPLACE FUNCTION pepperx_manifest_wait_pieces() RETURNS trigger LANGUAGE plpgsql SET enable_seqscan = off AS $$
                BEGIN
                    INSERT INTO manifest_waits (extent_id, object_id, xid, container_id)
                        SELECT DISTINCT p.extent_id, w.object_id, w.xid, w.container_id
                        FROM manifest_waits w
                        JOIN content_pieces p ON p.version_row_id = w.extent_id
                        LEFT JOIN extents v ON v.object_id = w.object_id AND v.state = 'Active'
                        WHERE w.extent_id = OLD.id
                            AND EXISTS (SELECT 1 FROM manifest_queue q WHERE q.object_id = w.object_id AND q.xid = w.xid)
                            AND EXISTS (SELECT 1 FROM extents l WHERE l.object_id = w.object_id AND l.state IN ('Active', 'Noncurrent'))
                            AND NOT EXISTS (SELECT 1 FROM content_pieces n WHERE n.extent_id = p.extent_id AND n.version_row_id = v.id)
                        ON CONFLICT DO NOTHING;
                    RETURN OLD;
                END;
                $$;",
                @"DROP TRIGGER IF EXISTS trg_extents_manifest_wait ON extents;",
                @"CREATE TRIGGER trg_extents_manifest_wait BEFORE DELETE ON extents
                    FOR EACH ROW WHEN (OLD.content_form = 2) EXECUTE FUNCTION pepperx_manifest_wait_pieces();"
            };
        }

        #endregion
    }
}
