namespace PepperX.Core.Database.Postgresql
{
    using System.Collections.Generic;

    /// <summary>
    /// Migration 43 (archive/FILE_PROTOCOLS_PLAN.md FP4.10 and FP6.8): every name of a hard-linked file in the object manifests, and the
    /// limit on names checked in the link's own transaction, and an index of the opens that deny an access. A change to the names of an object that has, or had, more than one
    /// queues a <c>Links</c> record with all of them in the transaction that changes them. An object that takes another key becomes
    /// manifested, so that a checkpoint, which retires the rename records before it, still says the key. Existing hard-linked
    /// objects get their first record here. This type is thread-safe.
    /// </summary>
    internal static class PostgresqlLinkManifestSchema
    {
        #region Internal-Members

        /// <summary>
        /// Schema version of the migration.
        /// </summary>
        internal const int MigrationVersion = 43;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The statements of migration 43.
        /// </summary>
        /// <returns>Statements, in order.</returns>
        internal static List<string> Migration()
        {
            return new List<string>
            {
                QueueFunction,
                RowTriggerFunction,
                EntryTriggerFunction,
                RenamedFunction,
                @"DROP TRIGGER IF EXISTS trg_extents_manifest_links_insert ON extents;",
                @"CREATE CONSTRAINT TRIGGER trg_extents_manifest_links_insert AFTER INSERT ON extents DEFERRABLE INITIALLY DEFERRED
                    FOR EACH ROW WHEN (NEW.nlink > 1 AND NEW.state = 'Active' AND NEW.value_type = 0) EXECUTE FUNCTION pepperx_manifest_links_row();",
                @"DROP TRIGGER IF EXISTS trg_extents_manifest_links_update ON extents;",
                @"CREATE CONSTRAINT TRIGGER trg_extents_manifest_links_update AFTER UPDATE OF nlink, object_key, state ON extents DEFERRABLE INITIALLY DEFERRED
                    FOR EACH ROW WHEN (NEW.state = 'Active' AND NEW.value_type = 0 AND (NEW.nlink > 1 OR OLD.nlink > 1)
                        AND (OLD.nlink <> NEW.nlink OR OLD.object_key <> NEW.object_key OR OLD.state <> 'Active')) EXECUTE FUNCTION pepperx_manifest_links_row();",
                @"DROP TRIGGER IF EXISTS trg_entries_manifest_links ON entries;",
                @"CREATE CONSTRAINT TRIGGER trg_entries_manifest_links AFTER UPDATE OF parent_id, name ON entries DEFERRABLE INITIALLY DEFERRED
                    FOR EACH ROW WHEN (NEW.kind = 1 AND NOT NEW.is_marker AND (OLD.parent_id IS DISTINCT FROM NEW.parent_id OR OLD.name <> NEW.name))
                    EXECUTE FUNCTION pepperx_manifest_links_entry();",
                @"DROP TRIGGER IF EXISTS trg_extents_manifest_renamed ON extents;",
                @"CREATE TRIGGER trg_extents_manifest_renamed BEFORE UPDATE OF object_key ON extents
                    FOR EACH ROW WHEN (NEW.value_type = 0 AND NEW.state IN ('Active', 'Noncurrent') AND NOT NEW.manifested
                        AND OLD.container_id = NEW.container_id AND OLD.object_key <> NEW.object_key)
                    EXECUTE FUNCTION pepperx_manifest_renamed();",
                BatchFunction,
                LinkFunction,
                RenameRecordFunction,
                // FP6.8: whether an open denies anything, asked by every read, write, and delete over an object protocol.
                @"CREATE INDEX IF NOT EXISTS ix_fs_share_reservations_deny ON fs_share_reservations (container_id, object_id) WHERE deny_read OR deny_write OR deny_delete;",
                // A controller of an earlier build calls this one while the cluster is upgraded: no limit in the transaction, as before.
                @"CREATE OR REPLACE FUNCTION pepperx_fs_link(cid varchar, src bytea, dst bytea) RETURNS bigint LANGUAGE sql AS $$
                    SELECT pepperx_fs_link(cid, src, dst, NULL::bigint);
                $$;",
                @"SELECT count(pepperx_manifest_links(l.object_id)) FROM (SELECT x.object_id FROM extents x WHERE x.nlink > 1 AND x.state = 'Active' AND x.value_type = 0
                    ORDER BY x.object_id) l;"
            };
        }

