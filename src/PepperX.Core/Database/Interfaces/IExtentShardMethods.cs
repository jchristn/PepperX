namespace PepperX.Core.Database.Interfaces
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// Rows that name the shards of extents, and the extents that no client wrote (archive/STORAGE_BACKEND_PLAN.md, "States of a shard row").
    /// </summary>
    public interface IExtentShardMethods
    {
        /// <summary>
        /// Take in shards that storage nodes hold and no row names. They replace older shards of the same index, and a whole older layout.
        /// </summary>
        /// <param name="shards">Shards of one extent and one layout.</param>
        /// <param name="system">The system extent they belong to, or null for an extent of a client.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when the database knows something newer, and nothing changed.</returns>
        Task<bool> AdoptAsync(IReadOnlyList<ExtentShard> shards, SystemExtent? system, CancellationToken token = default);

        /// <summary>
        /// Name shards before, or while, they are written. The commit does not wait for the disk: that of the write it belongs to does.
        /// </summary>
        /// <param name="shards">Shards, in state Pending.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task InsertPendingAsync(IReadOnlyList<ExtentShard> shards, CancellationToken token = default);

        /// <summary>
        /// Record what became of the shards of a write, before its extent is committed. The commit of the extent flushes it.
        /// </summary>
        /// <param name="confirmation">Extent, and its shards.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when a row was no longer Pending: the write was given up meanwhile and must fail.</returns>
        Task<bool> ConfirmAsync(ShardConfirmation confirmation, CancellationToken token = default);

        /// <summary>
        /// Read the rows of extents that readers may use or that are being written: all but those to be removed.
        /// </summary>
        /// <param name="extentIds">Extents.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="withDeleting">True to read those to be removed as well.</param>
        /// <returns>Rows, ordered by extent, index, and generation.</returns>
        Task<List<ExtentShard>> ReadAsync(IReadOnlyCollection<string> extentIds, CancellationToken token = default, bool withDeleting = false);

        /// <summary>
        /// Name a shard that is to take the place of another, with the next free generation.
        /// </summary>
        /// <param name="shard">Shard. Its generation is set.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when the extent is gone.</returns>
        Task<bool> InsertReplacementAsync(ExtentShard shard, CancellationToken token = default);

        /// <summary>
        /// Put new shards in the place of old ones, all or none. Waits for the disk.
        /// </summary>
        /// <param name="extentId">Extent.</param>
        /// <param name="swaps">New shards, and those that they replace.</param>
        /// <param name="supersedeOthers">Whether every other shard of the extent is superseded too, because the layout changed.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when a new row was no longer Pending, or an old one had changed. Nothing is changed then.</returns>
        Task<bool> SwapAsync(string extentId, IReadOnlyList<ShardSwap> swaps, bool supersedeOthers, CancellationToken token = default);

        /// <summary>
        /// Record that a shard is gone or damaged.
        /// </summary>
        /// <param name="extentId">Extent.</param>
        /// <param name="shardIndex">Index.</param>
        /// <param name="generation">Generation.</param>
        /// <param name="state">Missing or Corrupt.</param>
        /// <param name="error">What was found.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the row was Durable and has changed.</returns>
        Task<bool> MarkDamagedAsync(string extentId, int shardIndex, int generation, ShardStateEnum state, string? error, CancellationToken token = default);

        /// <summary>
        /// Give up all shards of extents.
        /// </summary>
        /// <param name="extentIds">Extents.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows changed.</returns>
        Task<int> ReleaseAsync(IReadOnlyCollection<string> extentIds, CancellationToken token = default);

        /// <summary>
        /// Give up shards that are still Pending.
        /// </summary>
        /// <param name="shards">Shards.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows changed.</returns>
        Task<int> ReleasePendingAsync(IReadOnlyList<ExtentShard> shards, CancellationToken token = default);

        /// <summary>
        /// Show that a long write or repair still goes on, so that the janitor leaves its rows alone.
        /// </summary>
        /// <param name="extentId">Extent.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task TouchAsync(string extentId, CancellationToken token = default);

        /// <summary>
        /// List the extents that have shards and that clients wrote, in the order of their identifiers.
        /// </summary>
        /// <param name="after">List those after this extent identifier. Null: from the start.</param>
        /// <param name="limit">The most to return.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Container and extent identifier, with a slash between them. The container is empty when no row says it.</returns>
        Task<List<string>> ListLocationsAsync(string? after, int limit, CancellationToken token = default);

        /// <summary>
        /// Read when the shards of an extent were first recorded.
        /// </summary>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Time in UTC, or null when it has none.</returns>
        Task<DateTime?> ReadCreatedUtcAsync(string extentId, CancellationToken token = default);

        /// <summary>
        /// Which object an extent belongs to.
        /// </summary>
        /// <param name="extentId">Extent.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Name of the container and key, or null when it belongs to no object.</returns>
        Task<KeyValuePair<string, string>?> ReadObjectNameAsync(string extentId, CancellationToken token = default);

        /// <summary>
        /// Say which policy the current shards of an extent follow, when the shards fit it as they are.
        /// </summary>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="policyId">Policy.</param>
        /// <param name="minWriteShards">Shards that a write of the policy needs.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task SetPolicyAsync(string extentId, string policyId, int minWriteShards, CancellationToken token = default);

        /// <summary>
        /// Take shards to remove. Other controllers leave them alone for a minute.
        /// </summary>
        /// <param name="limit">Most shards to take.</param>
        /// <param name="unreachable">Storage nodes that do not answer. Their shards wait.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Shards.</returns>
        Task<List<ExtentShard>> ClaimDeletesAsync(int limit, IReadOnlyCollection<string> unreachable, CancellationToken token = default);

        /// <summary>
        /// Drop the rows of shards that their storage nodes have removed.
        /// </summary>
        /// <param name="shards">Shards.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task FinishDeletesAsync(IReadOnlyList<ExtentShard> shards, CancellationToken token = default);

        /// <summary>
        /// Try to remove a shard again later, after 10 seconds at first and after an hour at most.
        /// </summary>
        /// <param name="shard">Shard.</param>
        /// <param name="error">Why it was not removed.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task FailDeleteAsync(ExtentShard shard, string error, CancellationToken token = default);

        /// <summary>
        /// Give up replaced shards that no reader can hold any more.
        /// </summary>
        /// <param name="age">Life of a read lease: a reader may have loaded the rows this long before the swap.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows changed.</returns>
        Task<int> ReleaseSupersededAsync(TimeSpan age, CancellationToken token = default);

        /// <summary>
        /// Give up shards and system extents that were named long ago and never confirmed. The shards of a first write go only with the
        /// intent row of their extent, so that such a write fails as a whole or not at all.
        /// </summary>
        /// <param name="age">Age from which they count as abandoned.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows changed.</returns>
        Task<int> ReleaseAbandonedAsync(TimeSpan age, CancellationToken token = default);

        /// <summary>
        /// Name a new system extent before it is written.
        /// </summary>
        /// <param name="extent">Extent. Its version is set.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task BeginSystemAsync(SystemExtent extent, CancellationToken token = default);

        /// <summary>
        /// Make a written system extent current, unless a newer one already is. Older ones with its name go. Waits for the disk.
        /// </summary>
        /// <param name="extent">Extent, with its size.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when it was given up meanwhile.</returns>
        Task<bool> CommitSystemAsync(SystemExtent extent, CancellationToken token = default);

        /// <summary>
        /// Read the current system extents of a kind.
        /// </summary>
        /// <param name="kind">Kind.</param>
        /// <param name="scope">Scope, or null for all.</param>
        /// <param name="name">Name, or null for all.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Extents, ordered by scope and name.</returns>
        Task<List<SystemExtent>> ReadSystemAsync(SystemExtentKindEnum kind, string? scope, string? name, CancellationToken token = default);

        /// <summary>
        /// Delete system extents, with their shards.
        /// </summary>
        /// <param name="kind">Kind.</param>
        /// <param name="scope">Scope.</param>
        /// <param name="name">Name, or null for all of the scope.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Extents deleted.</returns>
        Task<int> DeleteSystemAsync(SystemExtentKindEnum kind, string scope, string? name, CancellationToken token = default);

        /// <summary>
        /// Delete one system extent, with its shards.
        /// </summary>
        /// <param name="extentId">Extent.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when it existed.</returns>
        Task<bool> DeleteSystemAsync(string extentId, CancellationToken token = default);

        /// <summary>
        /// Remove the rows of extents and of their shards, and keep the files on the storage nodes. The comparison with the inventories then reports
        /// them as files without a row, and only an operator deletes those.
        /// </summary>
        /// <param name="extentIds">Extents.</param>
        /// <param name="isLive">True to remove the extents' own rows as well. False to leave extents alone that still have a row.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task ForgetAsync(IReadOnlyList<string> extentIds, bool isLive, CancellationToken token = default);
    }
}
