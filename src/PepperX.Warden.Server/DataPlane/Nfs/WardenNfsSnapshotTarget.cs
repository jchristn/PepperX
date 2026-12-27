namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using PepperX.Core.Models;

    /// <summary>
    /// A file or folder of a snapshot, and the live folder a caller reached it through.
    /// </summary>
    public sealed class WardenNfsSnapshotTarget
    {
        /// <summary>
        /// The live folder, for a caller allowed to read it and the container's snapshots.
        /// </summary>
        public WardenNfsTarget Live { get; }

        /// <summary>
        /// The snapshot, and where the live folder was in it.
        /// </summary>
        public FolderSnapshot Folder { get; }

        /// <summary>
        /// The file or folder.
        /// </summary>
        public SnapshotFile File { get; }

        /// <summary>
        /// Whether this is the live folder itself, as it was.
        /// </summary>
        public bool IsTop
        {
            get
            {
                return String.Equals(File.Path, Folder.Path, StringComparison.Ordinal);
            }
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="live">Live folder.</param>
        /// <param name="folder">Snapshot.</param>
        /// <param name="file">File or folder.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public WardenNfsSnapshotTarget(WardenNfsTarget live, FolderSnapshot folder, SnapshotFile file)
        {
            Live = live ?? throw new ArgumentNullException(nameof(live));
            Folder = folder ?? throw new ArgumentNullException(nameof(folder));
            File = file ?? throw new ArgumentNullException(nameof(file));
        }

        /// <summary>
        /// Another file or folder of the same snapshot.
        /// </summary>
        /// <param name="file">File or folder.</param>
        /// <returns>Target.</returns>
        public WardenNfsSnapshotTarget With(SnapshotFile file)
        {
            return new WardenNfsSnapshotTarget(Live, Folder, file);
        }
    }
}
