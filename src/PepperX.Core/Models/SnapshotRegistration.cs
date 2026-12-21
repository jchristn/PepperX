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
        /// Snapshots registered.
        /// </summary>
        public int Snapshots { get; set; } = 0;

        /// <summary>
        /// Manifests that could not be registered (logged).
        /// </summary>
        public int Failed { get; set; } = 0;

        /// <summary>
        /// Extents a registered snapshot holds the file of, by identifier, with the file's size.
        /// </summary>
        public Dictionary<string, long> Extents { get; } = new Dictionary<string, long>(StringComparer.Ordinal);

        #endregion
    }
}
