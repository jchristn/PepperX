namespace PepperX.Core.DataTypes.TimeSeries
{
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Time series commands (RedisTimeSeries <c>TS.*</c>, M11C). Engines implement every method by wrapping the
    /// reference logic in <see cref="TimeSeriesOperations"/> and <see cref="TimeSeriesMultiOperations"/> with an
    /// <see cref="ITimeSeriesKeyspace"/> over their storage (Memory: <see cref="TimeSeriesMemoryStore"/> chunks and a
    /// per-container <see cref="TimeSeriesLabelIndex"/>; Durable: <c>ts_samples</c>, <c>ts_meta</c>, <c>ts_labels</c>,
    /// <c>ts_rules</c>). Multi-series commands read the whole container (label index), so engines run them
    /// container-wide. Errors are <see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text.
    /// </summary>
    public interface ITimeSeriesEngine
    {
        /// <summary>
        /// Create a series.
        /// <para>Redis: <c>TS.CREATE</c>.</para>
        /// <para>Complexity: O(1) in both modes, plus O(L) for L labels.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>ERR TSDB: key already exists</c>.</description></item>
        /// <item><description>The option errors of <see cref="TimeSeriesCommandParser"/>.</description></item>
        /// <item><description><c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> (Memory mode).</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<OkResult> TimeSeriesCreateAsync(DataTypeContext context, TimeSeriesCreateRequest request, CancellationToken token = default);

        /// <summary>
        /// Change the options given; <c>LABELS</c> replaces every label and re-indexes the series.
        /// <para>Redis: <c>TS.ALTER</c>.</para>
        /// <para>Complexity: O(L) for L labels.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>ERR TSDB: the key does not exist</c> when the key is missing.</description></item>
        /// <item><description><c>ERR WRONGTYPE Operation against a key holding the wrong kind of value</c> when the key holds another type.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<OkResult> TimeSeriesAlterAsync(DataTypeContext context, TimeSeriesCreateRequest request, CancellationToken token = default);

        /// <summary>
        /// Add or upsert a sample, creating the series when missing, and feed its compaction rules.
        /// <para>Redis: <c>TS.ADD</c>.</para>
        /// <para>Complexity: Memory O(1) appending, O(C) upserting into a chunk of C samples; Durable O(log N). Plus one destination write per rule closing a bucket.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>ERR TSDB: the key is not a TSDB key</c> when the key holds another type.</description></item>
        /// <item><description><c>ERR TSDB: Timestamp is older than retention</c>.</description></item>
        /// <item><description><c>ERR TSDB: Error at upsert, update is not supported when DUPLICATE_POLICY is set to BLOCK mode, or either current or new value is NaN and DUPLICATE_POLICY is MAX/MIN/SUM</c>.</description></item>
        /// <item><description><c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> (Memory mode).</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<TimeSeriesTimestampResult> TimeSeriesAddAsync(DataTypeContext context, TimeSeriesAddRequest request, CancellationToken token = default);

        /// <summary>
        /// Add samples to existing series; each entry replies its timestamp or its own error.
        /// <para>Redis: <c>TS.MADD</c>.</para>
        /// <para>Complexity: O(N) entries, each as <c>TS.ADD</c>.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description>Per entry: <c>ERR TSDB: the key is not a TSDB key</c> for a missing key or another type, and the <c>TS.ADD</c> write errors.</description></item>
        /// <item><description><c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> (Memory mode).</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<TimeSeriesMAddResult> TimeSeriesMAddAsync(DataTypeContext context, TimeSeriesMAddRequest request, CancellationToken token = default);

        /// <summary>
        /// Add the last value plus (or minus, for <c>TS.DECRBY</c>) a delta at a timestamp not older than the last one, creating the series when missing.
        /// <para>Redis: <c>TS.INCRBY</c>, <c>TS.DECRBY</c>.</para>
        /// <para>Complexity: As <c>TS.ADD</c>.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>ERR WRONGTYPE Operation against a key holding the wrong kind of value</c> when the key holds another type.</description></item>
        /// <item><description><c>TSDB: timestamp must be equal to or higher than the maximum existing timestamp</c>.</description></item>
        /// <item><description><c>ERR TSDB: cannot increment/decrement NaN value</c>.</description></item>
        /// <item><description><c>OOM command not allowed when used memory &gt; 'maxmemory'.</c> (Memory mode).</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<TimeSeriesTimestampResult> TimeSeriesIncrByAsync(DataTypeContext context, TimeSeriesIncrByRequest request, CancellationToken token = default);

        /// <summary>
        /// Delete the samples in a range and repair the compactions fed by them.
        /// <para>Redis: <c>TS.DEL</c>.</para>
        /// <para>Complexity: O(N) deleted samples, plus the affected compaction buckets.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>ERR TSDB: the key does not exist</c> when the key is missing.</description></item>
        /// <item><description><c>ERR WRONGTYPE Operation against a key holding the wrong kind of value</c> when the key holds another type.</description></item>
        /// <item><description><c>ERR TSDB: When a series has compactions, deleting samples or compaction buckets beyond the series retention period is not possible</c>.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<CountResult> TimeSeriesDeleteAsync(DataTypeContext context, TimeSeriesDeleteRequest request, CancellationToken token = default);

        /// <summary>
        /// The last sample, or the open compaction bucket with <c>LATEST</c>.
        /// <para>Redis: <c>TS.GET</c>.</para>
        /// <para>Complexity: O(1).</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>ERR TSDB: the key does not exist</c> when the key is missing.</description></item>
        /// <item><description><c>ERR WRONGTYPE Operation against a key holding the wrong kind of value</c> when the key holds another type.</description></item>
        /// <item><description><c>ERR TSDB: wrong 3rd argument</c>.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<TimeSeriesGetResult> TimeSeriesGetAsync(DataTypeContext context, TimeSeriesGetRequest request, CancellationToken token = default);

        /// <summary>
        /// Series information (and the chunk list with <c>DEBUG</c>).
        /// <para>Redis: <c>TS.INFO</c>.</para>
        /// <para>Complexity: O(C) chunks.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>ERR TSDB: the key does not exist</c> when the key is missing.</description></item>
        /// <item><description><c>ERR WRONGTYPE Operation against a key holding the wrong kind of value</c> when the key holds another type.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<TimeSeriesInfoResult> TimeSeriesInfoAsync(DataTypeContext context, TimeSeriesInfoRequest request, CancellationToken token = default);

        /// <summary>
        /// Samples or aggregated buckets in a range, oldest first or newest first.
        /// <para>Redis: <c>TS.RANGE</c>, <c>TS.REVRANGE</c>.</para>
        /// <para>Complexity: O(N) samples in the range.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>ERR TSDB: the key does not exist</c> when the key is missing.</description></item>
        /// <item><description><c>ERR WRONGTYPE Operation against a key holding the wrong kind of value</c> when the key holds another type.</description></item>
        /// <item><description>The range argument errors of <see cref="TimeSeriesCommandParser"/> (raised after the key check).</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<TimeSeriesRangeResult> TimeSeriesRangeAsync(DataTypeContext context, TimeSeriesRangeRequest request, CancellationToken token = default);

        /// <summary>
        /// Range queries over every series matching the filters, optionally grouped by a label and reduced.
        /// <para>Redis: <c>TS.MRANGE</c>, <c>TS.MREVRANGE</c>.</para>
        /// <para>Complexity: O(S + N) for S matching series and N samples.</para>
        /// <para>Errors: none past parsing (filters are validated by the parser).</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<TimeSeriesMultiResult> TimeSeriesMultiRangeAsync(DataTypeContext context, TimeSeriesMultiRangeRequest request, CancellationToken token = default);

        /// <summary>
        /// The last sample of every series matching the filters.
        /// <para>Redis: <c>TS.MGET</c>.</para>
        /// <para>Complexity: O(S) matching series.</para>
        /// <para>Errors: none past parsing (filters are validated by the parser).</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<TimeSeriesMultiResult> TimeSeriesMGetAsync(DataTypeContext context, TimeSeriesMGetRequest request, CancellationToken token = default);

        /// <summary>
        /// Keys of the series matching the filters.
        /// <para>Redis: <c>TS.QUERYINDEX</c>.</para>
        /// <para>Complexity: O(S) matching series.</para>
        /// <para>Errors: none past parsing (filters are validated by the parser).</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<TimeSeriesKeysResult> TimeSeriesQueryIndexAsync(DataTypeContext context, TimeSeriesQueryIndexRequest request, CancellationToken token = default);

        /// <summary>
        /// Label names, or the values of one label, over the series matching the filters (all labeled series without <c>FILTER</c>).
        /// <para>Redis: <c>TS.QUERYLABELS</c>.</para>
        /// <para>Complexity: O(S) series.</para>
        /// <para>Errors: none past parsing (filters are validated by the parser).</para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<TimeSeriesKeysResult> TimeSeriesQueryLabelsAsync(DataTypeContext context, TimeSeriesQueryLabelsRequest request, CancellationToken token = default);

        /// <summary>
        /// Range queries over the given keys merged by timestamp.
        /// <para>Redis: <c>TS.NRANGE</c>, <c>TS.NREVRANGE</c>.</para>
        /// <para>Complexity: O(N) samples over the keys.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>ERR TSDB: the key does not exist</c> when the key is missing.</description></item>
        /// <item><description><c>ERR WRONGTYPE Operation against a key holding the wrong kind of value</c> when the key holds another type.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<TimeSeriesRangeResult> TimeSeriesNRangeAsync(DataTypeContext context, TimeSeriesNRangeRequest request, CancellationToken token = default);

        /// <summary>
        /// Samples from a cursor on; with <c>BLOCK</c>, waits until <c>min_count</c> samples exist or the timeout elapses (<see cref="TimeSeriesOperations.ReadAsync"/>).
        /// <para>Redis: <c>TS.READ</c>.</para>
        /// <para>Complexity: O(N) samples replied.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>WRONGTYPE Operation against a key holding the wrong kind of value</c> (no ERR prefix).</description></item>
        /// <item><description><c>TSDB: blocking TS.READ (with BLOCK) is not allowed inside MULTI, EVAL, or a deny-blocking context</c>.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<TimeSeriesRangeResult> TimeSeriesReadAsync(DataTypeContext context, TimeSeriesReadRequest request, CancellationToken token = default);

        /// <summary>
        /// Create a compaction rule from a source series to a destination series.
        /// <para>Redis: <c>TS.CREATERULE</c>.</para>
        /// <para>Complexity: O(1).</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>ERR TSDB: the key does not exist</c> when the key is missing.</description></item>
        /// <item><description><c>ERR WRONGTYPE Operation against a key holding the wrong kind of value</c> when the key holds another type.</description></item>
        /// <item><description><c>ERR TSDB: the source key already has a source rule</c>.</description></item>
        /// <item><description><c>ERR TSDB: the destination key already has a dst rule</c>.</description></item>
        /// <item><description><c>ERR TSDB: the destination key already has a src rule</c>.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<OkResult> TimeSeriesCreateRuleAsync(DataTypeContext context, TimeSeriesCreateRuleRequest request, CancellationToken token = default);

        /// <summary>
        /// Delete a compaction rule.
        /// <para>Redis: <c>TS.DELETERULE</c>.</para>
        /// <para>Complexity: O(R) rules.</para>
        /// <para>Errors (<see cref="PepperX.Core.Exceptions.CommandException"/> with the Redis text):
        /// <list type="bullet">
        /// <item><description><c>ERR TSDB: the key does not exist</c> when the key is missing.</description></item>
        /// <item><description><c>ERR WRONGTYPE Operation against a key holding the wrong kind of value</c> when the key holds another type.</description></item>
        /// <item><description><c>ERR TSDB: compaction rule does not exist</c>.</description></item>
        /// </list></para>
        /// </summary>
        /// <param name="context">Operation context (container, caller, clock).</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<OkResult> TimeSeriesDeleteRuleAsync(DataTypeContext context, TimeSeriesDeleteRuleRequest request, CancellationToken token = default);
    }
}
