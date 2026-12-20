namespace PepperX.Core.Database.Interfaces
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Models;
    using PepperX.StorageNode.Core.Models;

    /// <summary>
    /// Compares what storage nodes have with what the rows say, and sums up how well the data is protected.
    /// </summary>
    public interface IStorageAuditMethods
    {
        /// <summary>
        /// Become the one controller that plans the background work.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The leadership, or null when another controller has it.</returns>
        Task<IStorageLeadership?> TryLeadAsync(CancellationToken token = default);

        /// <summary>
        /// Find the files that no row of their storage node names.
        /// </summary>
        /// <param name="storageNodeId">Storage node.</param>
        /// <param name="files">Files that it has.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Those without a row.</returns>
        Task<List<ShardInventoryEntry>> FindUnknownAsync(string storageNodeId, IReadOnlyList<ShardInventoryEntry> files, CancellationToken token = default);

        /// <summary>
        /// List the durable shards that a storage node should have, in a range of extents ordered by bytes.
        /// </summary>
        /// <param name="storageNodeId">Storage node.</param>
        /// <param name="from">First extent. Null: from the start.</param>
        /// <param name="to">Last extent. Null: to the end.</param>
        /// <param name="unchangedSince">Only rows that did not change after this time.</param>
        /// <param name="limit">Most results.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Shards, ordered by extent, index, and generation.</returns>
        Task<List<ExtentShard>> ListExpectedAsync(string storageNodeId, string? from, string? to, DateTime unchangedSince, int limit, CancellationToken token = default);

        /// <summary>
        /// Write down files without a row.
        /// </summary>
        /// <param name="storageNodeId">Storage node.</param>
        /// <param name="files">Files.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task SaveOrphansAsync(string storageNodeId, IReadOnlyList<ShardInventoryEntry> files, CancellationToken token = default);

        /// <summary>
        /// Say that the inventory of a storage node was compared. Files that were not found again are forgotten.
        /// </summary>
        /// <param name="storageNodeId">Storage node.</param>
        /// <param name="bootId">What its boot identifier was.</param>
        /// <param name="startedUtc">When the comparison began.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task FinishComparisonAsync(string storageNodeId, string bootId, DateTime startedUtc, CancellationToken token = default);

        /// <summary>
        /// Read the time of the database.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Time in UTC.</returns>
        Task<DateTime> ReadTimeAsync(CancellationToken token = default);

        /// <summary>
        /// List files without a row.
        /// </summary>
        /// <param name="query">Filters and page.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page.</returns>
        Task<EnumerationResult<OrphanShard>> EnumerateOrphansAsync(OrphanShardQuery query, CancellationToken token = default);

        /// <summary>
        /// List what cannot be read, with the objects that it belongs to.
        /// </summary>
        /// <param name="query">Filters and page.</param>
        /// <param name="unreadableVolumeIds">Volumes that cannot be read now.</param>
        /// <param name="retiredVolumeIds">Volumes that do not return.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page.</returns>
        Task<EnumerationResult<UnreadableObject>> EnumerateUnreadableAsync(UnreadableObjectQuery query, IReadOnlyCollection<string> unreadableVolumeIds, IReadOnlyCollection<string> retiredVolumeIds, CancellationToken token = default);

        /// <summary>
        /// Count files without a row.
        /// </summary>
        /// <param name="storageNodeId">Storage node. Null: all.</param>
        /// <param name="olderThanUtc">Only files last written before this time. Null: all.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Totals.</returns>
        Task<OrphanShardTotals> CountOrphansAsync(string? storageNodeId, DateTime? olderThanUtc, CancellationToken token = default);

        /// <summary>
        /// Forget a file without a row, because it is deleted or turned out to have one.
        /// </summary>
        /// <param name="orphan">File.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task ForgetOrphanAsync(OrphanShard orphan, CancellationToken token = default);

        /// <summary>
        /// Count extents by how well they are protected. It reads every row, so callers keep the answer for a while.
        /// </summary>
        /// <param name="unreadableVolumeIds">Volumes that cannot be read now.</param>
        /// <param name="retiredVolumeIds">Those of them that were given up for good.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Counts.</returns>
        Task<StorageHealthExtents> CountExtentsAsync(IReadOnlyCollection<string> unreadableVolumeIds, IReadOnlyCollection<string> retiredVolumeIds, CancellationToken token = default);

        /// <summary>
        /// Count what is stored under each policy, and what should follow it and does not yet.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Counts by policy identifier.</returns>
        Task<Dictionary<string, ProtectionCount>> CountProtectionAsync(CancellationToken token = default);

        /// <summary>
        /// Count the extents of one container, and those that do not follow its policy yet.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Counts.</returns>
        Task<ProtectionCount> CountProtectionAsync(string containerId, CancellationToken token = default);

        /// <summary>
        /// Count what would be lost if volumes were given up.
        /// </summary>
        /// <param name="volumeIds">Volumes to give up.</param>
        /// <param name="unreadableVolumeIds">Other volumes that cannot be read now.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Loss.</returns>
        Task<StorageLoss> CountLossAsync(IReadOnlyCollection<string> volumeIds, IReadOnlyCollection<string> unreadableVolumeIds, CancellationToken token = default);

        /// <summary>
        /// Sum up the open repair work.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Jobs, extents, and bytes that are left, and why the last one failed.</returns>
        Task<StorageHealthRepair> ReadRepairAsync(CancellationToken token = default);
    }
}
