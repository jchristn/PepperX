namespace PepperX.Core.Database.Postgresql
{
    using System.Collections.Generic;

    /// <summary>
    /// Migration 31 (archive/FILE_PROTOCOLS_PLAN.md FP3.12): a symbolic link overwritten by content becomes an ordinary file. A link is
    /// an object whose content is its target, written with the content type <c>inode/symlink</c>, whose entry has kind 3 and the
    /// target. When a current string row of the object takes any other content type (an S3 or REST write, a RESP <c>SET</c> or
    /// <c>APPEND</c>), the entry becomes kind 1 and loses the target. A change that keeps the content type (attributes, labels,
    /// expiry) keeps the link. This type is thread-safe.
    /// </summary>
    internal static class PostgresqlSymlinkSchema
    {
        #region Internal-Members

        /// <summary>
        /// Schema version of the migration.
        /// </summary>
        internal const int MigrationVersion = 31;

        /// <summary>
        /// The content type that marks a link's object, in both modes.
        /// </summary>
        internal const string SymlinkContentType = PepperX.Core.Database.Memory.MemoryNamespaceMethods.SymlinkContentType;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The statements of migration 31.
        /// </summary>
        /// <returns>Statements, in order.</returns>
        internal static List<string> Migration()
        {
            return new List<string>
            {
                // Links only: the trigger below asks it whether a statement's rows can name a link at all.
                @"CREATE INDEX IF NOT EXISTS ix_entries_symlink ON entries (object_id) WHERE kind = 3;",
                OverwrittenFunction,
                @"DROP TRIGGER IF EXISTS trg_extents_symlink_insert ON extents;",
                @"DROP TRIGGER IF EXISTS trg_extents_symlink_update ON extents;",
                @"CREATE TRIGGER trg_extents_symlink_insert AFTER INSERT ON extents REFERENCING NEW TABLE AS changed FOR EACH STATEMENT
                    EXECUTE FUNCTION pepperx_symlinks_overwritten();",
                @"CREATE TRIGGER trg_extents_symlink_update AFTER UPDATE ON extents REFERENCING NEW TABLE AS changed FOR EACH STATEMENT
                    EXECUTE FUNCTION pepperx_symlinks_overwritten();"
            };
        }

        #endregion

        #region Private-Members

        // One statement per extents statement. Most databases hold no links, or none among the rows a statement touched: the first
        // probe reads the partial index of links and stops. The update names entries by object ID through the same index.
        private const string OverwrittenFunction =
            @"CREATE OR REPLACE FUNCTION pepperx_symlinks_overwritten() RETURNS trigger LANGUAGE plpgsql SET enable_seqscan = off AS $$
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM entries WHERE kind = 3) THEN
                    RETURN NULL;
                END IF;
                UPDATE entries e SET kind = 1, symlink_target = NULL
                    WHERE e.kind = 3 AND e.object_id IN (SELECT c.object_id FROM changed c
                        WHERE c.state = 'Active' AND c.value_type = 0 AND c.content_type IS DISTINCT FROM '" + SymlinkContentType + @"');
                RETURN NULL;
            END;
            $$;";

        #endregion
    }
}
