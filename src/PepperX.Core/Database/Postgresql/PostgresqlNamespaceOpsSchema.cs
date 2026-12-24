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
                CachedObjectFunction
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

        #endregion
    }
}
