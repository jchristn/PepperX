namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Postgresql.Engine;
    using PepperX.Core.Database.Postgresql.Implementations;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.TimeSeries;

    /// <summary>
    /// Time series commands of the Durable engine (M11C-02, D30): the reference operations
    /// (<see cref="TimeSeriesOperations"/>, <see cref="TimeSeriesMultiOperations"/>) over a
    /// <see cref="PostgresqlTimeSeriesKeyspace"/> inside the command's transaction. A command locks its keys, then
    /// the keys compaction rules link to them (found under the first locks), so the destination writes a sample
    /// feeds commit with it. Multi-series commands read the label index (<c>ts_labels</c>) without key locks.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Public-Methods-Time-Series

        /// <inheritdoc />
        public Task<OkResult> TimeSeriesCreateAsync(DataTypeContext context, TimeSeriesCreateRequest request, CancellationToken token = default)
        {
            return SeriesCreateAsync(context ?? throw new ArgumentNullException(nameof(context)), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<OkResult> TimeSeriesAlterAsync(DataTypeContext context, TimeSeriesCreateRequest request, CancellationToken token = default)
        {
            return SeriesAlterAsync(context ?? throw new ArgumentNullException(nameof(context)), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<TimeSeriesTimestampResult> TimeSeriesAddAsync(DataTypeContext context, TimeSeriesAddRequest request, CancellationToken token = default)
        {
            return SeriesAddAsync(context ?? throw new ArgumentNullException(nameof(context)), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<TimeSeriesMAddResult> TimeSeriesMAddAsync(DataTypeContext context, TimeSeriesMAddRequest request, CancellationToken token = default)
        {
            return SeriesMAddAsync(context ?? throw new ArgumentNullException(nameof(context)), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<TimeSeriesTimestampResult> TimeSeriesIncrByAsync(DataTypeContext context, TimeSeriesIncrByRequest request, CancellationToken token = default)
        {
            return SeriesIncrByAsync(context ?? throw new ArgumentNullException(nameof(context)), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> TimeSeriesDeleteAsync(DataTypeContext context, TimeSeriesDeleteRequest request, CancellationToken token = default)
        {
            return SeriesDeleteAsync(context ?? throw new ArgumentNullException(nameof(context)), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<TimeSeriesGetResult> TimeSeriesGetAsync(DataTypeContext context, TimeSeriesGetRequest request, CancellationToken token = default)
        {
            return SeriesGetAsync(context ?? throw new ArgumentNullException(nameof(context)), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<TimeSeriesInfoResult> TimeSeriesInfoAsync(DataTypeContext context, TimeSeriesInfoRequest request, CancellationToken token = default)
        {
            return SeriesInfoAsync(context ?? throw new ArgumentNullException(nameof(context)), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<TimeSeriesRangeResult> TimeSeriesRangeAsync(DataTypeContext context, TimeSeriesRangeRequest request, CancellationToken token = default)
        {
            return SeriesRangeAsync(context ?? throw new ArgumentNullException(nameof(context)), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<TimeSeriesMultiResult> TimeSeriesMultiRangeAsync(DataTypeContext context, TimeSeriesMultiRangeRequest request, CancellationToken token = default)
        {
            return SeriesMultiRangeAsync(context ?? throw new ArgumentNullException(nameof(context)), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<TimeSeriesMultiResult> TimeSeriesMGetAsync(DataTypeContext context, TimeSeriesMGetRequest request, CancellationToken token = default)
        {
            return SeriesMGetAsync(context ?? throw new ArgumentNullException(nameof(context)), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<TimeSeriesKeysResult> TimeSeriesQueryIndexAsync(DataTypeContext context, TimeSeriesQueryIndexRequest request, CancellationToken token = default)
        {
            return SeriesQueryIndexAsync(context ?? throw new ArgumentNullException(nameof(context)), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<TimeSeriesKeysResult> TimeSeriesQueryLabelsAsync(DataTypeContext context, TimeSeriesQueryLabelsRequest request, CancellationToken token = default)
        {
            return SeriesQueryLabelsAsync(context ?? throw new ArgumentNullException(nameof(context)), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<TimeSeriesRangeResult> TimeSeriesNRangeAsync(DataTypeContext context, TimeSeriesNRangeRequest request, CancellationToken token = default)
        {
            return SeriesNRangeAsync(context ?? throw new ArgumentNullException(nameof(context)), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<TimeSeriesRangeResult> TimeSeriesReadAsync(DataTypeContext context, TimeSeriesReadRequest request, CancellationToken token = default)
        {
            return SeriesReadAsync(context ?? throw new ArgumentNullException(nameof(context)), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<OkResult> TimeSeriesCreateRuleAsync(DataTypeContext context, TimeSeriesCreateRuleRequest request, CancellationToken token = default)
        {
            return SeriesCreateRuleAsync(context ?? throw new ArgumentNullException(nameof(context)), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<OkResult> TimeSeriesDeleteRuleAsync(DataTypeContext context, TimeSeriesDeleteRuleRequest request, CancellationToken token = default)
        {
            return SeriesDeleteRuleAsync(context ?? throw new ArgumentNullException(nameof(context)), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        #endregion

        #region Private-Methods-Time-Series

        private Task<OkResult> SeriesCreateAsync(DataTypeContext context, TimeSeriesCreateRequest request, CancellationToken token)
        {
            return RunSeriesAsync(context, request.GetKeys(), (ks, t) => TimeSeriesOperations.CreateAsync(ks, request, t), token);
        }

        private Task<OkResult> SeriesAlterAsync(DataTypeContext context, TimeSeriesCreateRequest request, CancellationToken token)
        {
            return RunSeriesAsync(context, request.GetKeys(), (ks, t) => TimeSeriesOperations.AlterAsync(ks, request, t), token);
        }

        private Task<TimeSeriesTimestampResult> SeriesAddAsync(DataTypeContext context, TimeSeriesAddRequest request, CancellationToken token)
        {
            return RunSeriesAsync(context, request.GetKeys(), (ks, t) => TimeSeriesOperations.AddAsync(ks, request, t), token);
        }

        private Task<TimeSeriesMAddResult> SeriesMAddAsync(DataTypeContext context, TimeSeriesMAddRequest request, CancellationToken token)
        {
            return RunSeriesAsync(context, request.GetKeys(), (ks, t) => TimeSeriesOperations.MAddAsync(ks, request, t), token);
        }

        private Task<TimeSeriesTimestampResult> SeriesIncrByAsync(DataTypeContext context, TimeSeriesIncrByRequest request, CancellationToken token)
        {
            return RunSeriesAsync(context, request.GetKeys(), (ks, t) => TimeSeriesOperations.IncrByAsync(ks, request, t), token);
        }

        private Task<CountResult> SeriesDeleteAsync(DataTypeContext context, TimeSeriesDeleteRequest request, CancellationToken token)
        {
            return RunSeriesAsync(context, request.GetKeys(), (ks, t) => TimeSeriesOperations.DeleteAsync(ks, request, t), token);
        }

        private Task<TimeSeriesGetResult> SeriesGetAsync(DataTypeContext context, TimeSeriesGetRequest request, CancellationToken token)
        {
            return RunSeriesAsync(context, request.GetKeys(), (ks, t) => TimeSeriesOperations.GetAsync(ks, request, t), token);
        }

        private Task<TimeSeriesInfoResult> SeriesInfoAsync(DataTypeContext context, TimeSeriesInfoRequest request, CancellationToken token)
        {
            return RunSeriesAsync(context, request.GetKeys(), (ks, t) => TimeSeriesOperations.InfoAsync(ks, request, t), token);
        }

        private Task<TimeSeriesRangeResult> SeriesRangeAsync(DataTypeContext context, TimeSeriesRangeRequest request, CancellationToken token)
        {
            return RunSeriesAsync(context, request.GetKeys(), (ks, t) => TimeSeriesOperations.RangeAsync(ks, request, t), token);
        }

        private Task<TimeSeriesMultiResult> SeriesMultiRangeAsync(DataTypeContext context, TimeSeriesMultiRangeRequest request, CancellationToken token)
        {
            return RunSeriesAsync(context, null, (ks, t) => TimeSeriesMultiOperations.MRangeAsync(ks, request, t), token);
        }

        private Task<TimeSeriesMultiResult> SeriesMGetAsync(DataTypeContext context, TimeSeriesMGetRequest request, CancellationToken token)
        {
            return RunSeriesAsync(context, null, (ks, t) => TimeSeriesMultiOperations.MGetAsync(ks, request, t), token);
        }

        private Task<TimeSeriesKeysResult> SeriesQueryIndexAsync(DataTypeContext context, TimeSeriesQueryIndexRequest request, CancellationToken token)
        {
            return RunSeriesAsync(context, null, (ks, t) => TimeSeriesMultiOperations.QueryIndexAsync(ks, request, t), token);
        }

        private Task<TimeSeriesKeysResult> SeriesQueryLabelsAsync(DataTypeContext context, TimeSeriesQueryLabelsRequest request, CancellationToken token)
        {
            return RunSeriesAsync(context, null, (ks, t) => TimeSeriesMultiOperations.QueryLabelsAsync(ks, request, t), token);
        }

        private Task<TimeSeriesRangeResult> SeriesNRangeAsync(DataTypeContext context, TimeSeriesNRangeRequest request, CancellationToken token)
        {
            return RunSeriesAsync(context, request.GetKeys(), (ks, t) => TimeSeriesMultiOperations.NRangeAsync(ks, request, t), token);
        }

        private Task<TimeSeriesRangeResult> SeriesReadAsync(DataTypeContext context, TimeSeriesReadRequest request, CancellationToken token)
        {
            return RunSeriesAsync(context, request.GetKeys(), async (ks, t) =>
            {
                await TimeSeriesOperations.ResolveReadCursorAsync(ks, request, t).ConfigureAwait(false);
                TimeSeriesRangeResult result = await TimeSeriesOperations.ReadAsync(ks, request, false, t).ConfigureAwait(false);
                // Blocking hook (M12, BlockingRegistry, D20): with BLOCK, a Pending result is where the client would be
                // parked on the key (woken by writes to it on any node) and retried, replying with flush once the
                // timeout elapses. Until M12 the command does not wait and replies as a timed-out BLOCK would.
                if (result.Pending) result = await TimeSeriesOperations.ReadAsync(ks, request, true, t).ConfigureAwait(false);
                return result;
            }, token);
        }

        private Task<OkResult> SeriesCreateRuleAsync(DataTypeContext context, TimeSeriesCreateRuleRequest request, CancellationToken token)
        {
            return RunSeriesAsync(context, request.GetKeys(), (ks, t) => TimeSeriesOperations.CreateRuleAsync(ks, request, t), token);
        }

        private Task<OkResult> SeriesDeleteRuleAsync(DataTypeContext context, TimeSeriesDeleteRuleRequest request, CancellationToken token)
        {
            return RunSeriesAsync(context, request.GetKeys(), (ks, t) => TimeSeriesOperations.DeleteRuleAsync(ks, request, t), token);
        }

        /// <summary>
        /// Run a time series command. With <paramref name="keys"/>, their locks are taken first and then the locks
        /// of every key compaction rules link to them (a deadlock with a command that took the same locks in
        /// another order is retried by <see cref="RunLockedAsync"/>); without, no key is locked (multi-series
        /// reads).
        /// </summary>
        private Task<T> RunSeriesAsync<T>(DataTypeContext context, IReadOnlyList<string>? keys, Func<ITimeSeriesKeyspace, CancellationToken, Task<T>> body, CancellationToken token)
        {
            IReadOnlyList<string> locked = keys ?? new List<string>();
            return RunAsync(context, locked, async s =>
            {
                if (locked.Count > 0) await LockSeriesLinksAsync(s, context.Container, locked, token).ConfigureAwait(false);
                PostgresqlTimeSeriesKeyspace ks = new PostgresqlTimeSeriesKeyspace(s, context.Container);
                T result = await body(ks, token).ConfigureAwait(false);
                await ks.CompleteAsync(token).ConfigureAwait(false);
                return result;
            }, token);
        }

        #endregion
    }
}