        #endregion

        #region Private-Members

        // One Links record with every live name of an object, as this transaction and those committed before it leave them. The lock
        // is taken before the names are read and held to the commit, so of two transactions that change the names of one object the
        // later record has the names both made. An object that a rebuild has yet to give its other names has fewer than its link
        // count says; that is no change of names, and it queues nothing.
        private const string QueueFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_manifest_links(oid bigint) RETURNS void LANGUAGE plpgsql VOLATILE SET enable_seqscan = off AS $$
            DECLARE
                r record;
                names jsonb;
            BEGIN
                PERFORM pg_advisory_xact_lock(1349412432, pepperx_ns_lock_key(oid));
                SELECT x.id, x.container_id, x.version, x.nlink INTO r FROM extents x WHERE x.object_id = oid AND x.state = 'Active' AND x.value_type = 0;
                IF NOT FOUND THEN
                    RETURN;
                END IF;
                SELECT jsonb_agg(translate(encode(p.path, 'base64'), E'\n', '') ORDER BY p.path) INTO names
                    FROM (SELECT pepperx_entry_path(e.entry_id) AS path FROM entries e WHERE e.object_id = oid AND NOT e.is_marker) p WHERE p.path IS NOT NULL;
                IF names IS NULL OR jsonb_array_length(names) < r.nlink THEN
                    RETURN;
                END IF;
                DELETE FROM manifest_queue q WHERE q.object_id = oid AND q.xid = pg_current_xact_id() AND q.record->>'Kind' = 'Links';
                INSERT INTO manifest_queue (container_id, object_id, record) VALUES (r.container_id, oid,
                    jsonb_build_object('Kind', 'Links', 'ObjectId', oid, 'ContainerId', r.container_id, 'VersionRowId', r.id, 'ChangeCounter', r.version, 'NamesBase64', names));
            END;
            $$;";

        private const string RowTriggerFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_manifest_links_row() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                PERFORM pepperx_manifest_links(NEW.object_id);
                RETURN NULL;
            END;
            $$;";

        // A rename of a name that is not the object's stored key changes no row of the object.
        private const string EntryTriggerFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_manifest_links_entry() RETURNS trigger LANGUAGE plpgsql SET enable_seqscan = off AS $$
            BEGIN
                IF EXISTS (SELECT 1 FROM extents x WHERE x.object_id = NEW.object_id AND x.state = 'Active' AND x.value_type = 0 AND x.nlink > 1) THEN
                    PERFORM pepperx_manifest_links(NEW.object_id);
                END IF;
                RETURN NULL;
            END;
            $$;";

        private const string RenamedFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_manifest_renamed() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                NEW.manifested := true;
                RETURN NEW;
            END;
            $$;";

        // As in migration 29, and the file a restore from a backup shares with the object's earlier row: a rebuild reads that file's
        // header, which has neither the row's ID nor its key.
        private const string RenameRecordFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_manifest_rename() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                DELETE FROM manifest_queue q WHERE q.object_id = NEW.object_id AND q.xid = pg_current_xact_id() AND q.record->>'Kind' = 'Rename';
                INSERT INTO manifest_queue (container_id, object_id, record) VALUES (NEW.container_id, NEW.object_id,
                    jsonb_build_object('Kind', 'Rename', 'ObjectId', NEW.object_id, 'ContainerId', NEW.container_id, 'VersionRowId', NEW.id,
                        'ChangeCounter', NEW.version, 'KeyBase64', translate(encode(NEW.object_key, 'base64'), E'\n', ''))
                    || CASE WHEN NEW.file_extent_id IS NULL THEN '{}'::jsonb ELSE jsonb_build_object('FileExtentId', NEW.file_extent_id) END);
                RETURN NULL;
            END;
            $$;";

