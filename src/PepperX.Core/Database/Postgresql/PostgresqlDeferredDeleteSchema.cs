namespace PepperX.Core.Database.Postgresql
{
    using System.Collections.Generic;

    /// <summary>
    /// Migration 28: unlink while open (FILE_PROTOCOLS_PLAN.md F26, FP3.11). An object whose last name goes while a file client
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
        internal const int MigrationVersion = 28;

        /// <summary>
        /// The <c>fs_opens.protocol</c> value of the open handles PepperX records for its file protocol hosts
        /// (<see cref="PepperX.Core.Services.FsHandleService"/>). The NFS and SMB state stores never read rows of this protocol.
        /// </summary>
        internal const string HandleProtocol = "Handle";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The statements of migration 28.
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
                DeferIfOpenFunction
            };
        }

        #endregion

        #region Private-Members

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
