namespace PepperX.Core.Memory
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.TimeSeries;
    using PepperX.Core.Memory.Engine;

    /// <summary>
    /// Time series commands of the Memory engine (M11C-02); see <see cref="MemoryTimeSeriesOperations"/>.
    /// </summary>
    public sealed partial class MemoryDataTypeEngine
    {
        #region Private-Members

        private MemoryTimeSeriesOperations? _TimeSeriesOps = null;

        private MemoryTimeSeriesOperations TimeSeriesOps
        {
            get
            {
                if (_TimeSeriesOps == null) _TimeSeriesOps = new MemoryTimeSeriesOperations(_Core);
                return _TimeSeriesOps;
            }
        }

        #endregion

        #region Public-Methods-Time-Series

        /// <inheritdoc />
        public Task<OkResult> TimeSeriesCreateAsync(DataTypeContext context, TimeSeriesCreateRequest request, CancellationToken token = default)
        {
            return TimeSeriesOps.CreateAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<OkResult> TimeSeriesAlterAsync(DataTypeContext context, TimeSeriesCreateRequest request, CancellationToken token = default)
        {
            return TimeSeriesOps.AlterAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<TimeSeriesTimestampResult> TimeSeriesAddAsync(DataTypeContext context, TimeSeriesAddRequest request, CancellationToken token = default)
        {
            return TimeSeriesOps.AddAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<TimeSeriesMAddResult> TimeSeriesMAddAsync(DataTypeContext context, TimeSeriesMAddRequest request, CancellationToken token = default)
        {
            return TimeSeriesOps.MAddAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<TimeSeriesTimestampResult> TimeSeriesIncrByAsync(DataTypeContext context, TimeSeriesIncrByRequest request, CancellationToken token = default)
        {
            return TimeSeriesOps.IncrByAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<CountResult> TimeSeriesDeleteAsync(DataTypeContext context, TimeSeriesDeleteRequest request, CancellationToken token = default)
        {
            return TimeSeriesOps.DeleteAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<TimeSeriesGetResult> TimeSeriesGetAsync(DataTypeContext context, TimeSeriesGetRequest request, CancellationToken token = default)
        {
            return TimeSeriesOps.GetAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<TimeSeriesInfoResult> TimeSeriesInfoAsync(DataTypeContext context, TimeSeriesInfoRequest request, CancellationToken token = default)
        {
            return TimeSeriesOps.InfoAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<TimeSeriesRangeResult> TimeSeriesRangeAsync(DataTypeContext context, TimeSeriesRangeRequest request, CancellationToken token = default)
        {
            return TimeSeriesOps.RangeAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<TimeSeriesMultiResult> TimeSeriesMultiRangeAsync(DataTypeContext context, TimeSeriesMultiRangeRequest request, CancellationToken token = default)
        {
            return TimeSeriesOps.MultiRangeAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<TimeSeriesMultiResult> TimeSeriesMGetAsync(DataTypeContext context, TimeSeriesMGetRequest request, CancellationToken token = default)
        {
            return TimeSeriesOps.MGetAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<TimeSeriesKeysResult> TimeSeriesQueryIndexAsync(DataTypeContext context, TimeSeriesQueryIndexRequest request, CancellationToken token = default)
        {
            return TimeSeriesOps.QueryIndexAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<TimeSeriesKeysResult> TimeSeriesQueryLabelsAsync(DataTypeContext context, TimeSeriesQueryLabelsRequest request, CancellationToken token = default)
        {
            return TimeSeriesOps.QueryLabelsAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<TimeSeriesRangeResult> TimeSeriesNRangeAsync(DataTypeContext context, TimeSeriesNRangeRequest request, CancellationToken token = default)
        {
            return TimeSeriesOps.NRangeAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<TimeSeriesRangeResult> TimeSeriesReadAsync(DataTypeContext context, TimeSeriesReadRequest request, CancellationToken token = default)
        {
            return TimeSeriesOps.ReadAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<OkResult> TimeSeriesCreateRuleAsync(DataTypeContext context, TimeSeriesCreateRuleRequest request, CancellationToken token = default)
        {
            return TimeSeriesOps.CreateRuleAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        /// <inheritdoc />
        public Task<OkResult> TimeSeriesDeleteRuleAsync(DataTypeContext context, TimeSeriesDeleteRuleRequest request, CancellationToken token = default)
        {
            return TimeSeriesOps.DeleteRuleAsync(Checked(context), request ?? throw new ArgumentNullException(nameof(request)), token);
        }

        #endregion
    }
}
