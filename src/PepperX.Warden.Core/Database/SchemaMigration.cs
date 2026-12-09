namespace PepperX.Warden.Core.Database
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One versioned schema change for one provider: ordered, idempotent statements, recorded in
    /// <c>schema_migrations</c> once applied.
    /// </summary>
    public class SchemaMigration
    {
        /// <summary>
        /// Version number. Minimum 1; versions apply in ascending order.
        /// </summary>
        public int Version { get; }

        /// <summary>
        /// What the migration does. Never null.
        /// </summary>
        public string Description { get; }

        /// <summary>
        /// Statements, run in order. Never null.
        /// </summary>
        public List<string> Statements { get; }

        /// <summary>
        /// Instantiate a migration.
        /// </summary>
        /// <param name="version">Version, minimum 1.</param>
        /// <param name="description">Description.</param>
        /// <param name="statements">Ordered statements.</param>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="version"/> is below 1.</exception>
        /// <exception cref="ArgumentNullException"><paramref name="description"/> or <paramref name="statements"/> is null.</exception>
        public SchemaMigration(int version, string description, List<string> statements)
        {
            if (version < 1) throw new ArgumentOutOfRangeException(nameof(version), "version must be at least 1.");
            Version = version;
            Description = description ?? throw new ArgumentNullException(nameof(description));
            Statements = statements ?? throw new ArgumentNullException(nameof(statements));
        }
    }
}
