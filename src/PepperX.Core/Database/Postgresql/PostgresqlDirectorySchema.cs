namespace PepperX.Core.Database.Postgresql
{
    using System.Collections.Generic;

    /// <summary>
    /// Migration 39 (archive/FILE_PROTOCOLS_PLAN.md FP6.7): names of case-insensitive containers found in any spelling. Adds a
    /// function and moves no data.
    /// </summary>
    internal static class PostgresqlDirectorySchema
    {
        #region Internal-Members

        /// <summary>
        /// Schema version.
        /// </summary>
        internal const int MigrationVersion = 39;

        #endregion

        #region Private-Members

        // The stored spelling of a path in a case-insensitive container: each part that exists in its folder, exactly or in
        // another case (F14), is spelled as stored. The parts after the first that does not exist stay as given.
        private const string SpellingFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_fs_spelling(cid varchar, k bytea) RETURNS bytea LANGUAGE plpgsql STABLE SET enable_seqscan = off AS $$
            DECLARE
                parts bytea[] := pepperx_key_parts(k);
                n int := cardinality(parts);
                parent bigint;
                stored bytea;
                stored_oid bigint;
                stored_kind smallint;
                result bytea := ''::bytea;
            BEGIN
                SELECT root_object_id INTO parent FROM containers WHERE id = cid;
                FOR i IN 1 .. n LOOP
                    stored := NULL;
                    IF parent IS NOT NULL AND length(parts[i]) > 0 THEN
                        SELECT e.name, e.object_id, e.kind INTO stored, stored_oid, stored_kind FROM entries e
                            WHERE e.container_id = cid AND e.parent_id = parent AND e.name = parts[i] AND NOT e.is_marker;
                        IF stored IS NULL THEN
                            SELECT e.name, e.object_id, e.kind INTO stored, stored_oid, stored_kind FROM entries e
                                WHERE e.container_id = cid AND e.parent_id = parent AND e.folded_name = pepperx_fold(parts[i]) AND NOT e.is_marker;
                        END IF;
                    END IF;
                    parent := CASE WHEN stored IS NOT NULL AND stored_kind = 2 THEN stored_oid END;
                    result := result || CASE WHEN i > 1 THEN '\x2f'::bytea ELSE ''::bytea END || COALESCE(stored, parts[i]);
                END LOOP;
                RETURN result;
            END;
            $$;";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The statements of migration 39.
        /// </summary>
        /// <returns>Statements, in order.</returns>
        internal static List<string> Migration()
        {
            return new List<string>
            {
                SpellingFunction
            };
        }

        #endregion
    }
}
