namespace PepperX.Core.Database.Interfaces
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;

    /// <summary>
    /// Reads of a snapshot as a tree of folders and files (archive/FILE_PROTOCOLS_PLAN.md FP25): current entries only, in key order.
    /// </summary>
    public interface ISnapshotTreeMethods
    {
        /// <summary>
        /// Current entries in key order, expired ones included, starting at a key.
        /// </summary>
        /// <param name="snapshotId">Snapshot.</param>
        /// <param name="prefix">Only keys with this prefix, or null.</param>
        /// <param name="fromKey">First key that may be returned, or null for the first of the prefix.</param>
        /// <param name="limit">Batch size.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Records.</returns>
        Task<List<BackupObjectRecord>> ReadCurrentFromAsync(string snapshotId, string? prefix, string? fromKey, int limit, CancellationToken token = default);

        /// <summary>
        /// The current entries whose key's hash (the first 16 bytes of its SHA-256) is in a range, at most two: more than one means
        /// that the range does not tell entries apart.
        /// </summary>
        /// <param name="snapshotId">Snapshot.</param>
        /// <param name="low">Lowest hash, 16 bytes.</param>
        /// <param name="high">Highest hash, 16 bytes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Records.</returns>
        Task<List<BackupObjectRecord>> ReadCurrentByHashAsync(string snapshotId, byte[] low, byte[] high, CancellationToken token = default);

        /// <summary>
        /// The ready snapshots of a container that hold a folder, by its object ID, with the path it had in each, newest first.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="objectId">Object ID of the live folder.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Folders.</returns>
        Task<List<SnapshotFolder>> ReadFoldersAsync(string containerId, long objectId, CancellationToken token = default);

        /// <summary>
        /// The attributes the container's root folder had when a snapshot was taken, or null when none were set.
        /// </summary>
        /// <param name="snapshotId">Snapshot.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Attributes or null.</returns>
        Task<FsRootAttributes?> ReadRootFolderAsync(string snapshotId, CancellationToken token = default);
    }
}