        // As in migration 29, and the names of the hard-linked objects the batch visited.
        private const string BatchFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_rename_job_batch(jid varchar, node varchar, epoch bigint, batch int, lease_seconds int)
                RETURNS TABLE (status text, visited bigint, rewritten bigint) LANGUAGE plpgsql SET enable_seqscan = off AS $$
            DECLARE
                j record;
                root bigint;
                rp bytea;
                rp2 bytea;
                cur bigint;
                guard int := 0;
                oids bigint[];
                ks bytea[];
                mks boolean[];
                last_suffix bytea;
                n_visited bigint := 0;
                n_rewritten bigint := 0;
                busy boolean;
                bulk text := current_setting('pepperx.ns_bulk', true);
            BEGIN
                SELECT * INTO j FROM storage_jobs WHERE id = jid AND kind = 'Rename' FOR UPDATE;
                IF NOT FOUND OR (node IS NOT NULL AND (j.state <> 'Running' OR j.node_id IS DISTINCT FROM node OR j.lease_epoch <> epoch))
                    OR (node IS NULL AND j.state NOT IN ('Queued', 'Running', 'Failed')) THEN
                    status := 'Lost'; visited := 0; rewritten := 0;
                    RETURN NEXT;
                    RETURN;
                END IF;
                SELECT c.root_object_id INTO root FROM containers c WHERE c.id = j.container_id;
                rp := pepperx_object_path(j.object_id, false);
                IF root IS NULL OR rp IS NULL THEN
                    -- The folder has no name any more: nothing is left under it.
                    UPDATE storage_jobs SET state = 'Completed', completed_utc = now(), last_update_utc = now(), cursor_key = NULL,
                        node_id = NULL, claimed_until_utc = NULL, error = NULL, error_code = NULL WHERE id = jid;
                    status := 'Done'; visited := 0; rewritten := 0;
                    RETURN NEXT;
                    RETURN;
                END IF;
                -- The folder and every folder above it, so that no move of any of them commits during the batch.
                cur := j.object_id;
                WHILE cur IS NOT NULL AND cur <> root AND guard < 4096 LOOP
                    guard := guard + 1;
                    IF NOT pg_try_advisory_xact_lock_shared(1349412430, pepperx_ns_lock_key(cur)) THEN
                        UPDATE storage_jobs SET claimed_until_utc = CASE WHEN node IS NULL THEN claimed_until_utc ELSE now() + make_interval(secs => lease_seconds) END,
                            last_update_utc = now() WHERE id = jid;
                        status := 'Busy'; visited := 0; rewritten := 0;
                        RETURN NEXT;
                        RETURN;
                    END IF;
                    SELECT p.parent_id INTO cur FROM entries p WHERE p.object_id = cur AND NOT p.is_marker AND p.kind = 2
                        ORDER BY p.object_id, p.entry_id LIMIT 1;
                    IF NOT FOUND THEN
                        cur := NULL;
                    END IF;
                END LOOP;
                -- Read again under the locks: a move that committed before they were granted changed the path.
                rp2 := pepperx_object_path(j.object_id, false);
                IF rp2 IS DISTINCT FROM rp THEN
                    status := 'Busy'; visited := 0; rewritten := 0;
                    RETURN NEXT;
                    RETURN;
                END IF;
                SELECT array_agg(w.oid ORDER BY w.ord), array_agg(w.k ORDER BY w.ord), array_agg(w.marker ORDER BY w.ord),
                    (array_agg(w.suffix ORDER BY w.ord DESC))[1], count(*)
                    INTO oids, ks, mks, last_suffix, n_visited
                    FROM pepperx_rename_walk(j.container_id, j.object_id, rp, j.cursor_key, batch) WITH ORDINALITY w(oid, k, suffix, marker, ord);
                busy := current_setting('pepperx.rename_busy', true) = 'on';
                IF n_visited > 0 THEN
                    PERFORM set_config('pepperx.ns_bulk', 'on', true);
                    WITH t AS (SELECT * FROM unnest(oids, ks, mks) t(oid, k, marker)),
                    s AS (SELECT e.id, e.object_key AS seen, t.k, t.oid FROM t JOIN extents e ON e.object_id = t.oid
                            AND e.state IN ('Active', 'Noncurrent', 'DeleteMarker') AND e.object_key <> t.k
                        WHERE NOT t.marker OR NOT EXISTS (SELECT 1 FROM entries l WHERE l.object_id = t.oid AND NOT l.is_marker)),
                    u AS (UPDATE extents x SET object_key = s.k FROM s WHERE x.id = s.id AND x.object_key = s.seen
                            AND (x.nlink <= 1 OR pepperx_resolve(j.container_id, x.object_key, 0::smallint, false) IS DISTINCT FROM s.oid)
                        RETURNING 1)
                    SELECT count(*) INTO n_rewritten FROM u;
                    PERFORM set_config('pepperx.ns_bulk', COALESCE(bulk, 'off'), true);
                    -- Only the walk knows that a name moved with its folder when the object's stored key is another name of it.
                    PERFORM pepperx_manifest_links(l.oid) FROM (SELECT DISTINCT x.object_id AS oid FROM unnest(oids) t(oid) JOIN extents x ON x.object_id = t.oid
                        AND x.state = 'Active' AND x.value_type = 0 AND x.nlink > 1 ORDER BY 1) l;
                END IF;
                IF NOT busy AND n_visited < batch THEN
                    UPDATE storage_jobs SET state = 'Completed', completed_utc = now(), last_update_utc = now(), cursor_key = NULL,
                        units_done = units_done + n_visited, payload = COALESCE(payload, '{}'::jsonb) || jsonb_build_object(
                            'Rewritten', COALESCE((payload->>'Rewritten')::bigint, 0) + n_rewritten, 'Batches', COALESCE((payload->>'Batches')::bigint, 0) + 1),
                        node_id = NULL, claimed_until_utc = NULL, error = NULL, error_code = NULL WHERE id = jid;
                    status := 'Done';
                ELSE
                    UPDATE storage_jobs SET cursor_key = COALESCE(last_suffix, cursor_key), units_done = units_done + n_visited,
                        payload = COALESCE(payload, '{}'::jsonb) || jsonb_build_object(
                            'Rewritten', COALESCE((payload->>'Rewritten')::bigint, 0) + n_rewritten, 'Batches', COALESCE((payload->>'Batches')::bigint, 0) + 1),
                        claimed_until_utc = CASE WHEN node IS NULL THEN claimed_until_utc ELSE now() + make_interval(secs => lease_seconds) END,
                        last_update_utc = now() WHERE id = jid;
                    status := CASE WHEN busy AND n_visited = 0 THEN 'Busy' ELSE 'More' END;
                END IF;
                visited := n_visited;
                rewritten := n_rewritten;
                RETURN NEXT;
            END;
            $$;";

