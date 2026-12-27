namespace PepperX.Core.Database.Postgresql
{
    using System.Collections.Generic;

    /// <summary>
    /// Migration 30: unlink while open (archive/FILE_PROTOCOLS_PLAN.md F26, FP3.11). An object whose last name goes while a file client
    /// holds it open moves to the state <c>Unlinked</c>, which no key-based reader selects, and gets a row in
    /// <c>fs_deferred_deletes</c>, keyed by object ID, until the deferred-delete reaper frees it. Open handles are the rows of
    /// <c>fs_opens</c> that name the object (migration 25), on any controller and of any protocol. Every statement is idempotent.
    /// This type is thread-safe (constants only).
    /// </summary>
    internal static class PostgresqlDeferredDeleteSchema
    {
        #region Internal-Members

        /// <summary>
        /// Schema version of the migration.
        /// </summary>
        internal const int MigrationVersion = 30;

        /// <summary>
        /// The <c>fs_opens.protocol</c> value of the open handles PepperX records for its file protocol hosts
        /// (<see cref="PepperX.Core.Services.FsHandleService"/>). The NFS and SMB state stores never read rows of this protocol.
        /// </summary>
        internal const string HandleProtocol = "Handle";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The statements of migration 30.
        /// </summary>
        /// <returns>Statements, in order.</returns>
        internal static List<string> Migration()
        {
            return new List<string>
            {
                // One row per object unlinked while open. object_key is the key it was last written under (for the admin view
                // and the log); the object itself is the extents row in state 'Unlinked'.
                @"CREATE TABLE IF NOT EXISTS fs_deferred_deletes (
                    object_id bigint PRIMARY KEY,
                    container_id varchar(64) NOT NULL,
                    object_key bytea NOT NULL,
                    size_bytes bigint NOT NULL DEFAULT 0,
                    unlinked_utc timestamptz NOT NULL
                );",
                @"CREATE INDEX IF NOT EXISTS ix_fs_deferred_deletes_container ON fs_deferred_deletes (container_id, unlinked_utc);",
                @"CREATE INDEX IF NOT EXISTS ix_fs_deferred_deletes_age ON fs_deferred_deletes (unlinked_utc);",
                // The object's nameless current row, found by the file data path when it has no 'Active' row; at most one.
                @"CREATE UNIQUE INDEX IF NOT EXISTS ux_extents_unlinked_object ON extents (object_id) WHERE state = 'Unlinked';",
                HasOpensFunction,
                IsOpenFunction,
                DeferIfOpenFunction,
                // F27: each unlinked object is a DeferredDelete job from its unlink to its release, whatever releases it.
                DeferredJobFunction,
                @"DROP TRIGGER IF EXISTS trg_fs_deferred_deletes_job ON fs_deferred_deletes;",
                @"CREATE TRIGGER trg_fs_deferred_deletes_job AFTER INSERT OR DELETE ON fs_deferred_deletes FOR EACH ROW EXECUTE FUNCTION pepperx_fs_deferred_job();"
            };
        }

        #endregion

        #region Private-Members

        // The job of an unlinked object: created with its row (a job of the object still open is kept), completed when the row goes
        // (the last close, the job's own step, or its container's delete freed it).
        private const string DeferredJobFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_fs_deferred_job() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF TG_OP = 'INSERT' THEN
                    INSERT INTO storage_jobs (id, kind, reason, state, priority, container_id, object_id, purpose_key, unit, units_total, total_bytes, payload)
                    VALUES (pepperx_ksortable_id('job_'), 'DeferredDelete', 'Job', 'Queued', 100, NEW.container_id, NEW.object_id, NEW.object_id::text, 'objects', 1,
                        NEW.size_bytes, jsonb_build_object('KeyBase64', translate(encode(NEW.object_key, 'base64'), E'\n', ''), 'SizeBytes', NEW.size_bytes))
                    ON CONFLICT DO NOTHING;
                    RETURN NEW;
                END IF;
                UPDATE storage_jobs SET state = 'Completed', units_done = 1, completed_bytes = total_bytes, completed_utc = now(), last_update_utc = now(),
                    node_id = NULL, claimed_until_utc = NULL, cursor_key = NULL, error = NULL, error_code = NULL
                    WHERE kind = 'DeferredDelete' AND purpose_key = OLD.object_id::text AND state IN ('Queued', 'Running', 'Failed');
                RETURN OLD;
            END;
            $$;";

        // Any row of fs_opens names the object, whatever its lease says: a deferral is never wrong, because the reaper decides
        // with the lease (pepperx_fs_object_open) and frees what a dead controller held.
        private const string HasOpensFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_fs_has_opens(cid varchar, oid bigint) RETURNS boolean LANGUAGE sql STABLE AS $$
                SELECT EXISTS (SELECT 1 FROM fs_opens o WHERE o.container_id = cid AND o.object_id = oid);
            $$;";

        // An open counts while the instance that owns it holds a lease at the given time (a controller's clock, so a test clock
        // and the janitor agree); an open of an unknown instance does not count.
        private const string IsOpenFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_fs_object_open(cid varchar, oid bigint, at timestamptz) RETURNS boolean LANGUAGE sql STABLE AS $$
                SELECT EXISTS (SELECT 1 FROM fs_opens o JOIN fs_state_instances i ON i.protocol = o.protocol AND i.instance_id = o.instance_id
                    WHERE o.container_id = cid AND o.object_id = oid AND i.expires_utc > at);
            $$;";

        /// <summary>
        /// The deferral decision, for a caller that removes an object's last name inside its own transaction (the atomic
        /// rename with replace in <c>pepperx_fs_rename</c>). When the object has open handles in an unversioned container, its
        /// current row becomes 'Unlinked', its live names go now (so a name can take their place in the same transaction), the
        /// container's counters drop it, the deferred delete is recorded, and the result is true: the caller must not delete
        /// the object. Otherwise nothing changes and the result is false. An object already unlinked answers true.
        /// </summary>
        private const string DeferIfOpenFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_fs_defer_if_open(cid varchar, oid bigint) RETURNS boolean LANGUAGE plpgsql SET enable_seqscan = off AS $$
            DECLARE
                r record;
                vs varchar;
            BEGIN
                IF oid IS NULL OR NOT pepperx_fs_has_opens(cid, oid) THEN
                    RETURN false;
                END IF;
                SELECT c.versioning_state INTO vs FROM containers c WHERE c.id = cid;
                IF vs IS NOT NULL AND vs <> 'Unversioned' THEN
                    RETURN false;
                END IF;
                UPDATE extents SET state = 'Unlinked', version = version + 1, last_update_utc = now()
                    WHERE object_id = oid AND container_id = cid AND state = 'Active'
                    RETURNING object_key, size_bytes, value_type INTO r;
                IF NOT FOUND THEN
                    RETURN EXISTS (SELECT 1 FROM extents x WHERE x.object_id = oid AND x.state = 'Unlinked');
                END IF;
                INSERT INTO fs_deferred_deletes (object_id, container_id, object_key, size_bytes, unlinked_utc)
                    VALUES (oid, cid, r.object_key, r.size_bytes, now())
                    ON CONFLICT (object_id) DO UPDATE SET object_key = EXCLUDED.object_key, size_bytes = EXCLUDED.size_bytes, unlinked_utc = EXCLUDED.unlinked_utc;
                " + Queries.ContainerCounterQueries.Insert + @"
                    SELECT c.id, " + Queries.ContainerCounterQueries.Slot + @", -1, -r.size_bytes, 0, 0, 0, now() FROM containers c WHERE c.id = cid" + Queries.ContainerCounterQueries.Merge + @";
                PERFORM pepperx_entry_reconcile(cid, oid, r.object_key, r.value_type);
                RETURN true;
            END;
            $$;";

        #endregion
    }
}
