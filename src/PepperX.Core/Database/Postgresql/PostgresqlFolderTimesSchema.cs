namespace PepperX.Core.Database.Postgresql
{
    using System.Collections.Generic;

    /// <summary>
    /// The times of folders when names in them change (archive/FILE_PROTOCOLS_PLAN.md FP12.2). A folder with a key of its own keeps them
    /// on its version row and the root folder in <c>fs_root_attributes</c>; an implicit folder (one that exists because keys are
    /// under it) has no row, so its last change goes to <c>fs_folder_changes</c>, until then it is when the folder appeared.
    /// Thread-safe.
    /// </summary>
    internal static class PostgresqlFolderTimesSchema
    {
        #region Internal-Members

        /// <summary>
        /// Schema version of the migration.
        /// </summary>
        internal const int MigrationVersion = 33;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The statements of migration 33.
        /// </summary>
        /// <returns>Statements, in order.</returns>
        internal static List<string> Migration()
        {
            return new List<string>
            {
                @"CREATE TABLE IF NOT EXISTS fs_folder_changes (
                    entry_id bigint PRIMARY KEY REFERENCES entries(entry_id) ON DELETE CASCADE,
                    changed_utc timestamptz NOT NULL
                );",

                // Moves the times of folders, given by path ('' is the root). A folder that is gone went with its last name,
                // so it stands for the nearest folder that is left. With chain, for changes that may have made the folder itself, the
                // folder above one that appeared in the last seconds moves too. Rows are changed in entry order, the root last, so that two callers with
                // common folders wait for each other and never deadlock. The change time always moves, also when the caller's clock is
                // behind the one that moved it last.
                @"CREATE OR REPLACE FUNCTION pepperx_fs_touch_folders(cid varchar, folders bytea[], chain boolean, stamp timestamptz) RETURNS integer LANGUAGE plpgsql AS $$
                DECLARE
                    k bytea;
                    p int;
                    id bigint;
                    e record;
                    ids bigint[] := '{}';
                    root boolean := false;
                    touched int := 0;
                BEGIN
                    FOREACH k IN ARRAY folders LOOP
                        id := NULL;
                        WHILE length(k) > 0 LOOP
                            id := pepperx_entry_at(cid, k || '\x2f'::bytea);
                            EXIT WHEN id IS NOT NULL;
                            p := length(k);
                            WHILE p > 0 AND get_byte(k, p - 1) <> 47 LOOP
                                p := p - 1;
                            END LOOP;
                            k := CASE WHEN p <= 1 THEN ''::bytea ELSE substring(k FROM 1 FOR p - 1) END;
                        END LOOP;
                        IF id IS NULL THEN
                            root := root OR length(k) = 0;
                            CONTINUE;
                        END IF;
                        WHILE id IS NOT NULL AND NOT id = ANY(ids) LOOP
                            SELECT n.entry_id, n.parent_id, n.created_utc INTO e FROM entries n WHERE n.entry_id = id AND n.kind = 2 AND NOT n.is_marker;
                            EXIT WHEN NOT FOUND;
                            ids := ids || e.entry_id;
                            EXIT WHEN NOT chain OR e.created_utc < now() - interval '10 seconds';
                            SELECT n.entry_id INTO id FROM entries n WHERE n.object_id = e.parent_id AND n.container_id = cid AND n.kind = 2 AND NOT n.is_marker LIMIT 1;
                            IF NOT FOUND THEN
                                root := true;
                                id := NULL;
                            END IF;
                        END LOOP;
                    END LOOP;
                    FOR e IN SELECT n.entry_id, n.object_id FROM entries n WHERE n.entry_id = ANY(ids) ORDER BY n.entry_id LOOP
                        UPDATE extents x SET mtime_utc = stamp, ctime_utc = GREATEST(x.ctime_utc + interval '1 microsecond', stamp),
                            birth_utc = COALESCE(x.birth_utc, x.created_utc), version = x.version + 1
                            WHERE x.object_id = e.object_id AND x.state = 'Active';
                        IF NOT FOUND THEN
                            INSERT INTO fs_folder_changes AS f (entry_id, changed_utc) SELECT n.entry_id, stamp FROM entries n WHERE n.entry_id = e.entry_id FOR KEY SHARE
                                ON CONFLICT (entry_id) DO UPDATE SET changed_utc = GREATEST(f.changed_utc + interval '1 microsecond', stamp);
                        END IF;
                        touched := touched + 1;
                    END LOOP;
                    IF root THEN
                        INSERT INTO fs_root_attributes AS r (container_id, modified_utc, changed_utc, change_counter) SELECT c.id, stamp, stamp, 1 FROM containers c WHERE c.id = cid
                            ON CONFLICT (container_id) DO UPDATE SET modified_utc = stamp, changed_utc = GREATEST(r.changed_utc + interval '1 microsecond', stamp),
                            change_counter = r.change_counter + 1;
                        touched := touched + 1;
                    END IF;
                    RETURN touched;
                END;
                $$;"
            };
        }

        #endregion
    }
}
