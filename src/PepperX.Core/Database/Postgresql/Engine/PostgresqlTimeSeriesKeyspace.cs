namespace PepperX.Core.Database.Postgresql.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Postgresql.Implementations;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.TimeSeries;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// The <see cref="ITimeSeriesKeyspace"/> of one Durable time series command, inside the command's transaction.
    /// A series opened here is read once (metadata, labels, rules with their state, derived source key) and its
    /// samples are rows reached through <see cref="PostgresqlTimeSeriesStore"/>; at the end of the command
    /// (<see cref="CompleteAsync"/>) the metadata of every changed series is written back, and its counters and
    /// events go through the session (<see cref="PostgresqlEngineSession.Changed"/>), so a compaction write lands in
    /// the same transaction as the sample that fed it.
    /// </summary>
    internal sealed class PostgresqlTimeSeriesKeyspace : ITimeSeriesKeyspace
    {
        #region Private-Members

        private readonly PostgresqlEngineSession _Session;
        private readonly DataTypeContainer _Container;
        private readonly Dictionary<string, TimeSeriesHandle> _Handles = new Dictionary<string, TimeSeriesHandle>(StringComparer.Ordinal);
        private readonly List<SeriesState> _Dirty = new List<SeriesState>();
        private int _NotifySequence = 0;

        #endregion

        #region Constructors-and-Factories

        internal PostgresqlTimeSeriesKeyspace(PostgresqlEngineSession session, DataTypeContainer container)
        {
            _Session = session ?? throw new ArgumentNullException(nameof(session));
            _Container = container ?? throw new ArgumentNullException(nameof(container));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public long NowUnixMs()
        {
            return _Session.NowMs;
        }

        /// <inheritdoc />
        public async Task<TimeSeriesHandle> OpenAsync(string key, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            TimeSeriesHandle? cached;
            if (_Handles.TryGetValue(key, out cached)) return cached;

            TimeSeriesHandle h = new TimeSeriesHandle { Key = key, Status = TimeSeriesKeyStatusEnum.Missing };
            Extent? extent = await _Session.GetAsync(_Container, key, token).ConfigureAwait(false);
            if (extent != null)
            {
                if (extent.ValueType == ValueTypeEnum.TimeSeries)
                {
                    TimeSeriesMeta meta = await PostgresqlTimeSeriesMethods.ReadMetaAsync(_Session.Connection, _Session.Transaction, extent.Id, _Container.Id, key, _Session.Now, token).ConfigureAwait(false);
                    h.Status = TimeSeriesKeyStatusEnum.Series;
                    h.Meta = meta;
                    h.Store = new PostgresqlTimeSeriesStore(_Session, _Container, extent);
                    h.EngineState = new SeriesState(extent, extent.MemberCount, extent.MemberBytes);
                }
                else
                {
                    h.Status = TimeSeriesKeyStatusEnum.WrongType;
                }
            }
            _Handles[key] = h;
            return h;
        }

        /// <inheritdoc />
        public async Task<TimeSeriesHandle> CreateAsync(string key, TimeSeriesMeta meta, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (meta == null) throw new ArgumentNullException(nameof(meta));
            Extent extent = await _Session.CreateAsync(_Container, key, ValueTypeEnum.TimeSeries, null, true, token).ConfigureAwait(false);
            // Rules left pointing at this key belonged to a destination that is gone; the new series is not fed.
            await PostgresqlTimeSeriesMethods.DropRulesToAsync(_Session.Connection, _Session.Transaction, _Container.Id, key, token).ConfigureAwait(false);
            SeriesState state = new SeriesState(extent, 0, 0);
            state.Labels = true;
            TimeSeriesHandle h = new TimeSeriesHandle
            {
                Key = key,
                Status = TimeSeriesKeyStatusEnum.Series,
                Meta = meta,
                Store = new PostgresqlTimeSeriesStore(_Session, _Container, extent),
                EngineState = state
            };
            _Handles[key] = h;
            MarkDirty(state);
            return h;
        }

        /// <inheritdoc />
        public Task SaveAsync(TimeSeriesHandle handle, bool labelsChanged, CancellationToken token = default)
        {
            if (handle == null) throw new ArgumentNullException(nameof(handle));
            SeriesState? state = handle.EngineState as SeriesState;
            if (state == null) return Task.CompletedTask;
            if (labelsChanged) state.Labels = true;
            MarkDirty(state);
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<string>> QueryIndexAsync(IReadOnlyList<LabelFilter> filters, CancellationToken token = default)
        {
            if (filters == null) throw new ArgumentNullException(nameof(filters));
            return await PostgresqlTimeSeriesMethods.QueryIndexAsync(_Session.Connection, _Session.Transaction, _Container.Id, filters, _Session.Now, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<string>> IndexedKeysAsync(CancellationToken token = default)
        {
            return await PostgresqlTimeSeriesMethods.QueryIndexAsync(_Session.Connection, _Session.Transaction, _Container.Id, null, _Session.Now, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public void Notify(string eventName, string key)
        {
            TimeSeriesHandle? h;
            if (!_Handles.TryGetValue(key, out h)) return;
            SeriesState? state = h.EngineState as SeriesState;
            if (state == null) return;
            if (state.EventName == null)
            {
                state.EventName = eventName;
                state.NotifyOrder = _NotifySequence++;
            }
            else
            {
                state.LaterEventNames.Add(eventName);
            }
            MarkDirty(state);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Write back every changed series: metadata, labels when they changed, and rules with their state; then
        /// record the change in sample count and accounted bytes (and the <c>ts.*</c> event) with the session.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task CompleteAsync(CancellationToken token)
        {
            // Series are completed in the order of their first notification, so events leave in the order Redis
            // sends them (a compaction destination's ts.add:dest before the source's ts.add).
            List<KeyValuePair<string, TimeSeriesHandle>> ordered = new List<KeyValuePair<string, TimeSeriesHandle>>(_Handles);
            List<int> positions = new List<int>();
            for (int i = 0; i < ordered.Count; i++) positions.Add(i);
            positions.Sort((a, b) =>
            {
                int oa = (ordered[a].Value.EngineState as SeriesState)?.NotifyOrder ?? Int32.MaxValue;
                int ob = (ordered[b].Value.EngineState as SeriesState)?.NotifyOrder ?? Int32.MaxValue;
                return oa != ob ? oa.CompareTo(ob) : a.CompareTo(b);
            });
            foreach (int position in positions)
            {
                KeyValuePair<string, TimeSeriesHandle> pair = ordered[position];
                SeriesState? state = pair.Value.EngineState as SeriesState;
                if (state == null || !state.Dirty || pair.Value.Meta == null) continue;
                TimeSeriesMeta meta = pair.Value.Meta;
                await _Session.PrepareChangeAsync(_Container, state.Extent, token).ConfigureAwait(false);
                await PostgresqlTimeSeriesMethods.WriteMetaAsync(_Session.Connection, _Session.Transaction, state.Extent.Id, _Container.Id, meta, state.Labels, token).ConfigureAwait(false);
                long bytes = PostgresqlTimeSeriesMethods.AccountedBytes(meta);
                _Session.Changed(_Container, state.Extent, meta.TotalSamples - state.InitialCount, bytes - state.InitialBytes, state.EventName);
                foreach (string later in state.LaterEventNames) _Session.FollowChange(state.Extent, later);
            }
        }

        #endregion

        #region Private-Methods

        private void MarkDirty(SeriesState state)
        {
            if (state.Dirty) return;
            state.Dirty = true;
            _Dirty.Add(state);
        }

        #endregion

        #region Private-Types

        private sealed class SeriesState
        {
            internal SeriesState(Extent extent, long initialCount, long initialBytes)
            {
                Extent = extent;
                InitialCount = initialCount;
                InitialBytes = initialBytes;
            }

            internal Extent Extent { get; }

            internal long InitialCount { get; }

            internal long InitialBytes { get; }

            internal bool Dirty { get; set; } = false;

            internal bool Labels { get; set; } = false;

            internal string? EventName { get; set; } = null;

            internal List<string> LaterEventNames { get; } = new List<string>();

            internal int NotifyOrder { get; set; } = Int32.MaxValue;
        }

        #endregion
    }
}
