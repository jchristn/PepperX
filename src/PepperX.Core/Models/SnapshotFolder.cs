namespace PepperX.Core.Models
{
    using System;

    /// <summary>
    /// A live folder in a snapshot: the snapshot and the path the folder had in it.
    /// </summary>
    public sealed class SnapshotFolder
    {
        #region Public-Members

        /// <summary>
        /// The snapshot.
        /// </summary>
        public Snapshot Snapshot { get; }

        /// <summary>
        /// Path of the folder in the snapshot, without a trailing slash; empty for the container's root.
        /// </summary>
        public string Path { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="snapshot">Snapshot.</param>
        /// <param name="path">Path in the snapshot.</param>
        public SnapshotFolder(Snapshot snapshot, string path)
        {
            Snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
            Path = path ?? throw new ArgumentNullException(nameof(path));
        }

        #endregion
    }
}
