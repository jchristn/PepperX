namespace PepperX.Core.Models
{
    using System;

    /// <summary>
    /// A snapshot that holds a live folder, and where the folder was then (archive/FILE_PROTOCOLS_PLAN.md FP25).
    /// </summary>
    public class FolderSnapshot
    {
        #region Public-Members

        /// <summary>
        /// Snapshot identifier.
        /// </summary>
        public string SnapshotId { get; set; } = String.Empty;

        /// <summary>
        /// Snapshot name.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// The instant the snapshot shows.
        /// </summary>
        public DateTime AsOfUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// When the snapshot expires, or null.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>
        /// The folder's path in the snapshot; empty for the root folder. It differs from the live path when the folder was renamed since.
        /// </summary>
        public string Path { get; set; } = String.Empty;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FolderSnapshot()
        {
        }

        #endregion
    }
}
