namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Memory-mode inverted label index of one container (Redis keeps one per database): label name to value to
    /// keys, plus each key's labels. Only series with at least one label are indexed, as in Redis. Queries pick
    /// candidates from the <c>=</c> and <c>=(..)</c> matchers and check every filter on them. Thread safe.
    /// </summary>
    public sealed class TimeSeriesLabelIndex
    {
        #region Public-Members

        /// <summary>
        /// Number of indexed keys.
        /// </summary>
        public int Count
        {
            get
            {
                lock (_Lock)
                {
                    return _Labels.Count;
                }
            }
        }

        #endregion

        #region Private-Members

        private readonly object _Lock = new object();
        private readonly Dictionary<string, Dictionary<string, SortedSet<string>>> _Index = new Dictionary<string, Dictionary<string, SortedSet<string>>>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<TimeSeriesLabel>> _Labels = new Dictionary<string, List<TimeSeriesLabel>>(StringComparer.Ordinal);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Index a key's labels, replacing any earlier entry. A key without labels is removed.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="labels">Labels.</param>
        public void Set(string key, IReadOnlyList<TimeSeriesLabel> labels)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            lock (_Lock)
            {
                RemoveLocked(key);
                if (labels == null || labels.Count == 0) return;
                List<TimeSeriesLabel> copy = new List<TimeSeriesLabel>(labels.Count);
                foreach (TimeSeriesLabel l in labels)
                {
                    copy.Add(new TimeSeriesLabel(l.Name, l.Value));
                    Dictionary<string, SortedSet<string>>? values;
                    if (!_Index.TryGetValue(l.Name, out values))
                    {
                        values = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
                        _Index[l.Name] = values;
                    }
                    string v = l.Value ?? String.Empty;
                    SortedSet<string>? keys;
                    if (!values.TryGetValue(v, out keys))
                    {
                        keys = new SortedSet<string>(StringComparer.Ordinal);
                        values[v] = keys;
                    }
                    keys.Add(key);
                }
                _Labels[key] = copy;
            }
        }

        /// <summary>
        /// Remove a key (deleted, renamed, expired, or overwritten).
        /// </summary>
        /// <param name="key">Key.</param>
        public void Remove(string key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            lock (_Lock)
            {
                RemoveLocked(key);
            }
        }

        /// <summary>
        /// Remove every key (<c>FLUSHDB</c>).
        /// </summary>
        public void Clear()
        {
            lock (_Lock)
            {
                _Index.Clear();
                _Labels.Clear();
            }
        }

        /// <summary>
        /// Keys matching every filter, sorted ordinally.
        /// </summary>
        /// <param name="filters">Filters (at least one matcher).</param>
        /// <returns>Keys.</returns>
        public List<string> Query(IReadOnlyList<LabelFilter> filters)
        {
            if (filters == null) throw new ArgumentNullException(nameof(filters));
            lock (_Lock)
            {
                SortedSet<string>? candidates = null;
                foreach (LabelFilter f in filters)
                {
                    if (!f.IsMatcher) continue;
                    SortedSet<string> matched = new SortedSet<string>(StringComparer.Ordinal);
                    Dictionary<string, SortedSet<string>>? values;
                    if (_Index.TryGetValue(f.Name, out values))
                    {
                        foreach (string v in f.Values)
                        {
                            SortedSet<string>? keys;
                            if (values.TryGetValue(v, out keys)) matched.UnionWith(keys);
                        }
                    }
                    if (candidates == null) candidates = matched;
                    else candidates.IntersectWith(matched);
                }
                List<string> result = new List<string>();
                if (candidates == null) return result;
                foreach (string key in candidates)
                {
                    List<TimeSeriesLabel>? labels;
                    if (_Labels.TryGetValue(key, out labels) && LabelFilter.MatchesAll(filters, labels)) result.Add(key);
                }
                return result;
            }
        }

        /// <summary>
        /// Every indexed key, in key byte order (<see cref="RedisKeyComparer"/>).
        /// </summary>
        /// <returns>Keys.</returns>
        public List<string> Keys()
        {
            lock (_Lock)
            {
                List<string> keys = new List<string>(_Labels.Keys);
                keys.Sort(RedisKeyComparer.Instance);
                return keys;
            }
        }

        #endregion

        #region Private-Methods

        private void RemoveLocked(string key)
        {
            List<TimeSeriesLabel>? old;
            if (!_Labels.TryGetValue(key, out old)) return;
            foreach (TimeSeriesLabel l in old)
            {
                Dictionary<string, SortedSet<string>>? values;
                if (!_Index.TryGetValue(l.Name, out values)) continue;
                string v = l.Value ?? String.Empty;
                SortedSet<string>? keys;
                if (values.TryGetValue(v, out keys))
                {
                    keys.Remove(key);
                    if (keys.Count == 0) values.Remove(v);
                }
                if (values.Count == 0) _Index.Remove(l.Name);
            }
            _Labels.Remove(key);
        }

        #endregion
    }
}
