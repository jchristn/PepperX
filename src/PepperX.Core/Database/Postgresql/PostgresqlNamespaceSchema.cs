namespace PepperX.Core.Database.Postgresql
{
    using System.Collections.Generic;

    /// <summary>
    /// The PostgreSQL namespace of archive/FILE_PROTOCOLS_PLAN.md FP3 ("Namespace by reference"): the entry tree, the functions that
    /// resolve keys through it and build keys from it, the triggers that keep it in step with version rows, and the F20 key
    /// renames of migration 23. Every statement is idempotent. Thread safe (constants only).
    /// </summary>
    internal static class PostgresqlNamespaceSchema
    {
        #region Internal-Members

        /// <summary>
        /// Entry kind of a file (a string value).
        /// </summary>
        internal const short KindFile = 1;

        /// <summary>
        /// Entry kind of a directory.
        /// </summary>
        internal const short KindDirectory = 2;

        /// <summary>
        /// Entry kind of a symbolic link.
        /// </summary>
        internal const short KindSymlink = 3;

        /// <summary>
        /// Entry kind of a structured value (hash, list, set, sorted set, stream, and the rest).
        /// </summary>
        internal const short KindStructured = 4;

        /// <summary>
        /// SQLSTATE raised when a key cannot be a path (F15). The message is the reason.
        /// </summary>
        internal const string InvalidKeyState = "PX015";

        /// <summary>
        /// SQLSTATE raised when a name differs only in case from one in the same directory of a case-insensitive container (F14).
        /// </summary>
        internal const string NameCaseConflictState = "PX014";

        /// <summary>
        /// The first key of the two-key advisory locks on object IDs that namespace operations take (FP3.5, FP3.6).
        /// </summary>
        internal const int LockClass = 1349412430;

        /// <summary>
        /// The schema migration that builds the entry tree.
        /// </summary>
        internal const int MigrationVersion = 23;

        /// <summary>
        /// Resolution mode: the live object a read names (a file or structured value, or a directory for a key ending in '/').
        /// </summary>
        internal const short ResolveLive = 0;

        /// <summary>
        /// Resolution mode: the object whose version history a key names (its live entry, else its delete-marker entry).
        /// </summary>
        internal const short ResolveHistory = 1;

        /// <summary>
        /// Resolution mode: the object a write to the key continues (its live entry; its delete-marker entry when that object
        /// is not live under another name), or none (a new object).
        /// </summary>
        internal const short ResolveWrite = 2;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The statements of migration 23.
        /// </summary>
        /// <returns>Statements, in order.</returns>
        internal static List<string> Migration()
        {
            List<string> statements = new List<string>
            {
                // docs/MULTIPROTOCOL_STORAGE_LAYOUT.md 4.7. A marker is a flag rather than a kind, because the keys 'a' and
                // 'a/' are different S3 keys and each can have a version history under the same name.
                @"CREATE SEQUENCE IF NOT EXISTS entry_id_seq;",
                @"CREATE TABLE IF NOT EXISTS entries (
                    entry_id bigint PRIMARY KEY DEFAULT nextval('entry_id_seq'),
                    container_id varchar(64) NOT NULL,
                    parent_id bigint NOT NULL,
                    name bytea NOT NULL,
                    kind smallint NOT NULL,
                    is_marker boolean NOT NULL DEFAULT false,
                    object_id bigint NOT NULL,
                    sort_name bytea GENERATED ALWAYS AS (CASE WHEN kind = 2 THEN name || '\x2f'::bytea ELSE name END) STORED,
                    folded_name bytea,
                    symlink_target bytea,
                    created_utc timestamptz NOT NULL DEFAULT now(),
                    CHECK (length(name) BETWEEN 1 AND 255),
                    CHECK (position('\x2f'::bytea IN name) = 0 AND position('\x00'::bytea IN name) = 0),
                    CHECK (name <> '\x2e'::bytea AND name <> '\x2e2e'::bytea),
                    CHECK (kind BETWEEN 1 AND 4)
                );",
                @"CREATE UNIQUE INDEX IF NOT EXISTS ux_entries_live ON entries (container_id, parent_id, name) WHERE NOT is_marker;",
                @"CREATE UNIQUE INDEX IF NOT EXISTS ux_entries_marker ON entries (container_id, parent_id, name, (kind = 2)) WHERE is_marker;",
                @"CREATE INDEX IF NOT EXISTS ix_entries_order ON entries (container_id, parent_id, sort_name);",
                @"CREATE INDEX IF NOT EXISTS ix_entries_object ON entries (object_id, entry_id);",
                @"CREATE UNIQUE INDEX IF NOT EXISTS ux_entries_folded ON entries (container_id, parent_id, folded_name) WHERE folded_name IS NOT NULL AND NOT is_marker;",

                // 4.8: a controller's entry cache is valid while the container's namespace generation is unchanged. Renames and the
                // removal of a name whose object stays live raise it; creates and deletes do not need to (a cached name whose
                // object is gone misses, and the read resolves again).
                @"ALTER TABLE containers ADD COLUMN IF NOT EXISTS ns_generation bigint NOT NULL DEFAULT 0;",

                // F20: keys renamed by this migration, for clients to be fixed (GET /v1.0/admin/key-renames).
                @"CREATE TABLE IF NOT EXISTS key_renames (
                    id varchar(64) PRIMARY KEY,
                    container_id varchar(64) NOT NULL,
                    object_id bigint,
                    old_key bytea NOT NULL,
                    new_key bytea NOT NULL,
                    rule varchar(32) NOT NULL,
                    renamed_utc timestamptz NOT NULL DEFAULT now()
                );",
                @"CREATE INDEX IF NOT EXISTS ix_key_renames_container ON key_renames (container_id, old_key);",

                KsortableIdFunction,
                KeyPartsFunction,
                FoldFunction,
                LockFunctions,
                ClaimFunction,
                ResolveFunction,
                ObjectPathFunction,
                ComponentCheckFunction,
                EntryCreateFunction,
                HistoriesMoveFunction,
                PruneFunction,
                MarkerAtFunction,
                ReconcileFunction,
                ReconcileTriggerFunction,
                ActivateFunction,
                InsertedFunction,
                SweepFunction,
                GenerationFunction,
                F20FixFunction,
                F20TakenFunction,
                F20PlanFunction("public"),

                // F20 then the tree. The migration holds the migration lock and runs alone.
                @"SELECT count(*) FROM pepperx_f20_plan(true);",
                @"DO $$
                DECLARE
                    r record;
                BEGIN
                    PERFORM set_config('pepperx.ns_migrating', 'on', true);
                    -- Folders first (zero-byte keys ending in '/'), so a folder's object becomes its directory.
                    FOR r IN SELECT DISTINCT ON (container_id, object_key) container_id, object_key, object_id
                        FROM extents WHERE state = 'Active' AND right(encode(object_key, 'hex'), 2) = '2f' AND length(object_key) > 1
                        ORDER BY container_id, object_key, version_seq DESC
                    LOOP
                        PERFORM pepperx_entry_create(r.container_id, r.object_key, r.object_id, 2::smallint, false);
                    END LOOP;
                    FOR r IN SELECT DISTINCT ON (container_id, object_key) container_id, object_key, object_id, value_type
                        FROM extents WHERE state = 'Active' AND right(encode(object_key, 'hex'), 2) <> '2f'
                        ORDER BY container_id, object_key, version_seq DESC
                    LOOP
                        PERFORM pepperx_entry_create(r.container_id, r.object_key, r.object_id, CASE WHEN r.value_type = 0 THEN 1 ELSE 4 END::smallint, false);
                    END LOOP;
                    -- Keys with only a history (noncurrent versions and delete markers) get delete-marker entries.
                    FOR r IN SELECT DISTINCT ON (container_id, object_key) container_id, object_key, object_id, value_type
                        FROM extents x WHERE state IN ('Noncurrent', 'DeleteMarker')
                        AND NOT EXISTS (SELECT 1 FROM entries e WHERE e.object_id = x.object_id)
                        ORDER BY container_id, object_key, version_seq DESC
                    LOOP
                        PERFORM pepperx_entry_marker_at(r.container_id, r.object_key, r.object_id, r.value_type);
                    END LOOP;
                END;
                $$;",

                // OQ3: the key stays on the row as the key at write. An object has one current row, so the unique index moves from
                // the key to the object ID; the key keeps an index that is not unique, for the scans and orders that read the key at
                // write (RESP SCAN's ix_extents_scan is unchanged). Versions go by object ID.
                @"CREATE UNIQUE INDEX IF NOT EXISTS ux_extents_active_object ON extents (object_id) WHERE state = 'Active';",
                @"CREATE INDEX IF NOT EXISTS ix_extents_active_key ON extents (container_id, object_key) WHERE state = 'Active';",
                @"DROP INDEX IF EXISTS ux_extents_active_key;",
                @"CREATE INDEX IF NOT EXISTS ix_extents_object_versions ON extents (object_id, version_seq DESC);",
                @"DROP INDEX IF EXISTS ix_extents_object;",

                // The triggers that keep entries in step with version rows.
                @"DROP TRIGGER IF EXISTS trg_extents_entry_insert ON extents;",
                @"DROP TRIGGER IF EXISTS trg_extents_entry_update ON extents;",
                @"DROP TRIGGER IF EXISTS trg_extents_entry_marker ON extents;",
                @"DROP TRIGGER IF EXISTS trg_extents_entry_reconcile_update ON extents;",
                @"DROP TRIGGER IF EXISTS trg_extents_entry_reconcile_delete ON extents;",
                @"DROP TRIGGER IF EXISTS trg_entries_generation_update ON entries;",
                @"DROP TRIGGER IF EXISTS trg_entries_generation_delete ON entries;",
                @"DROP TRIGGER IF EXISTS trg_extents_entry_inserted ON extents;",
                // Inserted rows are handled once per statement, so a bulk insert creates its flat names in one pass.
                @"CREATE TRIGGER trg_extents_entry_inserted AFTER INSERT ON extents REFERENCING NEW TABLE AS ins FOR EACH STATEMENT
                    EXECUTE FUNCTION pepperx_entries_inserted();",
                @"CREATE TRIGGER trg_extents_entry_update BEFORE UPDATE OF state, object_key, container_id ON extents FOR EACH ROW
                    WHEN (NEW.state = 'Active' AND (OLD.state <> 'Active' OR OLD.object_key <> NEW.object_key OR OLD.container_id <> NEW.container_id)
                        AND current_setting('pepperx.ns_bulk', true) IS DISTINCT FROM 'on') EXECUTE FUNCTION pepperx_entry_activate();",
                ReconcileUpdateTrigger,
                @"CREATE CONSTRAINT TRIGGER trg_extents_entry_reconcile_delete AFTER DELETE ON extents DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
                    WHEN (OLD.state IN ('Active', 'Noncurrent', 'DeleteMarker') AND current_setting('pepperx.ns_bulk', true) IS DISTINCT FROM 'on')
                    EXECUTE FUNCTION pepperx_entry_reconcile_trigger();",
                @"CREATE TRIGGER trg_entries_generation_update AFTER UPDATE ON entries REFERENCING OLD TABLE AS changed FOR EACH STATEMENT
                    EXECUTE FUNCTION pepperx_entries_generation();",
                @"CREATE TRIGGER trg_entries_generation_delete AFTER DELETE ON entries REFERENCING OLD TABLE AS changed FOR EACH STATEMENT
                    EXECUTE FUNCTION pepperx_entries_generation();"
            };
            statements.AddRange(SearchLogUsesCurrentKey());
            return statements;
        }

        /// <summary>
        /// The functions <c>pepperx check-keys</c> creates, in a transaction it rolls back, to list what the migration would rename.
        /// </summary>
        /// <returns>Statements.</returns>
        internal static List<string> CheckFunctions()
        {
            return new List<string> { KsortableIdFunction, KeyPartsFunction, F20FixFunction, F20TakenFunction, F20PlanFunction("public") };
        }

        /// <summary>
        /// The F20 plan function, created in the given schema (<c>public</c>; <c>pepperx check-keys</c> creates it there in a
        /// transaction that it rolls back).
        /// </summary>
        /// <param name="schema">Schema name.</param>
        /// <returns>Statement.</returns>
        internal static string F20PlanFunction(string schema)
        {
            return @"CREATE OR REPLACE FUNCTION " + schema + @".pepperx_f20_plan(apply boolean)
                RETURNS TABLE (container_id varchar, old_key bytea, new_key bytea, rule varchar, object_id bigint) LANGUAGE plpgsql AS $$
                #variable_conflict use_column
                DECLARE
                    rounds int := 0;
                    clashes int;
                    taken int;
                BEGIN
                    DROP TABLE IF EXISTS pg_temp.f20_keys;
                    CREATE TEMP TABLE f20_keys (cid varchar(64), okey bytea, nkey bytea, nrule varchar(32), folder boolean, oid bigint) ON COMMIT DROP;
                    INSERT INTO f20_keys (cid, okey, nkey, nrule, folder)
                    SELECT x.container_id, x.object_key, x.object_key, NULL,
                        NOT bool_or(x.state IN ('Active', 'Noncurrent') AND (x.value_type <> 0 OR x.size_bytes > 0))
                    FROM extents x WHERE x.state IN ('Active', 'Noncurrent', 'DeleteMarker') GROUP BY x.container_id, x.object_key;
                    UPDATE f20_keys f SET (nkey, nrule) = (SELECT p.k2, p.r FROM pepperx_f20_fix(f.okey, f.folder) p);
                    UPDATE f20_keys f SET nkey = f.okey WHERE f.nrule IS NULL;
                    CREATE INDEX ON f20_keys (cid, nkey);
                    LOOP
                        rounds := rounds + 1;
                        -- A file that is also a directory (a key that is a prefix of another followed by '/') becomes name.file.
                        UPDATE f20_keys f SET nkey = f.nkey || '\x2e66696c65'::bytea, nrule = COALESCE(f.nrule, 'FileDirectoryClash')
                        WHERE right(encode(f.nkey, 'hex'), 2) <> '2f' AND EXISTS (SELECT 1 FROM f20_keys g WHERE g.cid = f.cid
                            AND g.nkey >= f.nkey || '\x2f'::bytea AND g.nkey < f.nkey || '\x30'::bytea);
                        GET DIAGNOSTICS clashes = ROW_COUNT;
                        -- A renamed key that another key already has: the old key's hash goes before the extension.
                        UPDATE f20_keys f SET nkey = pepperx_f20_taken(f.nkey, f.okey), nrule = 'TargetTaken'
                        WHERE f.nkey <> f.okey AND EXISTS (SELECT 1 FROM f20_keys g WHERE g.cid = f.cid AND g.nkey = f.nkey AND g.okey <> f.okey);
                        GET DIAGNOSTICS taken = ROW_COUNT;
                        EXIT WHEN (clashes = 0 AND taken = 0) OR rounds >= 64;
                    END LOOP;
                    IF apply THEN
                        UPDATE f20_keys f SET oid = (SELECT x.object_id FROM extents x WHERE x.container_id = f.cid AND x.object_key = f.okey
                            AND x.state IN ('Active', 'Noncurrent', 'DeleteMarker') ORDER BY x.version_seq DESC LIMIT 1) WHERE f.nkey <> f.okey;
                        UPDATE extents x SET object_key = f.nkey FROM f20_keys f WHERE f.nkey <> f.okey AND x.container_id = f.cid AND x.object_key = f.okey;
                        INSERT INTO key_renames (id, container_id, object_id, old_key, new_key, rule)
                        SELECT pepperx_ksortable_id('kre_'), f.cid, f.oid, f.okey, f.nkey, f.nrule FROM f20_keys f WHERE f.nkey <> f.okey ORDER BY f.cid, f.okey;
                    END IF;
                    RETURN QUERY SELECT f.cid::varchar, f.okey, f.nkey, f.nrule::varchar, f.oid FROM f20_keys f WHERE f.nkey <> f.okey ORDER BY f.cid, f.okey;
                END;
                $$;";
        }

        #endregion

        #region Private-Members

        private const string KsortableIdFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_ksortable_id(prefix text) RETURNS varchar LANGUAGE plpgsql VOLATILE AS $$
            DECLARE
                digits text := '0123456789abcdefghijklmnopqrstuvwxyz';
                alnum text := '0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz';
                ms bigint := (extract(epoch FROM clock_timestamp()) * 1000)::bigint;
                stamp text := '';
                tail text := '';
                i int;
            BEGIN
                WHILE ms > 0 LOOP
                    stamp := substr(digits, (ms % 36)::int + 1, 1) || stamp;
                    ms := ms / 36;
                END LOOP;
                FOR i IN 1 .. 11 LOOP
                    tail := tail || substr(alnum, (floor(random() * 62))::int + 1, 1);
                END LOOP;
                RETURN prefix || lpad(stamp, 8, '0') || '_' || tail;
            END;
            $$;";

        private const string KeyPartsFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_key_parts(k bytea) RETURNS bytea[] LANGUAGE plpgsql IMMUTABLE STRICT AS $$
            DECLARE
                parts bytea[] := '{}';
                rest bytea := k;
                p int;
            BEGIN
                LOOP
                    p := position('\x2f'::bytea IN rest);
                    IF p = 0 THEN
                        RETURN array_append(parts, rest);
                    END IF;
                    parts := array_append(parts, substring(rest FROM 1 FOR p - 1));
                    rest := substring(rest FROM p + 1);
                END LOOP;
            END;
            $$;";

        // F14: Unicode simple lowercase (PostgreSQL 17's builtin pg_c_utf8 collation, the same on every platform); bytes that are
        // not UTF-8 are compared as they are.
        private const string FoldFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_fold(name bytea) RETURNS bytea LANGUAGE plpgsql IMMUTABLE STRICT AS $$
            BEGIN
                RETURN convert_to(lower(convert_from(name, 'UTF8') COLLATE pg_c_utf8), 'UTF8');
            EXCEPTION WHEN OTHERS THEN
                RETURN name;
            END;
            $$;";

        // A row that brings its own object ID (a restore, a rebuild from storage) moves the sequence past it, so a later new
        // object cannot be given the same ID. The short lock keeps two such writers from moving the sequence back.
        private const string ClaimFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_object_id_claim(oid bigint) RETURNS bigint LANGUAGE plpgsql AS $$
            BEGIN
                IF oid IS NOT NULL AND oid > (SELECT last_value FROM object_id_seq) THEN
                    PERFORM pg_advisory_lock(1349412430, 0);
                    IF oid > (SELECT last_value FROM object_id_seq) THEN
                        PERFORM setval('object_id_seq', oid);
                    END IF;
                    PERFORM pg_advisory_unlock(1349412430, 0);
                END IF;
                RETURN oid;
            END;
            $$;";

        private const string LockFunctions =
            @"CREATE OR REPLACE FUNCTION pepperx_ns_lock_key(oid bigint) RETURNS int LANGUAGE sql IMMUTABLE STRICT AS $$
                SELECT ((oid & 2147483647) # ((oid >> 31) & 2147483647))::int;
            $$;";

        // The functions that look up single names turn sequential scans off: inside a long transaction that inserts many rows the
        // statistics of entries are stale, and the planner can otherwise choose to scan the table once per row.
        // 4.8: one recursive statement walks the directories, then the leaf is probed. Writes pass take_locks, which share-locks
        // every directory walked until the transaction ends, so a directory rename (which locks the directory exclusively) cannot
        // move a key out from under a write between the write's statements. A symbolic link resolves as the string holding its
        // target (migration 26 added that).
        /// <summary>
        /// pepperx_resolve: the object a key names.
        /// </summary>
        internal const string ResolveFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_resolve(cid varchar, k bytea, mode smallint, take_locks boolean) RETURNS bigint LANGUAGE plpgsql STABLE SET enable_seqscan = off AS $$
            DECLARE
                parts bytea[] := pepperx_key_parts(k);
                n int := cardinality(parts);
                is_dir boolean := false;
                root bigint;
                depth int;
                parent bigint;
                dirs bigint[];
                leaf_oid bigint;
                leaf_kind smallint;
                marker_oid bigint;
                i int;
            BEGIN
                IF n > 1 AND length(parts[n]) = 0 THEN
                    is_dir := true;
                    n := n - 1;
                END IF;
                SELECT root_object_id INTO root FROM containers WHERE id = cid;
                IF root IS NULL OR length(parts[n]) = 0 THEN
                    RETURN NULL;
                END IF;
                IF n = 1 THEN
                    parent := root;
                ELSE
                    WITH RECURSIVE walk (d, oid) AS (
                        SELECT 0, root
                      UNION ALL
                        SELECT w.d + 1, e.object_id FROM walk w
                        JOIN entries e ON e.container_id = cid AND e.parent_id = w.oid AND e.name = parts[w.d + 1] AND NOT e.is_marker AND e.kind = 2
                        WHERE w.d < n - 1
                    )
                    SELECT max(w.d), (array_agg(w.oid ORDER BY w.d DESC))[1], array_agg(w.oid) INTO depth, parent, dirs FROM walk w;
                    IF depth < n - 1 THEN
                        IF mode = 0 THEN
                            RETURN NULL;
                        END IF;
                        -- A history may be in a folder that was removed, whose entry is a delete marker too (migration 47).
                        parent := root;
                        dirs := ARRAY[root];
                        FOR i IN 1 .. n - 1 LOOP
                            SELECT e.object_id INTO parent FROM entries e WHERE e.container_id = cid AND e.parent_id = parent AND e.name = parts[i]
                                AND e.kind = 2 ORDER BY e.is_marker LIMIT 1;
                            IF parent IS NULL THEN
                                RETURN NULL;
                            END IF;
                            dirs := dirs || parent;
                        END LOOP;
                    END IF;
                    IF take_locks THEN
                        PERFORM pg_advisory_xact_lock_shared(" + "1349412430" + @", pepperx_ns_lock_key(d)) FROM unnest(dirs) d WHERE d <> root;
                    END IF;
                END IF;
                SELECT e.object_id, e.kind INTO leaf_oid, leaf_kind FROM entries e
                    WHERE e.container_id = cid AND e.parent_id = parent AND e.name = parts[n] AND NOT e.is_marker;
                IF leaf_oid IS NOT NULL AND ((is_dir AND leaf_kind = 2) OR (NOT is_dir AND leaf_kind IN (1, 3, 4))) THEN
                    RETURN leaf_oid;
                END IF;
                IF mode = 0 THEN
                    RETURN NULL;
                END IF;
                SELECT e.object_id INTO marker_oid FROM entries e
                    WHERE e.container_id = cid AND e.parent_id = parent AND e.name = parts[n] AND e.is_marker AND (e.kind = 2) = is_dir;
                IF marker_oid IS NULL THEN
                    RETURN NULL;
                END IF;
                IF mode = 2 AND EXISTS (SELECT 1 FROM entries x WHERE x.object_id = marker_oid AND NOT x.is_marker) THEN
                    RETURN NULL;
                END IF;
                RETURN marker_oid;
            END;
            $$;";

        /// <summary>
        /// The current key of an object: its live entry with the lowest ID (a hard-linked object has several), built up to the
        /// root. With markers, a delete-marker entry is used when the object, or a folder above it, has no live one. Null when the
        /// object has no entry or its chain does not reach the root.
        /// </summary>
        internal const string ObjectPathFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_object_path(oid bigint, markers boolean) RETURNS bytea LANGUAGE plpgsql STABLE SET enable_seqscan = off AS $$
            DECLARE
                leaf record;
                root bigint;
                top bigint;
                path bytea;
            BEGIN
                SELECT e.container_id, e.parent_id, e.name, e.kind INTO leaf FROM entries e
                    WHERE e.object_id = oid AND (markers OR NOT e.is_marker) ORDER BY e.is_marker, e.entry_id LIMIT 1;
                IF NOT FOUND THEN
                    RETURN NULL;
                END IF;
                SELECT root_object_id INTO root FROM containers WHERE id = leaf.container_id;
                IF leaf.parent_id = root THEN
                    RETURN leaf.name || CASE WHEN leaf.kind = 2 THEN '\x2f'::bytea ELSE ''::bytea END;
                END IF;
                WITH RECURSIVE up (d, parent_id, part) AS (
                    SELECT 0, leaf.parent_id, NULL::bytea
                  UNION ALL
                    SELECT u.d + 1, p.parent_id, p.name FROM up u
                    JOIN LATERAL (SELECT f.parent_id, f.name FROM entries f WHERE f.object_id = u.parent_id AND f.kind = 2 AND (markers OR NOT f.is_marker)
                        ORDER BY f.is_marker LIMIT 1) p ON true
                    WHERE u.d < 4096
                )
                SELECT string_agg(u.part, '\x2f'::bytea ORDER BY u.d DESC), (array_agg(u.parent_id ORDER BY u.d DESC))[1] INTO path, top FROM up u;
                IF top IS DISTINCT FROM root THEN
                    RETURN NULL;
                END IF;
                RETURN path || '\x2f'::bytea || leaf.name || CASE WHEN leaf.kind = 2 THEN '\x2f'::bytea ELSE ''::bytea END;
            END;
            $$;";

        // Create the entry of an object at a key, creating missing directories as implicit ones (no row of their own), unless the
        // object already has a live entry. Raises PX015 when the key cannot be a path, PX014 for a case conflict, and 23505 when the
        // name is held by another live object.
        private const string ComponentCheckFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_entry_component_check(k bytea, part bytea) RETURNS void LANGUAGE plpgsql IMMUTABLE AS $$
            BEGIN
                IF length(part) = 0 THEN
                    RAISE EXCEPTION 'EmptyPart' USING ERRCODE = 'PX015', HINT = encode(k, 'hex');
                ELSIF part = '\x2e'::bytea OR part = '\x2e2e'::bytea THEN
                    RAISE EXCEPTION 'DotPart' USING ERRCODE = 'PX015', HINT = encode(k, 'hex');
                ELSIF position('\x00'::bytea IN part) > 0 THEN
                    RAISE EXCEPTION 'NulByte' USING ERRCODE = 'PX015', HINT = encode(k, 'hex');
                ELSIF length(part) > 255 THEN
                    RAISE EXCEPTION 'LongPart' USING ERRCODE = 'PX015', HINT = encode(k, 'hex');
                END IF;
            END;
            $$;";

        /// <summary>
        /// pepperx_entry_create: the entry of a key, with its folders. An object that has a live name keeps it, unless
        /// pepperx.ns_link is on (a hard link, migration 26).
        /// </summary>
        internal const string EntryCreateFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_entry_create(cid varchar, k bytea, oid bigint, new_kind smallint, as_marker boolean) RETURNS bigint LANGUAGE plpgsql SET enable_seqscan = off AS $$
            DECLARE
                parts bytea[] := pepperx_key_parts(k);
                n int := cardinality(parts);
                is_dir boolean := false;
                root bigint;
                insensitive boolean;
                parent bigint;
                child bigint;
                child_kind smallint;
                i int;
                tries int;
                found_oid bigint;
                found_kind smallint;
                folded bytea;
                migrating boolean := current_setting('pepperx.ns_migrating', true) = 'on';
            BEGIN
                IF length(k) > 0 AND get_byte(k, 0) = 47 THEN
                    RAISE EXCEPTION 'LeadingSlash' USING ERRCODE = 'PX015', HINT = encode(k, 'hex');
                END IF;
                IF n > 1 AND length(parts[n]) = 0 THEN
                    is_dir := true;
                    n := n - 1;
                END IF;
                IF is_dir AND new_kind <> 2 THEN
                    RAISE EXCEPTION 'FolderContent' USING ERRCODE = 'PX015', HINT = encode(k, 'hex');
                END IF;
                IF NOT as_marker AND current_setting('pepperx.ns_link', true) IS DISTINCT FROM 'on'
                    AND EXISTS (SELECT 1 FROM entries e WHERE e.object_id = oid AND NOT e.is_marker) THEN
                    RETURN oid;
                END IF;
                SELECT c.root_object_id, c.name_case = 'Insensitive' INTO root, insensitive FROM containers c WHERE c.id = cid;
                IF root IS NULL THEN
                    RETURN NULL;
                END IF;
                parent := root;
                FOR i IN 1 .. n - 1 LOOP
                    PERFORM pepperx_entry_component_check(k, parts[i]);
                    tries := 0;
                    LOOP
                        tries := tries + 1;
                        child := NULL;
                        SELECT e.object_id, e.kind INTO child, child_kind FROM entries e
                            WHERE e.container_id = cid AND e.parent_id = parent AND e.name = parts[i] AND NOT e.is_marker;
                        IF child IS NOT NULL AND child_kind <> 2 THEN
                            RAISE EXCEPTION 'ParentIsFile:%', i USING ERRCODE = 'PX015', HINT = encode(k, 'hex');
                        END IF;
                        IF child IS NULL THEN
                            folded := CASE WHEN insensitive THEN pepperx_fold(parts[i]) END;
                            IF folded IS NOT NULL AND EXISTS (SELECT 1 FROM entries e WHERE e.container_id = cid AND e.parent_id = parent
                                AND e.folded_name = folded AND NOT e.is_marker) THEN
                                RAISE EXCEPTION 'NameCase' USING ERRCODE = 'PX014', HINT = encode(k, 'hex');
                            END IF;
                            -- A folder that was removed comes back with the histories in it (migration 47).
                            IF EXISTS (SELECT 1 FROM entries e WHERE e.container_id = cid AND e.parent_id = parent AND e.name = parts[i] AND e.is_marker AND e.kind = 2) THEN
                                BEGIN
                                    UPDATE entries e SET is_marker = false, folded_name = folded, created_utc = now() WHERE e.container_id = cid
                                        AND e.parent_id = parent AND e.name = parts[i] AND e.is_marker AND e.kind = 2;
                                EXCEPTION WHEN unique_violation THEN
                                    -- Another transaction has just made the folder.
                                    NULL;
                                END;
                                IF tries <= 8 THEN
                                    CONTINUE;
                                END IF;
                            END IF;
                            INSERT INTO entries (container_id, parent_id, name, kind, object_id, folded_name)
                            VALUES (cid, parent, parts[i], 2, nextval('object_id_seq'), folded)
                            ON CONFLICT (container_id, parent_id, name) WHERE NOT is_marker DO NOTHING
                            RETURNING object_id INTO child;
                            IF child IS NULL THEN
                                CONTINUE;
                            END IF;
                        END IF;
                        IF migrating THEN
                            EXIT;
                        END IF;
                        PERFORM pg_advisory_xact_lock_shared(1349412430, pepperx_ns_lock_key(child));
                        -- A concurrent prune may have removed the directory before the lock was granted.
                        EXIT WHEN EXISTS (SELECT 1 FROM entries e WHERE e.object_id = child AND NOT e.is_marker AND e.parent_id = parent);
                        IF tries > 8 THEN
                            RAISE EXCEPTION 'concurrent change to the folders of a key' USING ERRCODE = '40001';
                        END IF;
                    END LOOP;
                    parent := child;
                END LOOP;
                PERFORM pepperx_entry_component_check(k, parts[n]);
                IF as_marker THEN
                    IF EXISTS (SELECT 1 FROM entries e WHERE e.container_id = cid AND e.parent_id = parent AND e.name = parts[n]
                        AND NOT e.is_marker AND (e.kind = 2) = is_dir) THEN
                        RETURN NULL;
                    END IF;
                    INSERT INTO entries (container_id, parent_id, name, kind, is_marker, object_id)
                    VALUES (cid, parent, parts[n], new_kind, true, oid)
                    ON CONFLICT (container_id, parent_id, name, (kind = 2)) WHERE is_marker DO UPDATE SET object_id = EXCLUDED.object_id, kind = EXCLUDED.kind;
                    RETURN oid;
                END IF;
                SELECT e.object_id, e.kind INTO found_oid, found_kind FROM entries e
                    WHERE e.container_id = cid AND e.parent_id = parent AND e.name = parts[n] AND NOT e.is_marker FOR UPDATE;
                IF found_oid IS NOT NULL THEN
                    IF found_oid = oid THEN
                        RETURN oid;
                    END IF;
                    IF found_kind = 2 AND NOT is_dir THEN
                        RAISE EXCEPTION 'IsFolder' USING ERRCODE = 'PX015', HINT = encode(k, 'hex');
                    ELSIF found_kind <> 2 AND is_dir THEN
                        RAISE EXCEPTION 'IsFile' USING ERRCODE = 'PX015', HINT = encode(k, 'hex');
                    ELSIF found_kind = 3 THEN
                        RAISE EXCEPTION 'IsLink' USING ERRCODE = 'PX015', HINT = encode(k, 'hex');
                    END IF;
                    -- The name of an object this transaction already moved out of the namespace (an overwrite, a rename over it): its
                    -- entry is reconciled at commit, so it is taken over now.
                    IF found_kind <> 2 AND NOT EXISTS (SELECT 1 FROM extents x WHERE x.object_id = found_oid AND x.state = 'Active') THEN
                        DELETE FROM entries e WHERE e.container_id = cid AND e.parent_id = parent AND e.name = parts[n] AND NOT e.is_marker;
                    ELSIF found_kind = 2 AND is_dir AND NOT EXISTS (SELECT 1 FROM extents x WHERE x.object_id = found_oid AND x.state = 'Active') THEN
                        -- An implicit directory becomes this folder object: its children follow.
                        UPDATE entries SET parent_id = oid WHERE container_id = cid AND parent_id = found_oid;
                        UPDATE entries e SET object_id = oid WHERE e.container_id = cid AND e.parent_id = parent AND e.name = parts[n] AND NOT e.is_marker;
                        RETURN oid;
                    ELSE
                        RAISE EXCEPTION 'the name is taken by another object' USING ERRCODE = '23505';
                    END IF;
                END IF;
                folded := CASE WHEN insensitive THEN pepperx_fold(parts[n]) END;
                IF folded IS NOT NULL AND EXISTS (SELECT 1 FROM entries e WHERE e.container_id = cid AND e.parent_id = parent
                    AND e.folded_name = folded AND NOT e.is_marker) THEN
                    RAISE EXCEPTION 'NameCase' USING ERRCODE = 'PX014', HINT = encode(k, 'hex');
                END IF;
                -- OQ15: a write to a name whose delete marker belongs to this object continues its history; any other object's
                -- marker of the same name and kind is dropped (the name's history starts again).
                IF EXISTS (SELECT 1 FROM entries e WHERE e.container_id = cid AND e.parent_id = parent AND e.name = parts[n] AND e.is_marker AND (e.kind = 2) = is_dir) THEN
                    IF is_dir THEN
                        PERFORM pepperx_entry_histories_move(cid, parent, parts[n], oid);
                    END IF;
                    DELETE FROM entries e WHERE e.container_id = cid AND e.parent_id = parent AND e.name = parts[n] AND e.is_marker AND (e.kind = 2) = is_dir;
                END IF;
                INSERT INTO entries (container_id, parent_id, name, kind, object_id, folded_name) VALUES (cid, parent, parts[n], new_kind, oid, folded);
                RETURN oid;
            END;
            $$;";

        /// <summary>
        /// Before a folder's entry takes a name that other folder entries (delete markers, or a folder it replaces) still have: the
        /// delete markers in those become its own, unless it has a name like them, so the histories they name can still be found
        /// (migration 47).
        /// </summary>
        internal const string HistoriesMoveFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_entry_histories_move(cid varchar, dir_parent bigint, dir_name bytea, dir bigint) RETURNS void LANGUAGE plpgsql SET enable_seqscan = off AS $$
            BEGIN
                UPDATE entries c SET parent_id = dir FROM entries m
                    WHERE m.container_id = cid AND m.parent_id = dir_parent AND m.name = dir_name AND m.kind = 2 AND m.object_id <> dir
                        AND c.container_id = cid AND c.parent_id = m.object_id AND c.is_marker
                        AND NOT EXISTS (SELECT 1 FROM entries x WHERE x.container_id = cid AND x.parent_id = dir AND x.name = c.name AND (x.kind = 2) = (c.kind = 2));
            END;
            $$;";

        /// <summary>
        /// OQ10: an implicit directory an object-protocol delete leaves empty is removed, and so is each implicit ancestor it
        /// leaves empty. A directory a writer is creating in holds its share lock, and the try-lock here then fails, so the prune
        /// never waits and never removes a directory something is being created in. File protocols set pepperx.ns_origin to
        /// 'file' and never prune.
        /// </summary>
        internal const string PruneFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_entry_prune(cid varchar, dir bigint) RETURNS void LANGUAGE plpgsql SET enable_seqscan = off AS $$
            DECLARE
                root bigint;
                up bigint;
                dir_name bytea;
                gone boolean;
                guard int := 0;
            BEGIN
                IF current_setting('pepperx.ns_origin', true) = 'file' THEN
                    RETURN;
                END IF;
                SELECT root_object_id INTO root FROM containers WHERE id = cid;
                WHILE dir IS NOT NULL AND dir IS DISTINCT FROM root AND guard < 4096 LOOP
                    guard := guard + 1;
                    IF NOT pg_try_advisory_xact_lock(1349412430, pepperx_ns_lock_key(dir)) THEN
                        RETURN;
                    END IF;
                    IF EXISTS (SELECT 1 FROM extents x WHERE x.object_id = dir AND x.state = 'Active') THEN
                        RETURN;
                    END IF;
                    IF EXISTS (SELECT 1 FROM entries e WHERE e.container_id = cid AND e.parent_id = dir AND NOT e.is_marker) THEN
                        RETURN;
                    END IF;
                    SELECT e.parent_id, e.name, e.is_marker INTO up, dir_name, gone FROM entries e WHERE e.object_id = dir AND e.kind = 2 ORDER BY e.is_marker LIMIT 1;
                    IF up IS NULL THEN
                        RETURN;
                    END IF;
                    -- A folder with a history, or with names that have one, stays as a delete marker, so their versions keep their keys
                    -- (migration 47).
                    IF EXISTS (SELECT 1 FROM extents x WHERE x.object_id = dir AND x.state IN ('Noncurrent', 'DeleteMarker'))
                        OR EXISTS (SELECT 1 FROM entries e WHERE e.container_id = cid AND e.parent_id = dir) THEN
                        IF gone THEN
                            RETURN;
                        END IF;
                        PERFORM pepperx_entry_histories_move(cid, up, dir_name, dir);
                        DELETE FROM entries e WHERE e.container_id = cid AND e.parent_id = up AND e.is_marker AND e.kind = 2 AND e.name = dir_name;
                        UPDATE entries SET is_marker = true, folded_name = NULL WHERE object_id = dir AND NOT is_marker;
                    ELSE
                        DELETE FROM entries WHERE object_id = dir AND kind = 2;
                    END IF;
                    dir := up;
                END LOOP;
            END;
            $$;";

        /// <summary>
        /// At commit, after an object's rows changed state: an object with a current row keeps its names; an object with only a
        /// history keeps them as delete markers (OQ15); an object with nothing left loses them. A directory with children keeps
        /// its live entry (it becomes implicit). Migration 26 replaces the migration 23 version, which kept link entries.
        /// </summary>
        internal const string ReconcileFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_entry_reconcile(cid varchar, oid bigint, key_hint bytea, vt smallint) RETURNS void LANGUAGE plpgsql SET enable_seqscan = off AS $$
            DECLARE
                has_hist boolean;
                keep boolean;
                e record;
            BEGIN
                IF EXISTS (SELECT 1 FROM extents x WHERE x.object_id = oid AND x.state = 'Active') THEN
                    RETURN;
                END IF;
                has_hist := EXISTS (SELECT 1 FROM extents x WHERE x.object_id = oid AND x.state IN ('Noncurrent', 'DeleteMarker'));
                FOR e IN SELECT * FROM entries WHERE object_id = oid ORDER BY object_id, entry_id LOOP
                    IF e.kind = 2 AND EXISTS (SELECT 1 FROM entries c WHERE c.container_id = e.container_id AND c.parent_id = oid AND NOT c.is_marker) THEN
                        CONTINUE;
                    END IF;
                    keep := has_hist OR (e.kind = 2 AND EXISTS (SELECT 1 FROM entries c WHERE c.container_id = e.container_id AND c.parent_id = oid));
                    IF keep AND NOT e.is_marker THEN
                        IF e.kind = 2 THEN
                            PERFORM pepperx_entry_histories_move(e.container_id, e.parent_id, e.name, oid);
                        END IF;
                        DELETE FROM entries m WHERE m.container_id = e.container_id AND m.parent_id = e.parent_id AND m.name = e.name
                            AND m.is_marker AND (m.kind = 2) = (e.kind = 2) AND m.entry_id <> e.entry_id;
                        UPDATE entries SET is_marker = true, folded_name = NULL WHERE object_id = oid AND entry_id = e.entry_id;
                        PERFORM pepperx_entry_prune(e.container_id, e.parent_id);
                    ELSIF NOT keep THEN
                        DELETE FROM entries WHERE object_id = oid AND entry_id = e.entry_id;
                        PERFORM pepperx_entry_prune(e.container_id, e.parent_id);
                    END IF;
                END LOOP;
                IF has_hist AND NOT EXISTS (SELECT 1 FROM entries WHERE object_id = oid) AND key_hint IS NOT NULL THEN
                    PERFORM pepperx_entry_marker_at(cid, key_hint, oid, vt);
                END IF;
            END;
            $$;";

        /// <summary>
        /// Reconciles the names of an object whose current row became a version (a versioned delete), or whose row left the history.
        /// Migration 47 re-creates it: migration 23 did not fire for a versioned delete, whose name stayed in its folder.
        /// </summary>
        internal const string ReconcileUpdateTrigger =
            @"CREATE CONSTRAINT TRIGGER trg_extents_entry_reconcile_update AFTER UPDATE OF state ON extents DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
                WHEN (((OLD.state = 'Active' AND NEW.state <> 'Active')
                    OR (OLD.state IN ('Noncurrent', 'DeleteMarker') AND NEW.state NOT IN ('Active', 'Noncurrent', 'DeleteMarker')))
                    AND current_setting('pepperx.ns_bulk', true) IS DISTINCT FROM 'on') EXECUTE FUNCTION pepperx_entry_reconcile_trigger();";

        private const string ReconcileTriggerFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_entry_reconcile_trigger() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                PERFORM pepperx_entry_reconcile(OLD.container_id, OLD.object_id, OLD.object_key, OLD.value_type);
                RETURN NULL;
            END;
            $$;";

        /// <summary>
        /// FLUSHDB: the names of objects with no current row go, then folders with no row and no children, deepest first. Sequential
        /// scans are off, each NOT EXISTS ends in OFFSET 0 and the state is compared as an expression, so each name is one lookup by
        /// object ID (migration 26): in the flushing transaction the statistics do not know the rows just tombstoned, and a join over
        /// extents, or a read of ix_extents_state for each name, took over a minute for 50,000 names.
        /// </summary>
        internal const string SweepFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_entries_sweep(cid varchar) RETURNS bigint LANGUAGE plpgsql SET enable_seqscan = off AS $$
            DECLARE
                total bigint := 0;
                gone bigint;
            BEGIN
                PERFORM set_config('pepperx.ns_sweep', 'on', true);
                DELETE FROM entries e WHERE e.container_id = cid AND e.kind <> 2
                    AND NOT EXISTS (SELECT 1 FROM extents x WHERE x.object_id = e.object_id AND (x.state || '') IN ('Active', 'Noncurrent', 'DeleteMarker') OFFSET 0);
                GET DIAGNOSTICS total = ROW_COUNT;
                LOOP
                    DELETE FROM entries e WHERE e.container_id = cid AND e.kind = 2
                        AND NOT EXISTS (SELECT 1 FROM extents x WHERE x.object_id = e.object_id AND (x.state || '') IN ('Active', 'Noncurrent', 'DeleteMarker') OFFSET 0)
                        AND NOT EXISTS (SELECT 1 FROM entries c WHERE c.container_id = cid AND c.parent_id = e.object_id OFFSET 0);
                    GET DIAGNOSTICS gone = ROW_COUNT;
                    total := total + gone;
                    EXIT WHEN gone = 0;
                END LOOP;
                PERFORM set_config('pepperx.ns_sweep', 'off', true);
                RETURN total;
            END;
            $$;";

        // A row becomes current. A write's row names its object (the statement resolved the key); a row restored from a
        // version or moved by RENAME names it too. The object gets a live entry at the row's key when it has none.
        internal const string MarkerAtFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_entry_marker_at(cid varchar, k bytea, oid bigint, vt smallint) RETURNS void LANGUAGE plpgsql AS $$
            DECLARE
                dir bigint;
            BEGIN
                PERFORM pepperx_entry_create(cid, k, oid,
                    CASE WHEN length(k) > 1 AND get_byte(k, length(k) - 1) = 47 THEN 2 WHEN vt = 0 THEN 1 ELSE 4 END::smallint, true);
                -- The folders made for it hold no name.
                SELECT e.parent_id INTO dir FROM entries e WHERE e.object_id = oid AND e.is_marker ORDER BY e.entry_id LIMIT 1;
                PERFORM pepperx_entry_prune(cid, dir);
            EXCEPTION WHEN SQLSTATE 'PX015' OR SQLSTATE 'PX014' OR unique_violation THEN
                -- A delete marker of a key that cannot be a path (or whose parent is a file) has no entry; its versions stay
                -- reachable by version ID.
                RETURN;
            END;
            $$;";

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

        // The rows a statement inserted. A noncurrent version or delete marker of an object with no entry (a delete of a key that
        // never existed, a restored history) gets a delete-marker entry, so a current row inserted later continues it. A current
        // row gets its object's live entry: flat keys of case-sensitive containers with no delete marker of their name go in one
        // pass (a name another object holds is left to the next step); the rest one by one through pepperx_entry_create, which
        // checks and reports what is wrong with a key.
        /// <summary>
        /// The names of inserted rows, set by set. Each NOT EXISTS ends in OFFSET 0, which keeps it a lookup per row: right after a
        /// large insert the statistics know of almost no entries, and as a join PostgreSQL read all of them for each inserted row
        /// (50,000 rows took over a minute). For the same reason "is_marker IS NOT TRUE" (the column is NOT NULL) stands for "NOT
        /// is_marker": the partial indexes of live names would otherwise look smaller than ix_entries_object and be read whole for
        /// each row. Re-created by migration 26.
        /// </summary>
        internal const string InsertedFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_entries_inserted() RETURNS trigger LANGUAGE plpgsql SET enable_seqscan = off AS $$
            DECLARE
                r record;
                bad bytea;
            BEGIN
                IF current_setting('pepperx.ns_bulk', true) = 'on' THEN
                    RETURN NULL;
                END IF;
                FOR r IN SELECT n.container_id, n.object_key, n.object_id, n.value_type FROM ins n
                    WHERE n.state IN ('Noncurrent', 'DeleteMarker') AND NOT EXISTS (SELECT 1 FROM entries e WHERE e.object_id = n.object_id OFFSET 0)
                    ORDER BY n.version_seq
                LOOP
                    IF NOT EXISTS (SELECT 1 FROM entries e WHERE e.object_id = r.object_id) THEN
                        PERFORM pepperx_entry_marker_at(r.container_id, r.object_key, r.object_id, r.value_type);
                    END IF;
                END LOOP;
                SELECT n.object_key INTO bad FROM ins n WHERE n.state = 'Active' AND length(n.object_key) > 1
                    AND get_byte(n.object_key, length(n.object_key) - 1) = 47 AND (n.value_type <> 0 OR n.size_bytes > 0) LIMIT 1;
                IF FOUND THEN
                    RAISE EXCEPTION 'FolderContent' USING ERRCODE = 'PX015', HINT = encode(bad, 'hex');
                END IF;
                INSERT INTO entries (container_id, parent_id, name, kind, object_id)
                SELECT n.container_id, c.root_object_id, n.object_key, CASE WHEN n.value_type = 0 THEN 1 ELSE 4 END, n.object_id
                FROM ins n JOIN containers c ON c.id = n.container_id
                WHERE n.state = 'Active' AND c.root_object_id IS NOT NULL AND c.name_case IS DISTINCT FROM 'Insensitive'
                    AND length(n.object_key) BETWEEN 1 AND 255 AND position('\x2f'::bytea IN n.object_key) = 0
                    AND position('\x00'::bytea IN n.object_key) = 0 AND n.object_key <> '\x2e'::bytea AND n.object_key <> '\x2e2e'::bytea
                    AND NOT EXISTS (SELECT 1 FROM entries e WHERE e.object_id = n.object_id AND e.is_marker IS NOT TRUE OFFSET 0)
                    AND NOT EXISTS (SELECT 1 FROM entries e WHERE e.container_id = n.container_id AND e.parent_id = c.root_object_id AND e.name = n.object_key AND e.is_marker OFFSET 0)
                ON CONFLICT (container_id, parent_id, name) WHERE NOT is_marker DO NOTHING;
                FOR r IN SELECT n.container_id, n.object_key, n.object_id, n.value_type FROM ins n
                    WHERE n.state = 'Active' AND NOT EXISTS (SELECT 1 FROM entries e WHERE e.object_id = n.object_id AND e.is_marker IS NOT TRUE OFFSET 0)
                    ORDER BY n.version_seq
                LOOP
                    PERFORM pepperx_entry_create(r.container_id, r.object_key, r.object_id,
                        CASE WHEN length(r.object_key) > 1 AND get_byte(r.object_key, length(r.object_key) - 1) = 47 THEN 2
                            WHEN r.value_type = 0 THEN 1 ELSE 4 END::smallint, false);
                END LOOP;
                RETURN NULL;
            END;
            $$;";

        // 4.8: a rename, or the removal of a name whose object stays live, invalidates cached resolutions in its container.
        private const string GenerationFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_entries_generation() RETURNS trigger LANGUAGE plpgsql SET enable_seqscan = off AS $$
            DECLARE
                r record;
                bumped varchar[] := ARRAY[]::varchar[];
            BEGIN
                -- A sweep removes only names of objects with no current row, which no cache can hold.
                IF current_setting('pepperx.ns_sweep', true) = 'on' THEN
                    RETURN NULL;
                END IF;
                -- Row by row, so each check is a point lookup: a plan over the transition table guesses its size and can
                -- scan every current row of the table instead.
                FOR r IN SELECT o.container_id, o.object_id, o.kind FROM changed o WHERE NOT o.is_marker LOOP
                    CONTINUE WHEN r.container_id = ANY(bumped);
                    IF (TG_OP = 'UPDATE' AND r.kind = 2) OR EXISTS (SELECT 1 FROM extents x WHERE x.object_id = r.object_id AND x.state = 'Active') THEN
                        bumped := bumped || r.container_id;
                    END IF;
                END LOOP;
                IF cardinality(bumped) > 0 THEN
                    UPDATE containers c SET ns_generation = c.ns_generation + 1 WHERE c.id = ANY(bumped);
                END IF;
                RETURN NULL;
            END;
            $$;";

        // F20 component rules, in the order they are named: LeadingSlash, EmptySegment, DotSegment, NulByte, LongComponent. The
        // rule reported is the first that applied. A zero-byte key ending in '/' is a folder and keeps its slash.
        private const string F20FixFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_f20_fix(k bytea, folder boolean, OUT k2 bytea, OUT r varchar) LANGUAGE plpgsql IMMUTABLE AS $$
            DECLARE
                parts bytea[] := pepperx_key_parts(k);
                n int := cardinality(parts);
                i int;
                seg bytea;
                p int;
                cut int;
                fixed bytea;
            BEGIN
                r := NULL;
                k2 := ''::bytea;
                FOR i IN 1 .. n LOOP
                    seg := parts[i];
                    IF i = n AND n > 1 AND length(seg) = 0 AND folder THEN
                        k2 := k2 || '\x2f'::bytea;
                        CONTINUE;
                    END IF;
                    IF length(seg) = 0 THEN
                        seg := '\x5f'::bytea;
                        r := COALESCE(r, CASE WHEN i = 1 AND n > 1 THEN 'LeadingSlash' ELSE 'EmptySegment' END);
                    ELSIF seg = '\x2e'::bytea THEN
                        seg := '\x253245'::bytea;
                        r := COALESCE(r, 'DotSegment');
                    ELSIF seg = '\x2e2e'::bytea THEN
                        seg := '\x253245253245'::bytea;
                        r := COALESCE(r, 'DotSegment');
                    END IF;
                    p := position('\x00'::bytea IN seg);
                    IF p > 0 THEN
                        fixed := ''::bytea;
                        WHILE p > 0 LOOP
                            fixed := fixed || substring(seg FROM 1 FOR p - 1) || '\x253030'::bytea;
                            seg := substring(seg FROM p + 1);
                            p := position('\x00'::bytea IN seg);
                        END LOOP;
                        seg := fixed || seg;
                        r := COALESCE(r, 'NulByte');
                    END IF;
                    IF length(seg) > 255 THEN
                        cut := 246;
                        WHILE cut > 0 AND get_byte(seg, cut) BETWEEN 128 AND 191 LOOP
                            cut := cut - 1;
                        END LOOP;
                        seg := substring(seg FROM 1 FOR cut) || '\x7e'::bytea || convert_to(left(encode(sha256(parts[i]), 'hex'), 8), 'UTF8');
                        r := COALESCE(r, 'LongComponent');
                    END IF;
                    k2 := k2 || CASE WHEN i > 1 THEN '\x2f'::bytea ELSE ''::bytea END || seg;
                END LOOP;
            END;
            $$;";

        // TargetTaken: '~' and the first 8 hex digits of the old key's SHA-256 go before the extension of the last part.
        private const string F20TakenFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_f20_taken(k bytea, old bytea) RETURNS bytea LANGUAGE plpgsql IMMUTABLE AS $$
            DECLARE
                folder boolean := length(k) > 1 AND get_byte(k, length(k) - 1) = 47;
                body bytea := CASE WHEN length(k) > 1 AND get_byte(k, length(k) - 1) = 47 THEN substring(k FROM 1 FOR length(k) - 1) ELSE k END;
                slash int := 0;
                dot int := 0;
                i int;
                tag bytea := '\x7e'::bytea || convert_to(left(encode(sha256(old), 'hex'), 8), 'UTF8');
            BEGIN
                FOR i IN 0 .. length(body) - 1 LOOP
                    IF get_byte(body, i) = 47 THEN
                        slash := i + 1;
                        dot := 0;
                    ELSIF get_byte(body, i) = 46 AND i > slash THEN
                        dot := i + 1;
                    END IF;
                END LOOP;
                IF dot > 0 THEN
                    body := substring(body FROM 1 FOR dot - 1) || tag || substring(body FROM dot);
                ELSE
                    body := body || tag;
                END IF;
                RETURN body || CASE WHEN folder THEN '\x2f'::bytea ELSE ''::bytea END;
            END;
            $$;";

        #endregion

        #region Private-Methods

        // The search change log names a key by its current path, so a value written in place after a directory rename is indexed
        // under the key it has now (OQ3). The key at write is the fallback for a row with no entry.
        private static List<string> SearchLogUsesCurrentKey()
        {
            return new List<string>();
        }

        #endregion
    }
}
