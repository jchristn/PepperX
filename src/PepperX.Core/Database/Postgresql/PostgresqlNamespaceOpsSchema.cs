namespace PepperX.Core.Database.Postgresql
{
    using System.Collections.Generic;

    /// <summary>
    /// Migration 26: namespace operations over the entry tree (archive/FILE_PROTOCOLS_PLAN.md FP3.2 to FP3.8): the entry cache check,
    /// file operations, rename, the listing walk, and attributes. Migration 23 built the tree; databases already at 25 get the
    /// rest here. This type is thread-safe.
    /// </summary>
    internal static class PostgresqlNamespaceOpsSchema
    {
        #region Internal-Members

        /// <summary>
        /// Schema version of the migration.
        /// </summary>
        internal const int MigrationVersion = 26;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The statements of migration 26.
        /// </summary>
        /// <returns>Statements, in order.</returns>
        internal static List<string> Migration()
        {
            return new List<string>
            {
                CachedObjectFunction,
                EntryAtFunction,
                LinkFunction,
                UnlinkNameFunction,
                MarkSymlinkFunction,
                // A link's name now goes with its object, as a file's does.
                PostgresqlNamespaceSchema.ReconcileFunction,
                // A link resolves as the string holding its target.
                PostgresqlNamespaceSchema.ResolveFunction,
                // A hard link adds a name to an object that has one.
                PostgresqlNamespaceSchema.EntryCreateFunction,
                // FLUSHDB's sweep of names, with sequential scans off.
                PostgresqlNamespaceSchema.SweepFunction,
                // Names of inserted rows, looked up per row.
                PostgresqlNamespaceSchema.InsertedFunction,
                // FP3.7: a folder's entries in entry ID order, the cookie a listing resumes after.
                @"CREATE INDEX IF NOT EXISTS ix_entries_dir ON entries (parent_id, entry_id) WHERE NOT is_marker;",
                // FP3.8: a folder rename moves the versions and delete markers under it by key range.
                @"CREATE INDEX IF NOT EXISTS ix_extents_history_key ON extents (container_id, object_key) WHERE state IN ('Noncurrent', 'DeleteMarker');",
                // FP3.7: SCAN walks a container's names in entry ID order.
                @"CREATE INDEX IF NOT EXISTS ix_entries_scan ON entries (container_id, entry_id) WHERE NOT is_marker;",
                EntryPathFunction,
                RenameFunction,
                SuccessorFunction,
                WalkDirFunction,
                WalkFunction
            };
        }

        #endregion

        #region Private-Members

        // FP3.2: a cached resolution holds while the container's namespace generation is unchanged and the object is current.
        private const string CachedObjectFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_cached_object(cid varchar, oid bigint, gen bigint) RETURNS bigint LANGUAGE sql STABLE AS $$
                SELECT oid WHERE oid > 0
                    AND EXISTS (SELECT 1 FROM containers c WHERE c.id = cid AND c.ns_generation = gen)
                    AND EXISTS (SELECT 1 FROM extents x WHERE x.object_id = oid AND x.container_id = cid AND x.state = 'Active');
            $$;";

        // The live entry a key names (a folder for a key ending in '/'), or null.
        private const string EntryAtFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_entry_at(cid varchar, k bytea) RETURNS bigint LANGUAGE plpgsql STABLE SET enable_seqscan = off AS $$
            DECLARE
                parts bytea[] := pepperx_key_parts(k);
                n int := cardinality(parts);
                is_dir boolean := false;
                parent bigint;
                found bigint;
            BEGIN
                IF n > 1 AND length(parts[n]) = 0 THEN
                    is_dir := true;
                    n := n - 1;
                END IF;
                IF n < 1 OR length(parts[n]) = 0 THEN
                    RETURN NULL;
                END IF;
                IF n = 1 THEN
                    SELECT root_object_id INTO parent FROM containers WHERE id = cid;
                ELSE
                    parent := pepperx_resolve(cid, substring(k FROM 1 FOR length(k) - length(parts[n]) - CASE WHEN is_dir THEN 1 ELSE 0 END), 0::smallint, false);
                END IF;
                IF parent IS NULL THEN
                    RETURN NULL;
                END IF;
                SELECT e.entry_id INTO found FROM entries e WHERE e.container_id = cid AND e.parent_id = parent AND e.name = parts[n]
                    AND NOT e.is_marker AND (e.kind = 2) = is_dir;
                RETURN found;
            END;
            $$;";

        // FP3.5 hard link: one more name for a file's object. The object's rows count the names (nlink).
        private const string LinkFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_fs_link(cid varchar, src bytea, dst bytea) RETURNS bigint LANGUAGE plpgsql SET enable_seqscan = off AS $$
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
                PERFORM set_config('pepperx.ns_link', 'on', true);
                PERFORM pepperx_entry_create(cid, dst, oid, 1::smallint, false);
                PERFORM set_config('pepperx.ns_link', 'off', true);
                UPDATE extents SET nlink = nlink + 1, ctime_utc = now() WHERE object_id = oid AND state = 'Active';
                RETURN oid;
            END;
            $$;";

        // FP3.5: remove one name of an object that has others (true), or report that the name is its last (false: the caller
        // deletes the object, versions and all, as a delete of the key does).
        private const string UnlinkNameFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_fs_unlink_name(cid varchar, k bytea) RETURNS boolean LANGUAGE plpgsql SET enable_seqscan = off AS $$
            DECLARE
                eid bigint;
                oid bigint;
            BEGIN
                eid := pepperx_entry_at(cid, k);
                IF eid IS NULL THEN
                    RETURN false;
                END IF;
                SELECT e.object_id INTO oid FROM entries e WHERE e.entry_id = eid;
                PERFORM pg_advisory_xact_lock(1349412430, pepperx_ns_lock_key(oid));
                IF (SELECT count(*) FROM entries e WHERE e.object_id = oid AND NOT e.is_marker) < 2 THEN
                    RETURN false;
                END IF;
                DELETE FROM entries WHERE object_id = oid AND entry_id = eid;
                UPDATE extents SET nlink = greatest(nlink - 1, 1), ctime_utc = now() WHERE object_id = oid AND state = 'Active';
                RETURN true;
            END;
            $$;";

        // FP3.5 symlink: the object holds the target as its content; its entry says it is a link.
        private const string MarkSymlinkFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_fs_mark_symlink(cid varchar, k bytea, target bytea) RETURNS boolean LANGUAGE plpgsql SET enable_seqscan = off AS $$
            DECLARE
                eid bigint := pepperx_entry_at(cid, k);
            BEGIN
                IF eid IS NULL THEN
                    RETURN false;
                END IF;
                UPDATE entries SET kind = 3, symlink_target = target WHERE entry_id = eid AND kind = 1;
                RETURN FOUND;
            END;
            $$;";


        // The full key of one entry (a folder's ends in '/'), built up to the root; null when it is not reachable.
        private const string EntryPathFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_entry_path(eid bigint) RETURNS bytea LANGUAGE plpgsql STABLE SET enable_seqscan = off AS $$
            DECLARE
                cid varchar;
                par bigint;
                nm bytea;
                knd smallint;
                root bigint;
                path bytea;
                guard int := 0;
            BEGIN
                SELECT e.container_id, e.parent_id, e.name, e.kind INTO cid, par, nm, knd FROM entries e WHERE e.entry_id = eid;
                IF NOT FOUND THEN
                    RETURN NULL;
                END IF;
                SELECT c.root_object_id INTO root FROM containers c WHERE c.id = cid;
                path := nm || CASE WHEN knd = 2 THEN '\x2f'::bytea ELSE ''::bytea END;
                WHILE par <> root LOOP
                    guard := guard + 1;
                    IF guard > 4096 THEN
                        RETURN NULL;
                    END IF;
                    SELECT p.parent_id, p.name INTO par, nm FROM entries p WHERE p.object_id = par AND NOT p.is_marker AND p.kind = 2
                        ORDER BY p.object_id, p.entry_id LIMIT 1;
                    IF NOT FOUND THEN
                        RETURN NULL;
                    END IF;
                    path := nm || '\x2f'::bytea || path;
                END LOOP;
                RETURN path;
            END;
            $$;";

        // FP3.6 rename: one entry update (the name moves, its object and every name under a folder stay). Locks the folders involved
        // and the object in object ID order; refuses a move into the moved folder itself (RenameCycle) and an existing target
        // (AlreadyExists: the caller removes a target it replaces first). The rows of the moved objects (current, versions, delete
        // markers) take the new keys, without the per-row entry triggers (pepperx.ns_bulk), so every reader by key sees the new names.
        private const string RenameFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_fs_rename(cid varchar, src bytea, dst bytea) RETURNS bigint LANGUAGE plpgsql SET enable_seqscan = off AS $$
            DECLARE
                sid bigint;
                s record;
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
                PERFORM pg_advisory_xact_lock(1349412430, pepperx_ns_lock_key(q.x))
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
                SELECT e.entry_id INTO taken FROM entries e WHERE e.container_id = cid AND e.parent_id = dparent AND e.name = dname AND NOT e.is_marker;
                IF taken = sid THEN
                    RETURN sid;
                END IF;
                IF taken IS NOT NULL THEN
                    RAISE EXCEPTION 'AlreadyExists' USING ERRCODE = 'PX018', HINT = encode(dst, 'hex');
                END IF;
                IF insensitive AND EXISTS (SELECT 1 FROM entries e WHERE e.container_id = cid AND e.parent_id = dparent
                    AND e.folded_name = pepperx_fold(dname) AND NOT e.is_marker AND e.entry_id <> sid) THEN
                    RAISE EXCEPTION 'NameCase' USING ERRCODE = 'PX014', HINT = encode(dst, 'hex');
                END IF;
                DELETE FROM entries e WHERE e.container_id = cid AND e.parent_id = dparent AND e.name = dname AND e.is_marker AND (e.kind = 2) = is_dir;
                UPDATE entries SET parent_id = dparent, name = dname, folded_name = CASE WHEN insensitive THEN pepperx_fold(dname) END
                    WHERE entry_id = sid;
                oldp := src || CASE WHEN is_dir THEN '\x2f'::bytea ELSE ''::bytea END;
                newp := dst || CASE WHEN is_dir THEN '\x2f'::bytea ELSE ''::bytea END;
                PERFORM set_config('pepperx.ns_bulk', 'on', true);
                -- FP3.8: the versions and delete markers go with the name too, so an object's history is listed under its name.
                IF is_dir THEN
                    UPDATE extents SET object_key = newp || substring(object_key FROM length(oldp) + 1)
                        WHERE container_id = cid AND state = 'Active' AND object_key >= oldp
                        AND object_key < substring(oldp FROM 1 FOR length(oldp) - 1) || '\x30'::bytea;
                    UPDATE extents SET object_key = newp || substring(object_key FROM length(oldp) + 1)
                        WHERE container_id = cid AND state IN ('Noncurrent', 'DeleteMarker') AND object_key >= oldp
                        AND object_key < substring(oldp FROM 1 FOR length(oldp) - 1) || '\x30'::bytea;
                ELSE
                    UPDATE extents SET object_key = newp WHERE object_id = s.object_id AND state IN ('Active', 'Noncurrent', 'DeleteMarker') AND object_key = oldp;
                END IF;
                PERFORM set_config('pepperx.ns_bulk', COALESCE(bulk, 'off'), true);
                RETURN sid;
            END;
            $$;";

        // The first byte string after every string that starts with b, or null when there is none (b empty or all 0xFF).
        private const string SuccessorFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_bytes_successor(b bytea) RETURNS bytea LANGUAGE plpgsql IMMUTABLE AS $$
            DECLARE
                r bytea := b;
                n int;
            BEGIN
                LOOP
                    n := length(r);
                    IF n = 0 THEN
                        RETURN NULL;
                    END IF;
                    IF get_byte(r, n - 1) < 255 THEN
                        RETURN set_byte(r, n - 1, get_byte(r, n - 1) + 1);
                    END IF;
                    r := substring(r FROM 1 FOR n - 1);
                END LOOP;
            END;
            $$;";

        // FP3.7, layout 4.9: one folder's part of the byte-ordered walk. Siblings in sort_name order (a folder sorts as its name and
        // '/'); an explicit folder is its own key before its children; an implicit one gives only its children. At most budget keys.
        private const string WalkDirFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_walk_dir(cid varchar, dir bigint, path bytea, after_name bytea, lo bytea, hi bytea, budget int)
                RETURNS TABLE (oid bigint, k bytea) LANGUAGE plpgsql STABLE SET enable_seqscan = off AS $$
            DECLARE
                r record;
                sub record;
                remaining int := budget;
            BEGIN
                IF remaining <= 0 THEN
                    RETURN;
                END IF;
                FOR r IN SELECT e.name, e.kind, e.object_id FROM entries e
                    WHERE e.container_id = cid AND e.parent_id = dir AND NOT e.is_marker
                        AND (after_name IS NULL OR e.sort_name > after_name)
                        AND (lo IS NULL OR e.sort_name >= lo) AND (hi IS NULL OR e.sort_name < hi)
                    ORDER BY e.sort_name LOOP
                    IF r.kind = 2 THEN
                        IF EXISTS (SELECT 1 FROM extents x WHERE x.object_id = r.object_id AND x.state = 'Active') THEN
                            oid := r.object_id;
                            k := path || r.name || '\x2f'::bytea;
                            RETURN NEXT;
                            remaining := remaining - 1;
                            EXIT WHEN remaining <= 0;
                        END IF;
                        FOR sub IN SELECT w.oid, w.k FROM pepperx_walk_dir(cid, r.object_id, path || r.name || '\x2f'::bytea, NULL, NULL, NULL, remaining) w LOOP
                            oid := sub.oid;
                            k := sub.k;
                            RETURN NEXT;
                            remaining := remaining - 1;
                        END LOOP;
                    ELSE
                        oid := r.object_id;
                        k := path || r.name;
                        RETURN NEXT;
                        remaining := remaining - 1;
                    END IF;
                    EXIT WHEN remaining <= 0;
                END LOOP;
            END;
            $$;";

        // FP3.7, layout 7.5: the live keys of a container in byte order of the full key, from the entry tree. A prefix names the
        // deepest folder it spells out and a sort_name range in it; after (exclusive) resolves its parts and resumes in each folder
        // of its path after the part, from the deepest up; with inclusive, after itself is listed too. At most n keys, in order (read
        // them WITH ORDINALITY).
        private const string WalkFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_walk(cid varchar, pfx bytea, after bytea, n int, inclusive boolean)
                RETURNS TABLE (oid bigint, k bytea) LANGUAGE plpgsql STABLE SET enable_seqscan = off AS $$
            DECLARE
                root bigint;
                base bigint;
                base_path bytea := ''::bytea;
                name_lo bytea;
                name_hi bytea;
                upper_bound bytea;
                pparts bytea[];
                aparts bytea[];
                m int;
                i int;
                d bigint;
                dirs bigint[];
                paths bytea[];
                curs bytea[];
                los bytea[];
                depth int;
                descended boolean := true;
                remaining int := n;
                sub record;
            BEGIN
                SELECT c.root_object_id INTO root FROM containers c WHERE c.id = cid;
                IF root IS NULL OR n <= 0 THEN
                    RETURN;
                END IF;
                base := root;
                IF pfx IS NOT NULL AND length(pfx) > 0 THEN
                    upper_bound := pepperx_bytes_successor(pfx);
                    pparts := pepperx_key_parts(pfx);
                    FOR i IN 1 .. cardinality(pparts) - 1 LOOP
                        SELECT e.object_id INTO d FROM entries e WHERE e.container_id = cid AND e.parent_id = base AND e.name = pparts[i]
                            AND NOT e.is_marker AND e.kind = 2;
                        IF d IS NULL THEN
                            RETURN;
                        END IF;
                        base := d;
                        base_path := base_path || pparts[i] || '\x2f'::bytea;
                    END LOOP;
                    IF length(pparts[cardinality(pparts)]) > 0 THEN
                        name_lo := pparts[cardinality(pparts)];
                        name_hi := pepperx_bytes_successor(name_lo);
                    END IF;
                    IF after IS NOT NULL AND after < pfx THEN
                        after := NULL;
                    END IF;
                    IF after IS NOT NULL AND upper_bound IS NOT NULL AND after >= upper_bound THEN
                        RETURN;
                    END IF;
                END IF;
                -- A prefix that names a folder ('img/') lists the folder's own key when it has one.
                IF name_lo IS NULL AND base <> root AND (after IS NULL OR (inclusive AND after = base_path))
                    AND EXISTS (SELECT 1 FROM extents x WHERE x.object_id = base AND x.state = 'Active') THEN
                    oid := base;
                    k := base_path;
                    RETURN NEXT;
                    remaining := remaining - 1;
                END IF;
                dirs := ARRAY[base];
                paths := ARRAY[base_path];
                curs := ARRAY[NULL::bytea];
                los := ARRAY[NULL::bytea];
                depth := 1;
                IF after IS NOT NULL THEN
                    aparts := pepperx_key_parts(substring(after FROM length(base_path) + 1));
                    m := cardinality(aparts);
                    FOR i IN 1 .. m - 1 LOOP
                        curs[depth] := aparts[i] || '\x2f'::bytea;
                        d := NULL;
                        SELECT e.object_id INTO d FROM entries e WHERE e.container_id = cid AND e.parent_id = dirs[depth] AND e.name = aparts[i]
                            AND NOT e.is_marker AND e.kind = 2;
                        IF d IS NULL THEN
                            descended := false;
                            EXIT;
                        END IF;
                        depth := depth + 1;
                        dirs[depth] := d;
                        paths[depth] := paths[depth - 1] || aparts[i] || '\x2f'::bytea;
                        curs[depth] := NULL;
                        los[depth] := NULL;
                    END LOOP;
                    IF descended AND m >= 1 AND length(aparts[m]) > 0 THEN
                        IF inclusive THEN
                            los[depth] := aparts[m];
                        ELSE
                            curs[depth] := aparts[m];
                        END IF;
                    ELSIF descended AND inclusive AND depth > 1 AND remaining > 0
                        AND EXISTS (SELECT 1 FROM extents x WHERE x.object_id = dirs[depth] AND x.state = 'Active') THEN
                        -- An inclusive start at a folder's own key ('img/') lists that key first.
                        oid := dirs[depth];
                        k := paths[depth];
                        RETURN NEXT;
                        remaining := remaining - 1;
                    END IF;
                END IF;
                WHILE depth >= 1 AND remaining > 0 LOOP
                    FOR sub IN SELECT w.oid, w.k FROM pepperx_walk_dir(cid, dirs[depth], paths[depth], curs[depth],
                        CASE WHEN depth = 1 THEN greatest(name_lo, los[1]) ELSE los[depth] END, CASE WHEN depth = 1 THEN name_hi END, remaining) w LOOP
                        oid := sub.oid;
                        k := sub.k;
                        RETURN NEXT;
                        remaining := remaining - 1;
                    END LOOP;
                    depth := depth - 1;
                END LOOP;
            END;
            $$;";

        #endregion
    }
}
