namespace PepperX.Core.DataTypes.TimeSeries
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The keys of one container as the reference operations (<see cref="TimeSeriesOperations"/>) see them. The
    /// engine implements it per command, inside its lock (Memory) or transaction (Durable): it opens and creates
    /// series, persists the metadata, labels, and rules the operations changed, keeps the label index and the
    /// accounting current, and publishes keyspace events.
    /// </summary>
    public interface ITimeSeriesKeyspace
    {
        /// <summary>
        /// Current time in Unix milliseconds (for <c>*</c> timestamps).
        /// </summary>
        /// <returns>Milliseconds.</returns>
        long NowUnixMs();

        /// <summary>
        /// Open a key (Redis <c>GetSeries</c>). An expired key is missing.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Handle; check <see cref="TimeSeriesHandle.Status"/>.</returns>
        Task<TimeSeriesHandle> OpenAsync(string key, CancellationToken token = default);

        /// <summary>
        /// Create a series on a missing key and index its labels.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="meta">Metadata (no samples yet).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Handle of the new series.</returns>
        Task<TimeSeriesHandle> CreateAsync(string key, TimeSeriesMeta meta, CancellationToken token = default);

        /// <summary>
        /// Persist a series the operations changed: metadata, rules (with their bucket state), the source key, and,
        /// when <paramref name="labelsChanged"/>, the labels and their index entries. Accounting is recomputed here.
        /// Memory mode may treat this as a no-op beyond accounting and the index.
        /// </summary>
        /// <param name="handle">Handle.</param>
        /// <param name="labelsChanged">Whether the labels were replaced.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task SaveAsync(TimeSeriesHandle handle, bool labelsChanged, CancellationToken token = default);

        /// <summary>
        /// Keys of labeled series matching every filter, sorted (Redis <c>QueryIndex</c>). Callers have validated
        /// the filters with <see cref="LabelFilter.TryParseList"/>.
        /// </summary>
        /// <param name="filters">Filters.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Keys.</returns>
        Task<IReadOnlyList<string>> QueryIndexAsync(IReadOnlyList<LabelFilter> filters, CancellationToken token = default);

        /// <summary>
        /// Keys of every labeled series, sorted.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Keys.</returns>
        Task<IReadOnlyList<string>> IndexedKeysAsync(CancellationToken token = default);

        /// <summary>
        /// Publish a keyspace event (module class, <c>d</c> flag in Redis terms), for example <c>ts.add</c>.
        /// </summary>
        /// <param name="eventName">Event name.</param>
        /// <param name="key">Key.</param>
        void Notify(string eventName, string key);
    }
}
