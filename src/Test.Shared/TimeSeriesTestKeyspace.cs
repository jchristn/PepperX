namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.TimeSeries;

    /// <summary>
    /// A test <see cref="ITimeSeriesKeyspace"/>: series held as <see cref="TimeSeriesMeta"/> plus
    /// <see cref="TimeSeriesMemoryStore"/> in a dictionary, a <see cref="TimeSeriesLabelIndex"/>, and plain keys of
    /// another type (for WRONGTYPE cases). A stand-in for the Memory engine until M11C-02.
    /// </summary>
    public sealed class TimeSeriesTestKeyspace : ITimeSeriesKeyspace
    {
        #region Public-Members

        /// <summary>
        /// Clock for <c>*</c> timestamps, Unix milliseconds.
        /// </summary>
        public long Now { get; set; } = 1700000000000;

        /// <summary>
        /// Events raised, as <c>event:key</c>.
        /// </summary>
        public List<string> Events { get; } = new List<string>();

        /// <summary>
        /// The label index.
        /// </summary>
        public TimeSeriesLabelIndex Index { get; } = new TimeSeriesLabelIndex();

        /// <summary>
        /// Saves per key (persist calls the operations made).
        /// </summary>
        public Dictionary<string, int> Saves { get; } = new Dictionary<string, int>(StringComparer.Ordinal);

        #endregion

        #region Private-Members

        private readonly Dictionary<string, TimeSeriesHandle> _Series = new Dictionary<string, TimeSeriesHandle>(StringComparer.Ordinal);
        private readonly HashSet<string> _Other = new HashSet<string>(StringComparer.Ordinal);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Store a key of another type.
        /// </summary>
        /// <param name="key">Key.</param>
        public void SetOther(string key)
        {
            _Series.Remove(key);
            Index.Remove(key);
            _Other.Add(key);
        }

        /// <summary>
        /// The series at a key, or null.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <returns>Handle.</returns>
        public TimeSeriesHandle? Get(string key)
        {
            TimeSeriesHandle? h;
            return _Series.TryGetValue(key, out h) ? h : null;
        }

        /// <inheritdoc />
        public long NowUnixMs()
        {
            return Now;
        }

        /// <inheritdoc />
        public Task<TimeSeriesHandle> OpenAsync(string key, CancellationToken token = default)
        {
            TimeSeriesHandle? h;
            if (_Series.TryGetValue(key, out h)) return Task.FromResult(h);
            TimeSeriesHandle miss = new TimeSeriesHandle
            {
                Key = key,
                Status = _Other.Contains(key) ? TimeSeriesKeyStatusEnum.WrongType : TimeSeriesKeyStatusEnum.Missing
            };
            return Task.FromResult(miss);
        }

        /// <inheritdoc />
        public Task<TimeSeriesHandle> CreateAsync(string key, TimeSeriesMeta meta, CancellationToken token = default)
        {
            if (_Series.ContainsKey(key) || _Other.Contains(key)) throw new InvalidOperationException("Key exists: " + key);
            TimeSeriesHandle h = new TimeSeriesHandle
            {
                Key = key,
                Status = TimeSeriesKeyStatusEnum.Series,
                Meta = meta,
                Store = new TimeSeriesMemoryStore(meta.Uncompressed, meta.ChunkSizeBytes)
            };
            _Series[key] = h;
            Index.Set(key, meta.Labels);
            return Task.FromResult(h);
        }

        /// <inheritdoc />
        public Task SaveAsync(TimeSeriesHandle handle, bool labelsChanged, CancellationToken token = default)
        {
            if (handle == null) throw new ArgumentNullException(nameof(handle));
            int n;
            Saves.TryGetValue(handle.Key, out n);
            Saves[handle.Key] = n + 1;
            if (labelsChanged) Index.Set(handle.Key, handle.RequireMeta().Labels);
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<string>> QueryIndexAsync(IReadOnlyList<LabelFilter> filters, CancellationToken token = default)
        {
            IReadOnlyList<string> keys = Index.Query(filters);
            return Task.FromResult(keys);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<string>> IndexedKeysAsync(CancellationToken token = default)
        {
            IReadOnlyList<string> keys = Index.Keys();
            return Task.FromResult(keys);
        }

        /// <inheritdoc />
        public void Notify(string eventName, string key)
        {
            Events.Add(eventName + ":" + key);
        }

        #endregion
    }
}
