namespace PepperX.Core.DataTypes.TimeSeries
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The samples of one time series, as the reference operations (<see cref="TimeSeriesOperations"/>) use them.
    /// Memory mode implements it with chunks (<see cref="TimeSeriesMemoryStore"/>); Durable mode with
    /// <c>ts_samples</c> rows (<c>extent_id, ts, value</c>, primary key <c>(extent_id, ts)</c>). Every method runs
    /// inside the engine's lock or transaction for the key; the store never touches <see cref="TimeSeriesMeta"/>,
    /// which the operations keep current and the engine persists.
    /// </summary>
    public interface ITimeSeriesSampleStore
    {
        /// <summary>
        /// Append a sample newer than every stored sample (Redis <c>SeriesAddSample</c>). The store may drop
        /// samples older than <see cref="TimeSeriesMeta.RetentionStart"/> while doing so (Memory drops whole chunks
        /// when it opens a new one, as Redis does; Durable may delete rows) and returns how many it dropped.
        /// </summary>
        /// <param name="meta">Series metadata before the append (chunk size, encoding, retention, last timestamp).</param>
        /// <param name="sample">Sample.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Samples dropped by retention.</returns>
        Task<long> AppendAsync(TimeSeriesMeta meta, TimeSeriesSample sample, CancellationToken token = default);

        /// <summary>
        /// Write a sample at or before the newest timestamp under a duplicate policy (Redis
        /// <c>SeriesUpsertSample</c> without the compaction part), resolving an existing sample with
        /// <see cref="TimeSeriesDuplicateResolver"/>.
        /// </summary>
        /// <param name="meta">Series metadata.</param>
        /// <param name="sample">Sample.</param>
        /// <param name="policy">Duplicate policy.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Outcome.</returns>
        Task<TimeSeriesUpsertResult> UpsertAsync(TimeSeriesMeta meta, TimeSeriesSample sample, TimeSeriesDuplicatePolicyEnum policy, CancellationToken token = default);

        /// <summary>
        /// Delete the samples in an inclusive timestamp range.
        /// </summary>
        /// <param name="meta">Series metadata.</param>
        /// <param name="from">First timestamp.</param>
        /// <param name="to">Last timestamp.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Samples deleted.</returns>
        Task<long> DeleteRangeAsync(TimeSeriesMeta meta, long from, long to, CancellationToken token = default);

        /// <summary>
        /// Samples in an inclusive timestamp range, oldest first or newest first.
        /// </summary>
        /// <param name="from">First timestamp.</param>
        /// <param name="to">Last timestamp.</param>
        /// <param name="reverse">Newest first.</param>
        /// <param name="limit">Maximum samples, or 0 for all.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Samples.</returns>
        Task<IReadOnlyList<TimeSeriesSample>> RangeAsync(long from, long to, bool reverse, int limit, CancellationToken token = default);

        /// <summary>
        /// Number of samples in an inclusive timestamp range.
        /// </summary>
        /// <param name="from">First timestamp.</param>
        /// <param name="to">Last timestamp.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Count.</returns>
        Task<long> CountAsync(long from, long to, CancellationToken token = default);

        /// <summary>
        /// The chunks as <c>TS.INFO</c> reports them (<c>chunkCount</c> and the <c>DEBUG</c> list). Durable, which has
        /// no chunks, describes the rows as the chunks Memory mode would hold.
        /// </summary>
        /// <param name="meta">Series metadata.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Chunks in timestamp order.</returns>
        Task<IReadOnlyList<TimeSeriesChunkInfo>> GetChunksAsync(TimeSeriesMeta meta, CancellationToken token = default);
    }
}
