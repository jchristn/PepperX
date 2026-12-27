namespace PepperX.Core.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// What registering snapshots from their manifests did (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN8).
    /// </summary>
    public class SnapshotRegistration
    {
        #region Public-Members

        /// <summary>
        /// Most lines <see cref="Missing"/> has.
        /// </summary>
        public const int MaxMissingLines = 1000;

        /// <summary>
        /// Snapshots registered.
        /// </summary>
        public int Snapshots { get; set; } = 0;

        /// <summary>
        /// Manifests that could not be registered (logged).
        /// </summary>
        public int Failed { get; set; } = 0;

        /// <summary>
        /// Objects and versions that a snapshot has in its manifest and did not get back, over every registered snapshot. Each name of
        /// a hard-linked file counts.
        /// </summary>
        public long ObjectsMissing { get; set; } = 0;

        /// <summary>
        /// Objects and versions that this run added to snapshots an earlier run registered without them.
        /// </summary>
        public long ObjectsAdded { get; set; } = 0;

        /// <summary>
        /// One line for each of <see cref="ObjectsMissing"/> that says which one and why, up to <see cref="MaxMissingLines"/>.
        /// </summary>
        public List<string> Missing { get; } = new List<string>();

        /// <summary>
        /// Extents a registered snapshot holds the file of, by identifier, with the file's size.
        /// </summary>
        public Dictionary<string, long> Extents { get; } = new Dictionary<string, long>(StringComparer.Ordinal);

        #endregion
    }
}
