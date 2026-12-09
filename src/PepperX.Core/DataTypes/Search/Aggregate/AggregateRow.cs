namespace PepperX.Core.DataTypes.Search.Aggregate
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Search.Index;

    /// <summary>
    /// One row flowing through the aggregation pipeline (<c>RLookupRow</c> plus the search result it came from):
    /// named values in the order they were first written. Values live in two small arrays searched in order (a row
    /// holds a handful of properties and an aggregate builds one row per match); a name index is built only once a
    /// row holds many values, such as after <c>LOAD *</c> of a wide document.
    /// </summary>
    public sealed class AggregateRow
    {
        #region Public-Members

        /// <summary>
        /// Document id (0 for grouped rows).
        /// </summary>
        public long DocId { get; set; } = 0;

        /// <summary>
        /// Document key, or null.
        /// </summary>
        public string? Key { get; set; } = null;

        /// <summary>
        /// Score.
        /// </summary>
        public double Score { get; set; } = 0;

        /// <summary>
        /// The match record (for <c>matched_terms()</c>), or null.
        /// </summary>
        public SearchIndexResult? Result { get; set; } = null;

        /// <summary>
        /// Field names in write order.
        /// </summary>
        public IReadOnlyList<string> Names => new ArraySegment<string>(_Names, 0, _Count);

        #endregion

        #region Private-Members

        private const int _IndexThreshold = 8;

        private string[] _Names = Array.Empty<string>();
        private SearchValue[] _Values = Array.Empty<SearchValue>();
        private int _Count = 0;
        private Dictionary<string, int>? _Index = null;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Set a value (keeps the original position when it already exists).
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="value">Value.</param>
        /// <returns>This row.</returns>
        public AggregateRow Set(string name, SearchValue value)
        {
            if (name == null) throw new ArgumentNullException(nameof(name));
            if (value == null) throw new ArgumentNullException(nameof(value));
            int at = IndexOf(name);
            if (at >= 0)
            {
                _Values[at] = value;
                return this;
            }
            if (_Count == _Names.Length)
            {
                int size = _Count == 0 ? 4 : _Count * 2;
                Array.Resize(ref _Names, size);
                Array.Resize(ref _Values, size);
            }
            _Names[_Count] = name;
            _Values[_Count] = value;
            _Count++;
            if (_Index != null) _Index[name] = _Count - 1;
            else if (_Count > _IndexThreshold) BuildIndex();
            return this;
        }

        /// <summary>
        /// Set a string value.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="value">Value.</param>
        /// <returns>This row.</returns>
        public AggregateRow Set(string name, string value)
        {
            return Set(name, SearchValue.FromString(value));
        }

        /// <summary>
        /// Set a number value.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="value">Value.</param>
        /// <returns>This row.</returns>
        public AggregateRow Set(string name, double value)
        {
            return Set(name, SearchValue.FromNumber(value));
        }

        /// <summary>
        /// Get a value, or null when the row has none.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>Value or null.</returns>
        public SearchValue? Get(string name)
        {
            if (name == null) return null;
            int at = IndexOf(name);
            return at >= 0 ? _Values[at] : null;
        }

        /// <summary>
        /// Remove a value.
        /// </summary>
        /// <param name="name">Name.</param>
        public void Remove(string name)
        {
            if (name == null) throw new ArgumentNullException(nameof(name));
            int at = IndexOf(name);
            if (at < 0) return;
            _Count--;
            Array.Copy(_Names, at + 1, _Names, at, _Count - at);
            Array.Copy(_Values, at + 1, _Values, at, _Count - at);
            _Names[_Count] = null!;
            _Values[_Count] = null!;
            if (_Index != null) BuildIndex();
        }

        /// <summary>
        /// The row as name and reply-string pairs, in order (null values included as null).
        /// </summary>
        /// <returns>Pairs.</returns>
        public List<KeyValuePair<string, string?>> ToReplyPairs()
        {
            List<KeyValuePair<string, string?>> list = new List<KeyValuePair<string, string?>>(_Count);
            for (int i = 0; i < _Count; i++) list.Add(new KeyValuePair<string, string?>(_Names[i], _Values[i].ToReplyString()));
            return list;
        }

        #endregion

        #region Private-Methods

        private int IndexOf(string name)
        {
            if (_Index != null)
            {
                int found;
                return _Index.TryGetValue(name, out found) ? found : -1;
            }
            for (int i = 0; i < _Count; i++)
            {
                if (String.Equals(_Names[i], name, StringComparison.Ordinal)) return i;
            }
            return -1;
        }

        private void BuildIndex()
        {
            Dictionary<string, int> index = new Dictionary<string, int>(_Count, StringComparer.Ordinal);
            for (int i = 0; i < _Count; i++) index[_Names[i]] = i;
            _Index = index;
        }

        #endregion
    }
}
