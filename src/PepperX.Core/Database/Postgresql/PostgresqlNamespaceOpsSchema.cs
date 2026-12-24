namespace PepperX.Core.Database.Postgresql
{
    using System.Collections.Generic;

    /// <summary>
    /// Migration 26: namespace operations over the entry tree (FILE_PROTOCOLS_PLAN.md FP3.2 to FP3.8): the entry cache check,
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
                PostgresqlNamespaceSchema.EntryCreateFunction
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


        #endregion
    }
}
