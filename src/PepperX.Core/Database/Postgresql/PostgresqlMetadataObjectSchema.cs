namespace PepperX.Core.Database.Postgresql
{
    using System.Collections.Generic;

    /// <summary>
    /// The metadata object of versions without a file of their own (archive/FILE_PROTOCOLS_PLAN.md FP4.9). A version stored as one extent
    /// has its freeform metadata object in the header of its file. Inline content and piece lists have no such file, so a write
    /// of part of an object keeps the metadata object in the version row. The column is null for every other row, and adding it
    /// rewrites nothing. The migration also makes the hard link functions count an object's names instead of adding to its link
    /// count, and give the object's rows the key of a name it still has when the name they were stored under goes. This type is
    /// thread-safe.
    /// </summary>
    internal static class PostgresqlMetadataObjectSchema
    {
        #region Internal-Members

        /// <summary>
        /// Schema version of the migration.
        /// </summary>
        internal const int MigrationVersion = 38;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The statements of migration 38.
        /// </summary>
        /// <returns>Statements, in order.</returns>
        internal static List<string> Migration()
        {
            return new List<string>
            {
                @"ALTER TABLE extents ADD COLUMN IF NOT EXISTS metadata_object bytea;",
                // The files with more than one name: listings ask whether a container has any, and list each under every name.
                @"CREATE INDEX IF NOT EXISTS ix_extents_linked ON extents (container_id) WHERE nlink > 1 AND state = 'Active';",
                LinkFunction,
                UnlinkNameFunction
            };
        }

        #endregion

        #region Private-Members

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
                PERFORM pg_advisory_xact_lock(1349412430, pepperx_ns_lock_key(oid));
                PERFORM set_config('pepperx.ns_link', 'on', true);
                PERFORM pepperx_entry_create(cid, dst, oid, 1::smallint, false);
                PERFORM set_config('pepperx.ns_link', 'off', true);
                UPDATE extents SET nlink = (SELECT count(*) FROM entries e WHERE e.object_id = oid AND NOT e.is_marker), ctime_utc = now()
                    WHERE object_id = oid AND state = 'Active';
                RETURN oid;
            END;
            $$;";

        private const string UnlinkNameFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_fs_unlink_name(cid varchar, k bytea) RETURNS boolean LANGUAGE plpgsql SET enable_seqscan = off AS $$
            DECLARE
                eid bigint;
                oid bigint;
                remaining bytea[];
                bulk text := current_setting('pepperx.ns_bulk', true);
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
                SELECT array_agg(p.path ORDER BY p.path) INTO remaining
                    FROM (SELECT pepperx_entry_path(e.entry_id) AS path FROM entries e WHERE e.object_id = oid AND NOT e.is_marker) p WHERE p.path IS NOT NULL;
                UPDATE extents SET nlink = (SELECT count(*) FROM entries e WHERE e.object_id = oid AND NOT e.is_marker), ctime_utc = now()
                    WHERE object_id = oid AND state = 'Active';
                -- The entries are right already, so the row's new key must not move one (ns_bulk).
                PERFORM set_config('pepperx.ns_bulk', 'on', true);
                UPDATE extents SET object_key = remaining[1] WHERE object_id = oid AND state IN ('Active', 'Noncurrent', 'DeleteMarker')
                    AND remaining IS NOT NULL AND object_key <> ALL(remaining);
                PERFORM set_config('pepperx.ns_bulk', COALESCE(bulk, 'off'), true);
                RETURN true;
            END;
            $$;";

        #endregion
    }
}
