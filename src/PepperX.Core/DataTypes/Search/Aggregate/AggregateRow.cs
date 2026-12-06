namespace PepperX.Core.DataTypes.Search.Aggregate
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Search.Index;

    /// <summary>
    /// One row flowing through the aggregation pipeline (<c>RLookupRow</c> plus the search result it came from):
    /// named values in the order they were first written.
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
        public IReadOnlyList<string> Names => _Names;

        #endregion

        #region Private-Members

        private readonly List<string> _Names = new List<string>();
        private readonly Dictionary<string, SearchValue> _Values = new Dictionary<string, SearchValue>(StringComparer.Ordinal);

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
            if (!_Values.ContainsKey(name)) _Names.Add(name);
            _Values[name] = value;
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
            SearchValue? v;
            return name != null && _Values.TryGetValue(name, out v) ? v : null;
        }

        /// <summary>
        /// Remove a value.
        /// </summary>
        /// <param name="name">Name.</param>
        public void Remove(string name)
        {
            if (_Values.Remove(name)) _Names.Remove(name);
        }

        /// <summary>
        /// The row as name and reply-string pairs, in order (null values included as null).
        /// </summary>
        /// <returns>Pairs.</returns>
        public List<KeyValuePair<string, string?>> ToReplyPairs()
        {
            List<KeyValuePair<string, string?>> list = new List<KeyValuePair<string, string?>>();
            foreach (string n in _Names) list.Add(new KeyValuePair<string, string?>(n, _Values[n].ToReplyString()));
            return list;
        }

        #endregion
    }
}
