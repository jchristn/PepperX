namespace PepperX.Core.Database.Postgresql
{
    using System.Collections.Generic;

    /// <summary>
    /// Migration 29: the unified job table and schedules (archive/FILE_PROTOCOLS_PLAN.md F27) and the partly asynchronous folder rename
    /// (F25), the first new kind on it (FP3.10). <c>storage_jobs</c> becomes the table of every job kind: it gains scope, payload,
    /// cursor, generic progress, purpose key, cancel, and lease epoch columns, and <c>job_schedules</c> holds recurring work. A
    /// rename updates the moved entry (and the moved object's own rows) in its transaction and records a <c>Rename</c> job; workers
    /// on any controller claim jobs with a lease and rewrite the stored keys (<c>extents.object_key</c>) of everything under the
    /// folder in batches, in byte order of the key relative to the folder. Until every job of a container is done, its old prefixes are kept in
    /// <c>fs_rename_prefixes</c> and every reader of a stored key that falls under one resolves the key through the entry tree
    /// (<c>pepperx_key_now</c>). This type is thread-safe.
    /// </summary>
    internal static class PostgresqlRenameJobSchema
    {
        #region Internal-Members

        /// <summary>
        /// Schema version of the migration.
        /// </summary>
        internal const int MigrationVersion = 29;

        /// <summary>
        /// The first key of the per-container advisory lock that serializes the creation of rename jobs and the release of a
        /// container's old prefixes.
        /// </summary>
        internal const int ContainerLockClass = 1349412431;

        /// <summary>
        /// Batch result: the job is not this controller's any more (another took it over after its lease lapsed, or it is done).
        /// </summary>
        internal const string StatusLost = "Lost";

        /// <summary>
        /// Batch result: a folder in the batch is being changed by a namespace operation; the batch is tried again later.
        /// </summary>
        internal const string StatusBusy = "Busy";

        /// <summary>
        /// Batch result: the batch committed and there is more to do.
        /// </summary>
        internal const string StatusMore = "More";

        /// <summary>
        /// Batch result: the job is done.
        /// </summary>
        internal const string StatusDone = "Done";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The statements of migration 29.
        /// </summary>
        /// <returns>Statements, in order.</returns>
        internal static List<string> Migration()
        {
            return new List<string>
            {
                // F27: one job table for every kind. storage_jobs keeps its columns and indexes for the data protection kinds and
                // gains what any kind needs: scope, a payload, a cursor, generic progress, a purpose key, cancel, and a lease epoch.
                @"DROP INDEX IF EXISTS ux_storage_jobs_purpose;",
                @"ALTER TABLE storage_jobs ALTER COLUMN kind TYPE varchar(48);",
                @"ALTER TABLE storage_jobs ADD COLUMN IF NOT EXISTS tenant_id varchar(64), ADD COLUMN IF NOT EXISTS object_id bigint,
                    ADD COLUMN IF NOT EXISTS payload jsonb, ADD COLUMN IF NOT EXISTS cursor_key bytea, ADD COLUMN IF NOT EXISTS unit varchar(16),
                    ADD COLUMN IF NOT EXISTS units_done bigint NOT NULL DEFAULT 0, ADD COLUMN IF NOT EXISTS units_total bigint NOT NULL DEFAULT 0,
                    ADD COLUMN IF NOT EXISTS purpose_key varchar(512), ADD COLUMN IF NOT EXISTS cancel_requested boolean NOT NULL DEFAULT false,
                    ADD COLUMN IF NOT EXISTS lease_epoch bigint NOT NULL DEFAULT 0, ADD COLUMN IF NOT EXISTS schedule_id varchar(64);",
                // The data protection kinds' one open job for each purpose, as before.
                @"CREATE UNIQUE INDEX IF NOT EXISTS ux_storage_jobs_purpose ON storage_jobs (kind, reason, COALESCE(storage_node_id, ''), COALESCE(volume_id, ''), COALESCE(container_id, ''), COALESCE(policy_id, ''), COALESCE(rebalance_plan_id, ''))
                    WHERE parent_job_id IS NULL AND state IN ('Queued', 'Running') AND kind IN ('Repair', 'Drain', 'Reprotect', 'Rebalance', 'OrphanPurge');",
                // Every other kind: one open job (queued, running, or failed) for each purpose key.
                @"CREATE UNIQUE INDEX IF NOT EXISTS ux_jobs_purpose ON storage_jobs (kind, purpose_key) WHERE purpose_key IS NOT NULL AND state IN ('Queued', 'Running', 'Failed');",
                @"CREATE INDEX IF NOT EXISTS ix_jobs_work ON storage_jobs (kind, priority, next_attempt_utc) WHERE extent_id IS NULL AND state IN ('Queued', 'Running');",
                @"CREATE INDEX IF NOT EXISTS ix_jobs_scope ON storage_jobs (kind, container_id, state) WHERE extent_id IS NULL;",
                @"CREATE INDEX IF NOT EXISTS ix_jobs_owner ON storage_jobs (node_id) WHERE extent_id IS NULL AND state = 'Running';",
                @"CREATE INDEX IF NOT EXISTS ix_jobs_schedule ON storage_jobs (schedule_id, created_utc DESC) WHERE schedule_id IS NOT NULL;",
                // Recurring work: each schedule enqueues ordinary jobs of its kind, once for the cluster.
                @"CREATE TABLE IF NOT EXISTS job_schedules (
                    id varchar(64) PRIMARY KEY,
                    name varchar(128) NOT NULL UNIQUE,
                    kind varchar(48) NOT NULL,
                    description text NOT NULL DEFAULT '',
                    default_enabled boolean NOT NULL DEFAULT true,
                    default_interval_seconds integer NULL,
                    default_cron varchar(128) NULL,
                    overridden boolean NOT NULL DEFAULT false,
                    enabled boolean NOT NULL DEFAULT true,
                    interval_seconds integer NULL,
                    cron varchar(128) NULL,
                    payload jsonb NULL,
                    next_run_utc timestamptz NOT NULL,
                    last_run_utc timestamptz NULL,
                    last_job_id varchar(64) NULL,
                    last_result varchar(16) NULL,
                    last_error text NULL,
                    last_completed_utc timestamptz NULL,
                    runs bigint NOT NULL DEFAULT 0,
                    failures bigint NOT NULL DEFAULT 0,
                    skipped bigint NOT NULL DEFAULT 0,
                    created_utc timestamptz NOT NULL DEFAULT now(),
                    last_update_utc timestamptz NOT NULL DEFAULT now()
                );",
                // The old prefixes of a container's moves, kept until none of its jobs is open, so that a stored key written before a
                // move is recognized as possibly stale by every reader.
                @"CREATE TABLE IF NOT EXISTS fs_rename_prefixes (
                    container_id varchar(64) NOT NULL,
                    old_prefix bytea NOT NULL,
                    prefix_end bytea NOT NULL,
                    job_id varchar(64) NOT NULL,
                    created_utc timestamptz NOT NULL DEFAULT now(),
                    PRIMARY KEY (container_id, old_prefix, job_id)
                );",
                RenamingFunction,
                KeyNowFunction,
                EnqueueFunction,
                WalkFunction,
                @"DROP FUNCTION IF EXISTS pepperx_rename_job_batch(varchar, varchar, int, int);",
                BatchFunction,
                SweepFunction,
                CatchUpFunction,
                ActivateFunction,
                @"DROP FUNCTION IF EXISTS pepperx_fs_rename(varchar, bytea, bytea);",
                RenameFunction,
                ManifestRenameFunction,
                @"DROP TRIGGER IF EXISTS trg_extents_manifest_rename ON extents;",
                @"CREATE CONSTRAINT TRIGGER trg_extents_manifest_rename AFTER UPDATE OF object_key ON extents DEFERRABLE INITIALLY DEFERRED
                    FOR EACH ROW WHEN (NEW.value_type = 0 AND NEW.state = 'Active' AND OLD.container_id = NEW.container_id AND OLD.object_key <> NEW.object_key)
                    EXECUTE FUNCTION pepperx_manifest_rename();"
            };
        }

        #endregion

        #region Private-Members

        // Whether any move in the container still has stored keys that may be stale. One index probe.
        private const string RenamingFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_renaming(cid varchar) RETURNS boolean LANGUAGE sql STABLE AS $$
                SELECT EXISTS (SELECT 1 FROM fs_rename_prefixes p WHERE p.container_id = cid);
            $$;";

        // The key a row names now: the stored key, unless it falls under the old prefix of a move whose job may not have rewritten it
        // yet; then the object's current path (its live name, else its delete-marker name). A SQL function the planner inlines:
        // without a move in the container it costs one probe of an empty index range.
        private const string KeyNowFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_key_now(cid varchar, oid bigint, k bytea) RETURNS bytea LANGUAGE sql STABLE AS $$
                SELECT CASE WHEN EXISTS (SELECT 1 FROM fs_rename_prefixes p WHERE p.container_id = cid AND p.old_prefix <= k AND k < p.prefix_end)
                    THEN COALESCE(pepperx_object_path(oid, true), k) ELSE k END;
            $$;";

        // Record that a folder moved from oldp to newp (both end in '/'). A folder with nothing under it needs no job. A folder that
        // already has an open job gets that job back from the start with the new prefixes (what it rewrote is stale again); its old
        // prefixes stay known. The container lock orders this against the release of the container's prefixes.
        private const string EnqueueFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_rename_job_enqueue(cid varchar, root bigint, oldp bytea, newp bytea) RETURNS varchar LANGUAGE plpgsql SET enable_seqscan = off AS $$
            DECLARE
                jid varchar;
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM entries e WHERE e.container_id = cid AND e.parent_id = root) THEN
                    RETURN NULL;
                END IF;
                PERFORM pg_advisory_xact_lock(" + "1349412431" + @", hashtext(cid));
                SELECT j.id INTO jid FROM storage_jobs j WHERE j.kind = 'Rename' AND j.purpose_key = root::text AND j.state IN ('Queued', 'Running', 'Failed') FOR UPDATE;
                IF jid IS NULL THEN
                    jid := pepperx_ksortable_id('job_');
                    INSERT INTO storage_jobs (id, kind, reason, state, priority, container_id, object_id, purpose_key, unit, payload)
                    VALUES (jid, 'Rename', 'Job', 'Queued', 100, cid, root, root::text, 'keys',
                        jsonb_build_object('OldPrefixBase64', translate(encode(oldp, 'base64'), E'\n', ''), 'NewPrefixBase64', translate(encode(newp, 'base64'), E'\n', ''),
                            'Moves', 1, 'Rewritten', 0, 'Batches', 0));
                ELSE
                    UPDATE storage_jobs SET payload = COALESCE(payload, '{}'::jsonb) || jsonb_build_object('OldPrefixBase64', translate(encode(oldp, 'base64'), E'\n', ''),
                            'NewPrefixBase64', translate(encode(newp, 'base64'), E'\n', ''), 'Moves', COALESCE((payload->>'Moves')::int, 1) + 1),
                        cursor_key = NULL, attempts = 0, error = NULL, error_code = NULL,
                        state = CASE WHEN state = 'Failed' THEN 'Queued' ELSE state END, next_attempt_utc = now(), last_update_utc = now()
                        WHERE id = jid;
                END IF;
                INSERT INTO fs_rename_prefixes (container_id, old_prefix, prefix_end, job_id)
                VALUES (cid, oldp, pepperx_bytes_successor(oldp), jid) ON CONFLICT DO NOTHING;
                RETURN jid;
            END;
            $$;";

        // The walk of a moved folder: every name under base (live names and delete-marker names), in byte order of the key relative
        // to the folder (a folder's own key before its names), after the relative key after, at most n. Each folder is share-locked
        // (without waiting) before its names are read, so no rename, link, or remove changes a folder the walk has read until the
        // batch commits; when one is held by a namespace change the walk stops there and sets pepperx.rename_busy.
        internal const string WalkFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_rename_walk(cid varchar, base bigint, base_path bytea, after bytea, n int)
                RETURNS TABLE (oid bigint, k bytea, suffix bytea, marker boolean) LANGUAGE plpgsql VOLATILE SET enable_seqscan = off AS $$
            DECLARE
                dirs bigint[] := ARRAY[base];
                rels bytea[] := ARRAY[''::bytea];
                curs bytea[] := ARRAY[NULL::bytea];
                curm boolean[] := ARRAY[NULL::boolean];
                depth int := 1;
                aparts bytea[];
                m int;
                i int;
                d bigint;
                ok boolean := true;
                lo bytea;
                lm boolean;
                r record;
                remaining int := n;
            BEGIN
                PERFORM set_config('pepperx.rename_busy', 'off', true);
                IF n <= 0 THEN
                    RETURN;
                END IF;
                IF after IS NOT NULL AND length(after) > 0 THEN
                    aparts := pepperx_key_parts(after);
                    m := cardinality(aparts);
                    FOR i IN 1 .. m - 1 LOOP
                        curs[depth] := aparts[i] || '\x2f'::bytea;
                        curm[depth] := NULL;
                        d := NULL;
                        SELECT e.object_id INTO d FROM entries e WHERE e.container_id = cid AND e.parent_id = dirs[depth] AND e.name = aparts[i]
                            AND e.kind = 2 ORDER BY e.is_marker LIMIT 1;
                        IF d IS NULL THEN
                            ok := false;
                            EXIT;
                        END IF;
                        IF NOT pg_try_advisory_xact_lock_shared(" + "1349412430" + @", pepperx_ns_lock_key(d)) THEN
                            PERFORM set_config('pepperx.rename_busy', 'on', true);
                            RETURN;
                        END IF;
                        depth := depth + 1;
                        dirs[depth] := d;
                        rels[depth] := rels[depth - 1] || aparts[i] || '\x2f'::bytea;
                        curs[depth] := NULL;
                        curm[depth] := NULL;
                    END LOOP;
                    IF ok AND length(aparts[m]) > 0 THEN
                        curs[depth] := aparts[m];
                        curm[depth] := NULL;
                    END IF;
                END IF;
                WHILE depth >= 1 AND remaining > 0 LOOP
                    lo := COALESCE(curs[depth], ''::bytea);
                    lm := curm[depth];
                    SELECT e.name, e.kind, e.object_id, e.is_marker, e.sort_name INTO r FROM entries e
                        WHERE e.container_id = cid AND e.parent_id = dirs[depth] AND e.sort_name >= lo
                            AND NOT (e.sort_name = lo AND (lm IS NULL OR e.is_marker <= lm))
                        ORDER BY e.sort_name, e.is_marker LIMIT 1;
                    IF NOT FOUND THEN
                        depth := depth - 1;
                        CONTINUE;
                    END IF;
                    curs[depth] := r.sort_name;
                    curm[depth] := r.is_marker;
                    oid := r.object_id;
                    marker := r.is_marker;
                    suffix := rels[depth] || r.name || CASE WHEN r.kind = 2 THEN '\x2f'::bytea ELSE ''::bytea END;
                    k := base_path || suffix;
                    RETURN NEXT;
                    remaining := remaining - 1;
                    -- Also a removed folder, which holds the histories of what was in it (migration 47).
                    IF r.kind = 2 THEN
                        IF NOT pg_try_advisory_xact_lock_shared(" + "1349412430" + @", pepperx_ns_lock_key(r.object_id)) THEN
                            PERFORM set_config('pepperx.rename_busy', 'on', true);
                            RETURN;
                        END IF;
                        depth := depth + 1;
                        dirs[depth] := r.object_id;
                        rels[depth] := suffix;
                        curs[depth] := NULL;
                        curm[depth] := NULL;
                    END IF;
                END LOOP;
            END;
            $$;";

        // One batch of a job, run by the controller that holds it (or, with node null, by a reader that needs the container's stored
        // keys current before it reads them by range, whoever holds the job; the job row lock orders the two): share-locks the moved folder and its ancestors (without waiting),
        // walks the next names after the cursor, and gives each name's rows (current, versions, delete markers) the key the name
        // spells now. A row is rewritten only while its stored key is still the one this statement read (a concurrent RENAME of
        // the key wins), a delete-marker name only names an object with no live name, and a row of a hard-linked object keeps a key
        // that is another of its live names. Renews the lease. Returns the status, names visited, and rows rewritten.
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
                    IF NOT pg_try_advisory_xact_lock_shared(" + "1349412430" + @", pepperx_ns_lock_key(cur)) THEN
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

        // Forget the old prefixes of every container none of whose jobs is open any more (its stored keys are all current), under the
        // container lock so that no job created meanwhile loses its prefix. Returns the containers released.
        private const string SweepFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_rename_prefixes_sweep() RETURNS int LANGUAGE plpgsql AS $$
            DECLARE
                r record;
                released int := 0;
            BEGIN
                FOR r IN SELECT DISTINCT p.container_id FROM fs_rename_prefixes p
                    WHERE NOT EXISTS (SELECT 1 FROM storage_jobs j WHERE j.kind = 'Rename' AND j.container_id = p.container_id AND j.state IN ('Queued', 'Running', 'Failed'))
                LOOP
                    PERFORM pg_advisory_xact_lock(" + "1349412431" + @", hashtext(r.container_id));
                    IF NOT EXISTS (SELECT 1 FROM storage_jobs j WHERE j.kind = 'Rename' AND j.container_id = r.container_id AND j.state IN ('Queued', 'Running', 'Failed')) THEN
                        DELETE FROM fs_rename_prefixes WHERE container_id = r.container_id;
                        released := released + 1;
                    END IF;
                END LOOP;
                RETURN released;
            END;
            $$;";

        // A reader that reads stored keys by range (a listing, a version page, KEYS and SCAN, a search refresh, a snapshot) calls this
        // first, in a loop, until it returns Clean: when a key range [lo, hi) (lo null: the whole container; hi null: unbounded) may
        // hold a stale stored key or miss a moved one (it meets an old prefix of the container or the new prefix of an open job), it
        // runs one batch of the container's oldest open job for whoever holds it, so the range reads the truth once the container's
        // open jobs are done. Without a move in the container it costs one probe of an empty index range.
        private const string CatchUpFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_rename_catch_up(cid varchar, lo bytea, hi bytea, batch int) RETURNS text LANGUAGE plpgsql AS $$
            DECLARE
                jid varchar;
                r record;
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM fs_rename_prefixes p WHERE p.container_id = cid) THEN
                    RETURN 'Clean';
                END IF;
                IF lo IS NOT NULL AND NOT EXISTS (SELECT 1 FROM fs_rename_prefixes p WHERE p.container_id = cid
                        AND p.prefix_end > lo AND (hi IS NULL OR p.old_prefix < hi))
                    AND NOT EXISTS (SELECT 1 FROM storage_jobs j CROSS JOIN LATERAL (SELECT decode(j.payload->>'NewPrefixBase64', 'base64') AS np) n
                        WHERE j.kind = 'Rename' AND j.container_id = cid AND j.state IN ('Queued', 'Running', 'Failed')
                        AND (pepperx_bytes_successor(n.np) IS NULL OR pepperx_bytes_successor(n.np) > lo) AND (hi IS NULL OR n.np < hi)) THEN
                    RETURN 'Clean';
                END IF;
                SELECT j.id INTO jid FROM storage_jobs j WHERE j.kind = 'Rename' AND j.container_id = cid AND j.state IN ('Queued', 'Running', 'Failed')
                    ORDER BY j.created_utc, j.id LIMIT 1;
                IF jid IS NULL THEN
                    RETURN 'Clean';
                END IF;
                SELECT * INTO r FROM pepperx_rename_job_batch(jid, NULL, 0, batch, 0);
                IF r.status = 'Lost' THEN
                    RETURN 'More';
                END IF;
                RETURN r.status;
            END;
            $$;";

        // Migration 23's trigger function, unchanged except that a row whose new key already names its object (a write that brings a
        // stored key up to date, F25) keeps the object's entry: it is not a move.
        private const string ActivateFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_entry_activate() RETURNS trigger LANGUAGE plpgsql AS $$
            DECLARE
                new_kind smallint;
                live record;
                root bigint;
            BEGIN
                new_kind := CASE WHEN length(NEW.object_key) > 1 AND get_byte(NEW.object_key, length(NEW.object_key) - 1) = 47 THEN 2
                    WHEN NEW.value_type = 0 THEN 1 ELSE 4 END;
                IF new_kind = 2 AND (NEW.value_type <> 0 OR NEW.size_bytes > 0) THEN
                    RAISE EXCEPTION 'FolderContent' USING ERRCODE = 'PX015', HINT = encode(NEW.object_key, 'hex');
                END IF;
                -- RENAME and MOVE: the row moves to another key or container, with its object.
                IF TG_OP = 'UPDATE' AND OLD.state = 'Active' THEN
                    IF NEW.container_id <> OLD.container_id THEN
                        DELETE FROM entries WHERE object_id = OLD.object_id AND NOT is_marker;
                        PERFORM pepperx_entry_reconcile(OLD.container_id, OLD.object_id, OLD.object_key, OLD.value_type);
                        NEW.object_id := nextval('object_id_seq');
                        PERFORM pepperx_entry_create(NEW.container_id, NEW.object_key, NEW.object_id, new_kind, false);
                        RETURN NEW;
                    END IF;
                    IF NEW.object_id IS NOT NULL AND pepperx_resolve(NEW.container_id, NEW.object_key, 0::smallint, false) = NEW.object_id THEN
                        RETURN NEW;
                    END IF;
                    SELECT e.entry_id, e.parent_id INTO live FROM entries e WHERE e.object_id = NEW.object_id AND NOT e.is_marker
                        AND e.container_id = NEW.container_id ORDER BY e.object_id, e.entry_id LIMIT 1;
                    IF FOUND THEN
                        DELETE FROM entries WHERE object_id = NEW.object_id AND entry_id = live.entry_id;
                        PERFORM pepperx_entry_create(NEW.container_id, NEW.object_key, NEW.object_id, new_kind, false);
                        PERFORM pepperx_entry_prune(NEW.container_id, live.parent_id);
                        RETURN NEW;
                    END IF;
                END IF;
                IF NEW.object_id IS NULL THEN
                    NEW.object_id := nextval('object_id_seq');
                END IF;
                PERFORM pepperx_entry_create(NEW.container_id, NEW.object_key, NEW.object_id, new_kind, false);
                RETURN NEW;
            END;
            $$;";

        // FP3.12: a rename record for each object whose current row took another key in its container (a rename, a move, RENAME, or a
        // rename job's rewrite), queued in the transaction of the change; one for each object and transaction, the last key.
        private const string ManifestRenameFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_manifest_rename() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                DELETE FROM manifest_queue q WHERE q.object_id = NEW.object_id AND q.xid = pg_current_xact_id() AND q.record->>'Kind' = 'Rename';
                INSERT INTO manifest_queue (container_id, object_id, record) VALUES (NEW.container_id, NEW.object_id,
                    jsonb_build_object('Kind', 'Rename', 'ObjectId', NEW.object_id, 'ContainerId', NEW.container_id, 'VersionRowId', NEW.id,
                        'ChangeCounter', NEW.version, 'KeyBase64', translate(encode(NEW.object_key, 'base64'), E'\n', '')));
                RETURN NULL;
            END;
            $$;";

        // FP3.6 rename, F25: one entry update, made authoritative at once. The moved object's own rows (a file, link, structured value,
        // or an explicit folder's key) take the new key in the transaction; the stored keys of everything under a moved folder are
        // rewritten by a rename job (pepperx_rename_job_enqueue). Locks the folders involved and the object in object ID order;
        // refuses a move into the moved folder itself (RenameCycle) and an existing target (AlreadyExists), unless replace is set:
        // then a target whose object this transaction already removed (a file the caller deleted, so it has no current row) or an
        // empty folder gives up its name, in the same transaction (FP3.12, atomic replace).
        internal const string RenameFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_fs_rename(cid varchar, src bytea, dst bytea, replace boolean) RETURNS bigint LANGUAGE plpgsql SET enable_seqscan = off AS $$
            DECLARE
                sid bigint;
                s record;
                t record;
                is_dir boolean := false;
                dparts bytea[];
                dn int;
                dname bytea;
                dpath bytea;
                dparent bigint;
                root bigint;
                insensitive boolean;
                cur bigint;
                guard int := 0;
                taken bigint;
                oldp bytea;
                newp bytea;
                bulk text := current_setting('pepperx.ns_bulk', true);
            BEGIN
                sid := pepperx_entry_at(cid, src);
                IF sid IS NULL THEN
                    sid := pepperx_entry_at(cid, src || '\x2f'::bytea);
                    is_dir := sid IS NOT NULL;
                END IF;
                IF sid IS NULL THEN
                    RAISE EXCEPTION 'NotFound' USING ERRCODE = 'PX020', HINT = encode(src, 'hex');
                END IF;
                SELECT c.root_object_id, c.name_case = 'Insensitive' INTO root, insensitive FROM containers c WHERE c.id = cid;
                dparts := pepperx_key_parts(dst);
                dn := cardinality(dparts);
                dname := dparts[dn];
                PERFORM pepperx_entry_component_check(dst, dname);
                IF dn = 1 THEN
                    dparent := root;
                ELSE
                    dpath := substring(dst FROM 1 FOR length(dst) - length(dname));
                    dparent := pepperx_resolve(cid, dpath, 0::smallint, false);
                    IF dparent IS NULL THEN
                        IF pepperx_resolve(cid, substring(dpath FROM 1 FOR length(dpath) - 1), 0::smallint, false) IS NOT NULL THEN
                            RAISE EXCEPTION 'NotADirectory' USING ERRCODE = 'PX016', HINT = encode(substring(dpath FROM 1 FOR length(dpath) - 1), 'hex');
                        END IF;
                        RAISE EXCEPTION 'NotFound' USING ERRCODE = 'PX020', HINT = encode(substring(dpath FROM 1 FOR length(dpath) - 1), 'hex');
                    END IF;
                END IF;
                SELECT e.entry_id, e.parent_id, e.object_id, e.kind INTO s FROM entries e WHERE e.entry_id = sid;
                PERFORM pg_advisory_xact_lock(" + "1349412430" + @", pepperx_ns_lock_key(q.x))
                    FROM (SELECT DISTINCT y AS x FROM unnest(ARRAY[s.parent_id, dparent, s.object_id]) y WHERE y <> root ORDER BY 1) q;
                -- Read again under the locks: a concurrent rename may have moved it.
                SELECT e.entry_id, e.parent_id, e.object_id, e.kind INTO s FROM entries e WHERE e.entry_id = sid AND NOT e.is_marker;
                IF NOT FOUND THEN
                    RAISE EXCEPTION 'NotFound' USING ERRCODE = 'PX020', HINT = encode(src, 'hex');
                END IF;
                IF is_dir THEN
                    cur := dparent;
                    WHILE cur <> root LOOP
                        IF cur = s.object_id THEN
                            RAISE EXCEPTION 'RenameCycle' USING ERRCODE = 'PX021', HINT = encode(dst, 'hex');
                        END IF;
                        guard := guard + 1;
                        EXIT WHEN guard > 4096;
                        SELECT p.parent_id INTO cur FROM entries p WHERE p.object_id = cur AND NOT p.is_marker AND p.kind = 2
                            ORDER BY p.object_id, p.entry_id LIMIT 1;
                        EXIT WHEN NOT FOUND;
                    END LOOP;
                END IF;
                SELECT e.entry_id, e.object_id, e.kind INTO t FROM entries e WHERE e.container_id = cid AND e.parent_id = dparent AND e.name = dname AND NOT e.is_marker;
                taken := t.entry_id;
                IF taken = sid THEN
                    RETURN sid;
                END IF;
                IF taken IS NOT NULL THEN
                    IF NOT replace THEN
                        RAISE EXCEPTION 'AlreadyExists' USING ERRCODE = 'PX018', HINT = encode(dst, 'hex');
                    END IF;
                    IF is_dir AND t.kind <> 2 THEN
                        RAISE EXCEPTION 'NotADirectory' USING ERRCODE = 'PX016', HINT = encode(dst, 'hex');
                    ELSIF NOT is_dir AND t.kind = 2 THEN
                        RAISE EXCEPTION 'IsADirectory' USING ERRCODE = 'PX017', HINT = encode(dst, 'hex');
                    END IF;
                    PERFORM pg_advisory_xact_lock(" + "1349412430" + @", pepperx_ns_lock_key(t.object_id));
                    IF t.kind = 2 THEN
                        IF EXISTS (SELECT 1 FROM entries c WHERE c.container_id = cid AND c.parent_id = t.object_id AND NOT c.is_marker) THEN
                            RAISE EXCEPTION 'NotEmpty' USING ERRCODE = 'PX019', HINT = encode(dst, 'hex');
                        END IF;
                    END IF;
                    IF EXISTS (SELECT 1 FROM extents x WHERE x.object_id = t.object_id AND x.state = 'Active') THEN
                        -- The caller removes the target's current object first, in this transaction.
                        RAISE EXCEPTION 'AlreadyExists' USING ERRCODE = 'PX018', HINT = encode(dst, 'hex');
                    END IF;
                    IF is_dir THEN
                        PERFORM pepperx_entry_histories_move(cid, dparent, dname, s.object_id);
                    END IF;
                    -- The target's name goes now, not at commit: a target with a history keeps it as a delete-marker name.
                    IF EXISTS (SELECT 1 FROM extents x WHERE x.object_id = t.object_id AND x.state IN ('Noncurrent', 'DeleteMarker')) THEN
                        DELETE FROM entries m WHERE m.container_id = cid AND m.parent_id = dparent AND m.name = dname AND m.is_marker
                            AND (m.kind = 2) = (t.kind = 2);
                        UPDATE entries SET is_marker = true, folded_name = NULL WHERE entry_id = taken;
                    ELSE
                        DELETE FROM entries WHERE entry_id = taken;
                    END IF;
                END IF;
                IF insensitive AND EXISTS (SELECT 1 FROM entries e WHERE e.container_id = cid AND e.parent_id = dparent
                    AND e.folded_name = pepperx_fold(dname) AND NOT e.is_marker AND e.entry_id <> sid) THEN
                    RAISE EXCEPTION 'NameCase' USING ERRCODE = 'PX014', HINT = encode(dst, 'hex');
                END IF;
                IF is_dir THEN
                    PERFORM pepperx_entry_histories_move(cid, dparent, dname, s.object_id);
                END IF;
                DELETE FROM entries e WHERE e.container_id = cid AND e.parent_id = dparent AND e.name = dname AND e.is_marker AND (e.kind = 2) = is_dir;
                UPDATE entries SET parent_id = dparent, name = dname, folded_name = CASE WHEN insensitive THEN pepperx_fold(dname) END
                    WHERE entry_id = sid;
                oldp := src || CASE WHEN is_dir THEN '\x2f'::bytea ELSE ''::bytea END;
                newp := dst || CASE WHEN is_dir THEN '\x2f'::bytea ELSE ''::bytea END;
                PERFORM set_config('pepperx.ns_bulk', 'on', true);
                -- FP3.8: the versions and delete markers go with the name, so an object's history is listed under its name. A row of a
                -- hard-linked object whose key is another of its live names keeps it.
                UPDATE extents SET object_key = newp WHERE object_id = s.object_id AND state IN ('Active', 'Noncurrent', 'DeleteMarker')
                    AND object_key <> newp AND (object_key = oldp OR pepperx_resolve(cid, object_key, 0::smallint, false) IS DISTINCT FROM s.object_id);
                PERFORM set_config('pepperx.ns_bulk', COALESCE(bulk, 'off'), true);
                IF is_dir THEN
                    PERFORM pepperx_rename_job_enqueue(cid, s.object_id, oldp, newp);
                END IF;
                RETURN sid;
            END;
            $$;";

        #endregion
    }
}
