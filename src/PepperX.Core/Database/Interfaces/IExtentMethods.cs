namespace PepperX.Core.Database.Interfaces
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// Data access for extents. Implementations maintain container counters transactionally: creation
    /// increments them, tombstoning decrements them, replacement adjusts the byte delta, and purging (pure
    /// cleanup) does not change them.
    /// </summary>
    public interface IExtentMethods
    {
        /// <summary>
        /// Create an extent together with its labels and tags, and increment the container counters, in a
        /// single transaction. Fails if a live extent already exists for the same container and key; an
        /// expired-but-unswept extent under the key is tombstoned in the same transaction instead.
        /// </summary>
        /// <param name="extent">Extent to create, with labels and tags populated.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The created extent.</returns>
        Task<Extent> CreateAsync(Extent extent, CancellationToken token = default);

        /// <summary>
        /// Read the live extent for a container and key, with labels and tags hydrated. An active extent whose
        /// expiry has passed (by the database clock) is not live and is not returned.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Object key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The active extent, or null if none.</returns>
        Task<Extent?> ReadActiveAsync(string containerId, string key, CancellationToken token = default);

        /// <summary>
        /// Read an extent by identifier, with labels and tags hydrated, regardless of state.
        /// </summary>
        /// <param name="id">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The extent, or null if not found.</returns>
        Task<Extent?> ReadByIdAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Determine whether a live (active, unexpired) extent exists for a container and key.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Object key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if an active extent exists.</returns>
        Task<bool> ExistsActiveAsync(string containerId, string key, CancellationToken token = default);

        /// <summary>
        /// Transition the active extent for a container and key to the Deleting state and decrement container
        /// counters, in a single transaction.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Object key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The tombstoned extent, or null if there was no active extent.</returns>
        Task<Extent?> MarkDeletingAsync(string containerId, string key, CancellationToken token = default);

        /// <summary>
        /// Transition the active extent for a container and key to the Deleting state and decrement container
        /// counters, in a single transaction. With <paramref name="liveOnly"/>, an expired-but-unswept extent is
        /// left for the sweeper and the call returns null, so a client delete of an expired key reports that
        /// the key did not exist.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Object key.</param>
        /// <param name="liveOnly">When true, only an unexpired extent is tombstoned.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The tombstoned extent, or null if there was none.</returns>
        Task<Extent?> MarkDeletingAsync(string containerId, string key, bool liveOnly, CancellationToken token = default);

        /// <summary>
        /// Create a new active extent, tombstone any existing active extent for the same container and key,
        /// and adjust the container byte counter, in a single transaction (atomic replace).
        /// </summary>
        /// <param name="newExtent">New extent, with labels and tags populated.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The identifier of the tombstoned prior extent, or null if there was none.</returns>
        Task<string?> ReplaceAsync(Extent newExtent, CancellationToken token = default);

        /// <summary>
        /// Physically remove an extent row and its labels, tags, and leases. Container counters are not
        /// changed (they were already adjusted at tombstone time).
        /// </summary>
        /// <param name="id">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task PurgeAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Enumerate active extents, optionally within one container, with label/tag/prefix/suffix/date
        /// filters, ordering, and pagination.
        /// </summary>
        /// <param name="containerId">Container identifier to scope to, or null for cross-container.</param>
        /// <param name="query">Enumeration query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page of extents with labels and tags hydrated.</returns>
        Task<EnumerationResult<Extent>> EnumerateAsync(string? containerId, EnumerationQuery query, CancellationToken token = default);

        /// <summary>
        /// Enumerate active extents, optionally including those whose expiry has passed but which the sweeper
        /// has not yet reclaimed. Internal maintenance (container deletion, rehydration) uses
        /// <paramref name="includeExpired"/> so it sees every row that still holds storage.
        /// </summary>
        /// <param name="containerId">Container identifier to scope to, or null for cross-container.</param>
        /// <param name="query">Enumeration query.</param>
        /// <param name="includeExpired">When true, expired-but-unswept extents are included.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page of extents with labels and tags hydrated.</returns>
        Task<EnumerationResult<Extent>> EnumerateAsync(string? containerId, EnumerationQuery query, bool includeExpired, CancellationToken token = default);

        /// <summary>
        /// Set, change, or clear the expiry of the live extent for a container and key, in place (the extent
        /// itself is immutable and is not rewritten). Serialized with overwrites of the same key cluster-wide.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Object key.</param>
        /// <param name="expiresUtc">New absolute UTC expiry, or null to clear it. A value at or before now
        /// expires the object immediately.</param>
        /// <param name="condition">Condition under which the change applies.</param>
        /// <param name="beforeCommit">Optional callback run inside the transaction after the row is updated and
        /// before commit (used to persist the expiry sidecar). If it throws, the change is rolled back.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Whether a live extent was found and whether the change was applied.</returns>
        Task<ExpiryUpdateResult> UpdateExpiryAsync(string containerId, string key, DateTime? expiresUtc, ExpiryConditionEnum condition, Func<Extent, DateTime?, CancellationToken, Task>? beforeCommit, CancellationToken token = default);

        /// <summary>
        /// Claim up to <paramref name="limit"/> expired active extents for reclamation: move them to the
        /// Deleting state and release their container counters, atomically. Safe to call from several nodes at
        /// once; no extent is claimed twice.
        /// </summary>
        /// <param name="limit">Maximum extents to claim.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The claimed extents (labels and tags not hydrated).</returns>
        Task<IReadOnlyList<Extent>> ClaimExpiredAsync(int limit, CancellationToken token = default);

        /// <summary>
        /// Count active extents whose expiry has passed but which have not yet been reclaimed.
        /// </summary>
        /// <param name="containerId">Container identifier, or null for all containers.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Count of expired-but-unswept extents.</returns>
        Task<long> CountExpiredAsync(string? containerId, CancellationToken token = default);

        /// <summary>
        /// List extents currently in the Deleting state (for the janitor to finish).
        /// </summary>
        /// <param name="limit">Maximum rows to return.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Extents in the Deleting state.</returns>
        Task<IReadOnlyList<Extent>> ListDeletingAsync(int limit, CancellationToken token = default);

        /// <summary>
        /// Count live (active, unexpired) extents, optionally within one container.
        /// </summary>
        /// <param name="containerId">Container identifier, or null for all containers.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Count of active extents.</returns>
        Task<long> CountActiveAsync(string? containerId, CancellationToken token = default);

        /// <summary>
        /// Record an intent row (state <see cref="ExtentStateEnum.Pending"/>) before an extent file is written, so
        /// no file ever exists without a row naming it (D37). The row carries the extent id, container, key, and
        /// the file's location. A caller that gets true sets <see cref="Extent.State"/> to Pending on the extent it
        /// later creates or replaces with, and the committing transaction consumes the intent. Drivers that keep
        /// no extent files (Memory mode) return false. Added in v0.2.0 with a default implementation.
        /// </summary>
        /// <param name="pending">The intent: id, container, key, storage location, value type, version, and source extent id.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when an intent row was recorded.</returns>
        Task<bool> RecordPendingAsync(Extent pending, CancellationToken token = default)
        {
            return Task.FromResult(false);
        }

        /// <summary>
        /// Drop the intent row of a write whose file has already been removed (a failed or abandoned write). Added
        /// in v0.2.0 with a default implementation.
        /// </summary>
        /// <param name="id">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task DiscardPendingAsync(string id, CancellationToken token = default)
        {
            return Task.CompletedTask;
        }

        /// <summary>
        /// Of the given extent identifiers, return those that have a row in any state. Used by the janitor to
        /// find orphan extent files. The default reads each id; drivers may override it with one query.
        /// </summary>
        /// <param name="ids">Extent identifiers.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The identifiers that exist.</returns>
        async Task<HashSet<string>> ReadExistingIdsAsync(IReadOnlyCollection<string> ids, CancellationToken token = default)
        {
            if (ids == null) throw new ArgumentNullException(nameof(ids));
            HashSet<string> found = new HashSet<string>(StringComparer.Ordinal);
            foreach (string id in ids)
            {
                if (String.IsNullOrEmpty(id)) continue;
                if (await ReadByIdAsync(id, token).ConfigureAwait(false) != null) found.Add(id);
            }
            return found;
        }
    }
}
