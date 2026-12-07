namespace PepperX.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// Everything one node recorded in one UTC minute: detail series rows (protocol, operation, status class)
    /// and container rows (container id, protocol). Built by <see cref="AnalyticsMinuteFlusher"/> from recorder
    /// drains and handed to an <see cref="IAnalyticsMinuteConsumer"/>; the store adds the node id and folds the
    /// minute into its four tiers. Not thread safe: the flusher owns it until it is handed over.
    /// </summary>
    public sealed class AnalyticsMinuteRollup
    {
        #region Public-Members

        /// <summary>
        /// Start of the minute, UTC, with zero seconds.
        /// </summary>
        public DateTime BucketUtc { get; }

        /// <summary>
        /// True once the minute is over and will receive no more records. False for a snapshot of the open
        /// minute (see <see cref="AnalyticsMinuteFlusher.PublishOpenMinute"/>).
        /// </summary>
        public bool IsComplete { get; internal set; } = false;

        /// <summary>
        /// Detail series rows, one per protocol, operation, and status class that saw a request.
        /// </summary>
        public IReadOnlyCollection<AnalyticsSeriesRollup> Series
        {
            get
            {
                return _Series.Values;
            }
        }

        /// <summary>
        /// Container rows, one per container and protocol that saw a request.
        /// </summary>
        public IReadOnlyCollection<AnalyticsContainerRollup> Containers
        {
            get
            {
                return _Containers.Values;
            }
        }

        /// <summary>
        /// Requests across every detail series row.
        /// </summary>
        public long RequestCount
        {
            get
            {
                long total = 0;
                foreach (AnalyticsSeriesRollup s in _Series.Values) total += s.RequestCount;
                return total;
            }
        }

        /// <summary>
        /// True when nothing was recorded in the minute.
        /// </summary>
        public bool IsEmpty
        {
            get
            {
                return _Series.Count == 0 && _Containers.Count == 0 && _Dimensions.Count == 0 && _TopKeys.Count == 0;
            }
        }

        /// <summary>
        /// Dimension counts of the minute: status codes, error kinds, client names, and operation status codes.
        /// </summary>
        public IReadOnlyCollection<AnalyticsDimensionRollup> Dimensions
        {
            get
            {
                return _Dimensions.Values;
            }
        }

        /// <summary>
        /// Top-key sketches of the minute, by container id (sampled; extra E3).
        /// </summary>
        public IReadOnlyDictionary<string, SpaceSavingSketch> TopKeys
        {
            get
            {
                return _TopKeys;
            }
        }

        #endregion

        #region Private-Members

        private readonly Dictionary<AnalyticsRollupKey, AnalyticsSeriesRollup> _Series = new Dictionary<AnalyticsRollupKey, AnalyticsSeriesRollup>();
        private readonly Dictionary<AnalyticsRollupKey, AnalyticsContainerRollup> _Containers = new Dictionary<AnalyticsRollupKey, AnalyticsContainerRollup>();
        private readonly Dictionary<AnalyticsRollupKey, AnalyticsDimensionRollup> _Dimensions = new Dictionary<AnalyticsRollupKey, AnalyticsDimensionRollup>();
        private readonly Dictionary<string, SpaceSavingSketch> _TopKeys = new Dictionary<string, SpaceSavingSketch>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty minute.
        /// </summary>
        /// <param name="bucketUtc">Any time in the minute; truncated to the minute and treated as UTC.</param>
        public AnalyticsMinuteRollup(DateTime bucketUtc)
        {
            BucketUtc = FloorToMinute(bucketUtc);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Truncate a time to its UTC minute.
        /// </summary>
        /// <param name="value">Time; an unspecified kind is treated as UTC.</param>
        /// <returns>The minute's start, UTC.</returns>
        public static DateTime FloorToMinute(DateTime value)
        {
            DateTime utc = value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value;
            return new DateTime(utc.Ticks - (utc.Ticks % TimeSpan.TicksPerMinute), DateTimeKind.Utc);
        }

        /// <summary>
        /// The detail row for a series key, created empty when missing.
        /// </summary>
        /// <param name="protocol">Protocol.</param>
        /// <param name="operation">Operation.</param>
        /// <param name="statusClass">Status class.</param>
        /// <returns>The row.</returns>
        public AnalyticsSeriesRollup GetOrAddSeries(AnalyticsProtocolEnum protocol, string operation, AnalyticsStatusClassEnum statusClass)
        {
            ArgumentNullException.ThrowIfNull(operation);
            AnalyticsRollupKey key = new AnalyticsRollupKey((int)protocol, operation, (int)statusClass);
            AnalyticsSeriesRollup? row;
            if (!_Series.TryGetValue(key, out row))
            {
                row = new AnalyticsSeriesRollup(protocol, operation, statusClass);
                _Series.Add(key, row);
            }
            return row;
        }

        /// <summary>
        /// The container row for a container and protocol, created empty when missing.
        /// </summary>
        /// <param name="containerId">Container id.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>The row.</returns>
        public AnalyticsContainerRollup GetOrAddContainer(string containerId, AnalyticsProtocolEnum protocol)
        {
            ArgumentNullException.ThrowIfNull(containerId);
            AnalyticsRollupKey key = new AnalyticsRollupKey((int)protocol, containerId, 0);
            AnalyticsContainerRollup? row;
            if (!_Containers.TryGetValue(key, out row))
            {
                row = new AnalyticsContainerRollup(containerId, protocol);
                _Containers.Add(key, row);
            }
            return row;
        }

        /// <summary>
        /// The dimension row for a kind, protocol, and value, created empty when missing.
        /// </summary>
        /// <param name="kind">Kind of value.</param>
        /// <param name="protocol">Protocol.</param>
        /// <param name="value">Value.</param>
        /// <returns>The row.</returns>
        public AnalyticsDimensionRollup GetOrAddDimension(AnalyticsDimensionKindEnum kind, AnalyticsProtocolEnum protocol, string value)
        {
            ArgumentNullException.ThrowIfNull(value);
            AnalyticsRollupKey key = new AnalyticsRollupKey((int)protocol, value, (int)kind);
            AnalyticsDimensionRollup? row;
            if (!_Dimensions.TryGetValue(key, out row))
            {
                row = new AnalyticsDimensionRollup(kind, protocol, value);
                _Dimensions.Add(key, row);
            }
            return row;
        }

        /// <summary>
        /// The top-key sketch of a container, created empty with the given capacity when missing.
        /// </summary>
        /// <param name="containerId">Container id.</param>
        /// <param name="capacity">Capacity of a new sketch.</param>
        /// <returns>The sketch.</returns>
        public SpaceSavingSketch GetOrAddTopKeys(string containerId, int capacity)
        {
            ArgumentNullException.ThrowIfNull(containerId);
            SpaceSavingSketch? sketch;
            if (!_TopKeys.TryGetValue(containerId, out sketch))
            {
                sketch = new SpaceSavingSketch(Math.Max(1, capacity));
                _TopKeys.Add(containerId, sketch);
            }
            return sketch;
        }

        /// <summary>
        /// Build the cube rows of this minute from its detail rows: per protocol and status class with an empty
        /// operation, and per status class with <see cref="AnalyticsProtocolEnum.All"/> and an empty operation.
        /// Each cube row equals the sum of the detail rows it covers.
        /// </summary>
        /// <returns>New rows; the detail rows are unchanged.</returns>
        public List<AnalyticsSeriesRollup> BuildCubeRows()
        {
            Dictionary<AnalyticsRollupKey, AnalyticsSeriesRollup> cube = new Dictionary<AnalyticsRollupKey, AnalyticsSeriesRollup>();
            foreach (AnalyticsSeriesRollup detail in _Series.Values)
            {
                AddToCube(cube, detail.Protocol, detail);
                AddToCube(cube, AnalyticsProtocolEnum.All, detail);
            }
            return new List<AnalyticsSeriesRollup>(cube.Values);
        }

        /// <summary>
        /// Add another minute's rows into this one (for example a restart's read-back of the same minute).
        /// </summary>
        /// <param name="other">Minute to add; unchanged.</param>
        public void Merge(AnalyticsMinuteRollup other)
        {
            ArgumentNullException.ThrowIfNull(other);
            foreach (AnalyticsSeriesRollup s in other._Series.Values) GetOrAddSeries(s.Protocol, s.Operation, s.StatusClass).Merge(s);
            foreach (AnalyticsContainerRollup c in other._Containers.Values) GetOrAddContainer(c.ContainerId, c.Protocol).Merge(c);
            foreach (AnalyticsDimensionRollup d in other._Dimensions.Values) GetOrAddDimension(d.Kind, d.Protocol, d.Value).Count += d.Count;
            foreach (KeyValuePair<string, SpaceSavingSketch> k in other._TopKeys) GetOrAddTopKeys(k.Key, k.Value.Capacity).Merge(k.Value);
        }

        /// <summary>
        /// Copy of the minute with every container key replaced through a map (container names recorded by the
        /// protocols resolved to container ids). Containers the map gives no id are dropped from the container rows
        /// and the top keys; series and dimension rows are copied unchanged.
        /// </summary>
        /// <param name="map">Container key to id, or null to drop.</param>
        /// <returns>A new minute.</returns>
        public AnalyticsMinuteRollup WithContainerIds(Func<string, string?> map)
        {
            ArgumentNullException.ThrowIfNull(map);
            AnalyticsMinuteRollup copy = new AnalyticsMinuteRollup(BucketUtc);
            copy.IsComplete = IsComplete;
            foreach (AnalyticsSeriesRollup s in _Series.Values) copy.GetOrAddSeries(s.Protocol, s.Operation, s.StatusClass).Merge(s);
            foreach (AnalyticsDimensionRollup d in _Dimensions.Values) copy.GetOrAddDimension(d.Kind, d.Protocol, d.Value).Count += d.Count;
            foreach (AnalyticsContainerRollup c in _Containers.Values)
            {
                string? id = map(c.ContainerId);
                if (String.IsNullOrEmpty(id)) continue;
                copy.GetOrAddContainer(id, c.Protocol).Merge(c);
            }
            foreach (KeyValuePair<string, SpaceSavingSketch> k in _TopKeys)
            {
                string? id = map(k.Key);
                if (String.IsNullOrEmpty(id)) continue;
                copy.GetOrAddTopKeys(id, k.Value.Capacity).Merge(k.Value);
            }
            return copy;
        }

        /// <summary>
        /// Every container key of the minute (container rows and top keys).
        /// </summary>
        /// <returns>Distinct keys.</returns>
        public HashSet<string> GetContainerKeys()
        {
            HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (AnalyticsContainerRollup c in _Containers.Values) keys.Add(c.ContainerId);
            foreach (string k in _TopKeys.Keys) keys.Add(k);
            return keys;
        }

        /// <summary>
        /// Deep copy of the minute.
        /// </summary>
        /// <returns>A copy.</returns>
        public AnalyticsMinuteRollup Clone()
        {
            AnalyticsMinuteRollup copy = new AnalyticsMinuteRollup(BucketUtc);
            copy.IsComplete = IsComplete;
            copy.Merge(this);
            return copy;
        }

        #endregion

        #region Private-Methods

        private static void AddToCube(Dictionary<AnalyticsRollupKey, AnalyticsSeriesRollup> cube, AnalyticsProtocolEnum protocol, AnalyticsSeriesRollup detail)
        {
            AnalyticsRollupKey key = new AnalyticsRollupKey((int)protocol, String.Empty, (int)detail.StatusClass);
            AnalyticsSeriesRollup? row;
            if (!cube.TryGetValue(key, out row))
            {
                row = new AnalyticsSeriesRollup(protocol, String.Empty, detail.StatusClass);
                cube.Add(key, row);
            }
            row.Merge(detail);
        }

        #endregion
    }
}
