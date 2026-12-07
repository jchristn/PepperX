namespace PepperX.Core.Database.Interfaces
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// Whole-value access to structured values (hashes, lists, sets, sorted sets, streams) for the services that
    /// persist them outside the database: the snapshot writer (D7), rehydration, and the janitor. Command-level
    /// member access belongs to the data-type engine. A driver that does not persist structured values
    /// (Memory mode) does not provide this interface.
    /// </summary>
    public interface IStructuredValueMethods
    {
        /// <summary>
        /// Read a live structured value and every one of its members in one consistent (repeatable-read)
        /// transaction.
        /// </summary>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The value as of one instant, or null when the extent is not an active structured value.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="extentId"/> is null or empty.</exception>
        Task<StructuredValueSnapshot?> ReadSnapshotAsync(string extentId, CancellationToken token = default);

        /// <summary>
        /// Record that a snapshot of the value at <paramref name="version"/> was written to
        /// <paramref name="storageLocation"/>. Applies only when the value is still active at that version, so a
        /// snapshot overtaken by a change leaves the value stale for the next pass.
        /// </summary>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="version">Version the snapshot was read at.</param>
        /// <param name="storageLocation">Driver-relative location of the snapshot file.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when recorded; false when the value changed, was replaced, or was deleted meanwhile.</returns>
        Task<bool> MarkSnapshotWrittenAsync(string extentId, long version, string storageLocation, CancellationToken token = default);

        /// <summary>
        /// Forget a value's snapshot time so the snapshot writer rewrites it (for example after its file was
        /// lost).
        /// </summary>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when a row was updated.</returns>
        Task<bool> MarkSnapshotStaleAsync(string extentId, CancellationToken token = default);

        /// <summary>
        /// List active structured values whose snapshot is missing or older than their last change, oldest
        /// change first.
        /// </summary>
        /// <param name="unchangedFor">Only values whose last change is at least this old (lets the node that made
        /// a recent change write its own snapshot first). Zero lists every stale value.</param>
        /// <param name="limit">Maximum number of values.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Stale values (rows only, without labels and tags).</returns>
        Task<IReadOnlyList<Extent>> ListStaleSnapshotsAsync(TimeSpan unchangedFor, int limit, CancellationToken token = default);

        /// <summary>
        /// Count active structured values whose snapshot is missing or older than their last change.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Count.</returns>
        Task<long> CountStaleSnapshotsAsync(CancellationToken token = default);

        /// <summary>
        /// Count live keys by value type, cluster-wide (statistics and <c>pepperx.keyspace.keys</c>, M13-03). The
        /// default implementation reports nothing.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Value type to key count; types without keys are absent.</returns>
        Task<Dictionary<ValueTypeEnum, long>> CountKeysByTypeAsync(CancellationToken token = default)
        {
            return Task.FromResult(new Dictionary<ValueTypeEnum, long>());
        }

        /// <summary>
        /// Count search indexes in every container, cluster-wide (<c>pepperx.search.indexes</c>). The default
        /// implementation reports none.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Index count.</returns>
        Task<long> CountSearchIndexesAsync(CancellationToken token = default)
        {
            return Task.FromResult(0L);
        }

        /// <summary>
        /// Try to become the only writer of a value's snapshot, cluster-wide. The returned handle holds the
        /// claim until disposed.
        /// </summary>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A handle, or null when another writer holds the claim.</returns>
        Task<IAsyncDisposable?> TryClaimSnapshotAsync(string extentId, CancellationToken token = default);

        /// <summary>
        /// Recreate a structured value from a snapshot (rehydration): insert its extents row as active, insert
        /// every member, set its counters, and adjust the container counters, in one transaction. Hash fields
        /// whose expiry has passed are not restored.
        /// </summary>
        /// <param name="extent">The extents row to create (id, container, key, labels, tags, value type, and
        /// times as recorded in the snapshot header).</param>
        /// <param name="value">Every member of the value.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The created extent, with <see cref="Extent.MemberCount"/>, <see cref="Extent.MemberBytes"/>,
        /// and <see cref="Extent.SnapshotUtc"/> set.</returns>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        /// <exception cref="ArgumentException">The value's type does not match the extent's.</exception>
        Task<Extent> RestoreAsync(Extent extent, ValueEnvelope value, CancellationToken token = default);
    }
}