        // As in migration 38, and the limit on names.
        private const string LinkFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_fs_link(cid varchar, src bytea, dst bytea, max_names bigint) RETURNS bigint LANGUAGE plpgsql SET enable_seqscan = off AS $$
            DECLARE
                oid bigint;
                src_kind smallint;
            BEGIN
                oid := pepperx_resolve(cid, src, 0::smallint, true);
                IF oid IS NULL THEN
                    RAISE EXCEPTION 'NotFound' USING ERRCODE = 'PX020', HINT = encode(src, 'hex');
                END IF;
                SELECT e.kind INTO src_kind FROM entries e WHERE e.object_id = oid AND NOT e.is_marker ORDER BY e.object_id, e.entry_id LIMIT 1;
                IF src_kind IS DISTINCT FROM 1 THEN
                    RAISE EXCEPTION 'NotAFile' USING ERRCODE = 'PX022', HINT = encode(src, 'hex');
                END IF;
                IF pepperx_resolve(cid, dst, 0::smallint, false) IS NOT NULL OR pepperx_resolve(cid, dst || '\x2f'::bytea, 0::smallint, false) IS NOT NULL THEN
                    RAISE EXCEPTION 'AlreadyExists' USING ERRCODE = 'PX018', HINT = encode(dst, 'hex');
                END IF;
                PERFORM pg_advisory_xact_lock(1349412430, pepperx_ns_lock_key(oid));
                -- Counted under the object's lock, which a link holds until it commits: links made at the same moment count each other.
                IF max_names IS NOT NULL AND (SELECT count(*) FROM entries e WHERE e.object_id = oid AND NOT e.is_marker) >= max_names THEN
                    RAISE EXCEPTION 'TooManyLinks' USING ERRCODE = 'PX023', HINT = encode(src, 'hex');
                END IF;
                PERFORM set_config('pepperx.ns_link', 'on', true);
                PERFORM pepperx_entry_create(cid, dst, oid, 1::smallint, false);
                PERFORM set_config('pepperx.ns_link', 'off', true);
                UPDATE extents SET nlink = (SELECT count(*) FROM entries e WHERE e.object_id = oid AND NOT e.is_marker), ctime_utc = now()
                    WHERE object_id = oid AND state = 'Active';
                RETURN oid;
            END;
            $$;";

        #endregion
    }
}
