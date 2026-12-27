namespace PepperX.Core.Database.Postgresql
{
    using System.Collections.Generic;

    /// <summary>
    /// Migration 47 (archive/FILE_PROTOCOLS_PLAN.md FP28): the names of deleted files in a versioned container. A versioned delete left the
    /// name in its folder: file clients and the filesystem API still listed it, and the folder could not be removed. The name is a
    /// delete marker now, and a folder that holds nothing else becomes one too, with the histories in it: their versions keep their
    /// keys, and a file written there again continues its history. This type is thread-safe.
    /// </summary>
    internal static class PostgresqlRemovedNameSchema
    {
        #region Internal-Members

        /// <summary>
        /// Schema version.
        /// </summary>
        internal const int MigrationVersion = 47;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The statements of migration 47.
        /// </summary>
        /// <returns>Statements, in order.</returns>
        internal static List<string> Migration()
        {
            return new List<string>
            {
                PostgresqlNamespaceSchema.HistoriesMoveFunction,
                PostgresqlNamespaceSchema.ResolveFunction,
                PostgresqlNamespaceSchema.ObjectPathFunction,
                PostgresqlNamespaceSchema.EntryCreateFunction,
                PostgresqlNamespaceSchema.PruneFunction,
                PostgresqlNamespaceSchema.MarkerAtFunction,
                PostgresqlNamespaceSchema.ReconcileFunction,
                PostgresqlRenameJobSchema.WalkFunction,
                PostgresqlRenameJobSchema.RenameFunction,
                @"DROP TRIGGER IF EXISTS trg_extents_entry_reconcile_update ON extents;",
                PostgresqlNamespaceSchema.ReconcileUpdateTrigger,

                // The names that versioned deletes left before this migration: those of objects whose newest row is a delete marker.
                @"DO $$
                DECLARE
                    r record;
                BEGIN
                    FOR r IN SELECT DISTINCT x.container_id, x.object_id, x.object_key, x.value_type FROM extents x
                        WHERE x.state = 'DeleteMarker' AND EXISTS (SELECT 1 FROM entries e WHERE e.object_id = x.object_id AND NOT e.is_marker)
                            AND NOT EXISTS (SELECT 1 FROM extents a WHERE a.object_id = x.object_id AND a.state = 'Active')
                    LOOP
                        PERFORM pepperx_entry_reconcile(r.container_id, r.object_id, r.object_key, r.value_type);
                    END LOOP;
                END;
                $$;"
            };
        }

        #endregion
    }
}
