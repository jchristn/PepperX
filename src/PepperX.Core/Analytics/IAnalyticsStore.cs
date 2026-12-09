namespace PepperX.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;

    /// <summary>
    /// Storage of analytics rollups (M25.4): <see cref="MemoryAnalyticsStore"/> in Memory mode and
    /// <c>PostgresqlAnalyticsStore</c> in Durable mode. A write replaces the values of the buckets it carries
    /// (only the owning node writes rows with its node id); reads return every node's rows unless filtered, and
    /// the query service merges them.
    /// </summary>
    public interface IAnalyticsStore
    {
        /// <summary>
        /// Most bytes the store may hold (Memory mode), or null when unbounded by the store (Durable mode).
        /// </summary>
        long? MaxBytes { get; }

        /// <summary>
        /// Replace the rows of the given buckets: series detail rows plus cube rows built from them, container
        /// rows, dimension counts, and top keys (the top <paramref name="topKeysPerContainer"/> of each sketch).
        /// </summary>
        /// <param name="buckets">Buckets.</param>
        /// <param name="topKeysPerContainer">Keys kept per container and bucket.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task WriteBucketsAsync(IReadOnlyList<AnalyticsStoredBucket> buckets, int topKeysPerContainer, CancellationToken token);

        /// <summary>
        /// Replace gauge rows.
        /// </summary>
        /// <param name="samples">Rows.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task WriteSamplesAsync(IReadOnlyList<AnalyticsSampleRow> samples, CancellationToken token);

        /// <summary>
        /// Add slow requests.
        /// </summary>
        /// <param name="requests">Requests, with container ids resolved.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task WriteSlowRequestsAsync(IReadOnlyList<AnalyticsSlowRequest> requests, CancellationToken token);

        /// <summary>
        /// Read the buckets of a tier in a window.
        /// </summary>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Buckets, one per bucket start and node that has rows.</returns>
        Task<List<AnalyticsStoredBucket>> ReadBucketsAsync(AnalyticsBucketQuery query, CancellationToken token);

        /// <summary>
        /// Read gauge rows of a tier in a window.
        /// </summary>
        /// <param name="tier">Bucket width in minutes.</param>
        /// <param name="fromUtc">First bucket start, inclusive.</param>
        /// <param name="toUtc">Last bucket start, exclusive.</param>
        /// <param name="metrics">Gauges to read; null for all.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows.</returns>
        Task<List<AnalyticsSampleRow>> ReadSamplesAsync(int tier, DateTime fromUtc, DateTime toUtc, IReadOnlyCollection<AnalyticsGaugeEnum>? metrics, CancellationToken token);

        /// <summary>
        /// Read gauge rows of a tier in a window, keeping rows of per-container gauges
        /// (<see cref="AnalyticsContainerGauges"/>) only for the given containers. Rows of other gauges are not
        /// filtered.
        /// </summary>
        /// <param name="tier">Bucket width in minutes.</param>
        /// <param name="fromUtc">First bucket start, inclusive.</param>
        /// <param name="toUtc">Last bucket start, exclusive.</param>
        /// <param name="metrics">Gauges to read; null for all.</param>
        /// <param name="containerIds">Container ids whose per-container rows are kept; null for every container, empty for none.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows.</returns>
        Task<List<AnalyticsSampleRow>> ReadSamplesAsync(int tier, DateTime fromUtc, DateTime toUtc, IReadOnlyCollection<AnalyticsGaugeEnum>? metrics, IReadOnlyCollection<string>? containerIds, CancellationToken token);

        /// <summary>
        /// Read slow requests created in a window, newest first.
        /// </summary>
        /// <param name="fromUtc">Start, inclusive.</param>
        /// <param name="toUtc">End, exclusive.</param>
        /// <param name="limit">Most rows.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Requests.</returns>
        Task<List<AnalyticsSlowRequest>> ReadSlowRequestsAsync(DateTime fromUtc, DateTime toUtc, int limit, CancellationToken token);

        /// <summary>
        /// Read slow requests created in a window against the given containers, newest first.
        /// </summary>
        /// <param name="fromUtc">Start, inclusive.</param>
        /// <param name="toUtc">End, exclusive.</param>
        /// <param name="limit">Most rows.</param>
        /// <param name="containerIds">Container ids to keep; null for every request, empty for none.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Requests.</returns>
        Task<List<AnalyticsSlowRequest>> ReadSlowRequestsAsync(DateTime fromUtc, DateTime toUtc, int limit, IReadOnlyCollection<string>? containerIds, CancellationToken token);

        /// <summary>
        /// The newest 1-minute bucket each node has written.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Node id to bucket start.</returns>
        Task<Dictionary<string, DateTime>> ReadLastFlushAsync(CancellationToken token);

        /// <summary>
        /// The oldest bucket start held per tier, or no entry for an empty tier.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Tier to oldest bucket start.</returns>
        Task<Dictionary<int, DateTime>> ReadOldestBucketsAsync(CancellationToken token);

        /// <summary>
        /// Delete rows older than each tier's cutoff, and slow requests older than theirs.
        /// </summary>
        /// <param name="tierCutoffs">Tier to the oldest bucket start kept.</param>
        /// <param name="slowRequestCutoff">Oldest slow request kept.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows deleted.</returns>
        Task<long> PruneAsync(IReadOnlyDictionary<int, DateTime> tierCutoffs, DateTime slowRequestCutoff, CancellationToken token);

        /// <summary>
        /// Delete every analytics row (every node in Durable mode).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows deleted.</returns>
        Task<long> ResetAsync(CancellationToken token);

        /// <summary>
        /// Bytes the store holds: an estimate in Memory mode, the tables' size in Durable mode.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Bytes.</returns>
        Task<long> SizeBytesAsync(CancellationToken token);
    }
}
