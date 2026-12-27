namespace PepperX.Core.Database.Postgresql
{
    using System.Collections.Generic;

    /// <summary>
    /// Migration 49 (archive/FILE_PROTOCOLS_PLAN.md FP13): the containers with caching grants of a protocol, found by one index probe each.
    /// Additive; moves no data.
    /// </summary>
    internal static class PostgresqlCachingIndexSchema
    {
        /// <summary>
        /// Schema version.
        /// </summary>
        internal const int MigrationVersion = 49;

        /// <summary>
        /// The statements. Every one is idempotent.
        /// </summary>
        /// <returns>Statements, in order.</returns>
        internal static List<string> Migration()
        {
            return new List<string>
            {
                @"CREATE INDEX IF NOT EXISTS ix_fs_caching_grants_container ON fs_caching_grants (protocol, container_id) WHERE object_id IS NOT NULL;"
            };
        }
    }
}
