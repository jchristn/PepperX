namespace PepperX.Core.Database.Postgresql
{
    using System.Collections.Generic;

    /// <summary>
    /// Migration 32 (archive/FILE_PROTOCOLS_PLAN.md FP3.12): attributes of a container's root folder. The root has an object ID but no
    /// version row of its own (its key would be empty), so its mode, owner, group, times, Windows attributes, and change counter
    /// live in one row per container that is created the first time they change. A column left null means the container's
    /// default (the default folder mode, owner, and group, and the container's creation time), so a root nobody changed costs
    /// no row. Creating, linking, removing, or renaming a name in the root moves its modification and change times as for any
    /// folder. This type is thread-safe.
    /// </summary>
    internal static class PostgresqlRootAttributesSchema
    {
        #region Internal-Members

        /// <summary>
        /// Schema version of the migration.
        /// </summary>
        internal const int MigrationVersion = 32;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The statements of migration 32.
        /// </summary>
        /// <returns>Statements, in order.</returns>
        internal static List<string> Migration()
        {
            return new List<string>
            {
                @"CREATE TABLE IF NOT EXISTS fs_root_attributes (
                    container_id varchar(64) PRIMARY KEY REFERENCES containers(id) ON DELETE CASCADE,
                    mode integer,
                    uid bigint,
                    gid bigint,
                    dos_attributes integer,
                    accessed_utc timestamptz,
                    modified_utc timestamptz,
                    changed_utc timestamptz,
                    change_counter bigint NOT NULL DEFAULT 0
                );"
            };
        }

        #endregion
    }
}
