namespace PepperX.Core.Database.Postgresql
{
    using System.Collections.Generic;

    /// <summary>
    /// Migration 35 (archive/FILE_PROTOCOLS_PLAN.md FP27): what the background work that moves onto the unified job table needs from it. A
    /// job that is asked for again while it runs (a sweep of a container whose keys are deleted meanwhile) runs once more when it
    /// ends. Backups and clones keep their catalog tables; a row that an older version left in progress has no job, and the
    /// maintenance pass marks it failed once it is stale, as before.
    /// </summary>
    internal static class PostgresqlFeatureJobSchema
    {
        #region Internal-Members

        /// <summary>
        /// Schema version of the migration.
        /// </summary>
        internal const int MigrationVersion = 35;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The statements of migration 35.
        /// </summary>
        /// <returns>Statements, in order.</returns>
        internal static List<string> Migration()
        {
            return new List<string>
            {
                @"ALTER TABLE storage_jobs ADD COLUMN IF NOT EXISTS rerun boolean NOT NULL DEFAULT false;",
                @"CREATE INDEX IF NOT EXISTS ix_clones_source_snapshot ON clones (source_snapshot_id) WHERE state = 'Copying';",
                // The scheduled compaction looks for files that are still in many pieces.
                @"CREATE INDEX IF NOT EXISTS ix_extents_pieced ON extents (object_id) WHERE content_form = 2 AND state = 'Active';"
            };
        }

        #endregion
    }
}
