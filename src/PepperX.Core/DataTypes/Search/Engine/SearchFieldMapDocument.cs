namespace PepperX.Core.DataTypes.Search.Engine
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Search.Index;

    /// <summary>
    /// A hash as an <see cref="ISearchDocument"/> with constant-time field lookup: each field name is a path with one
    /// value. The engines build one per indexed write from the hash's live fields (expired fields left out).
    /// </summary>
    internal sealed class SearchFieldMapDocument : ISearchDocument
    {
        #region Internal-Members

        /// <inheritdoc/>
        public string Key { get; }

        /// <summary>
        /// The fields in the hash's order.
        /// </summary>
        internal List<KeyValuePair<string, byte[]>> Fields { get; } = new List<KeyValuePair<string, byte[]>>();

        #endregion

        #region Private-Members

        private readonly Dictionary<string, byte[]> _ByName = new Dictionary<string, byte[]>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="key">Key.</param>
        internal SearchFieldMapDocument(string key)
        {
            Key = key ?? throw new ArgumentNullException(nameof(key));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Add a field (a repeated name replaces the value).
        /// </summary>
        /// <param name="name">Field name.</param>
        /// <param name="value">Value bytes.</param>
        internal void Add(string name, byte[] value)
        {
            if (_ByName.ContainsKey(name))
            {
                for (int i = 0; i < Fields.Count; i++)
                {
                    if (String.Equals(Fields[i].Key, name, StringComparison.Ordinal)) Fields[i] = new KeyValuePair<string, byte[]>(name, value);
                }
            }
            else
            {
                Fields.Add(new KeyValuePair<string, byte[]>(name, value));
            }
            _ByName[name] = value;
        }

        /// <summary>
        /// A field's bytes, or null.
        /// </summary>
        /// <param name="name">Field name.</param>
        /// <returns>Bytes or null.</returns>
        internal byte[]? Get(string name)
        {
            byte[]? value;
            return _ByName.TryGetValue(name, out value) ? value : null;
        }

        /// <inheritdoc/>
        public bool TryGetValues(string path, out IReadOnlyList<SearchFieldValue> values)
        {
            byte[]? value;
            if (path != null && _ByName.TryGetValue(path, out value))
            {
                values = new SearchFieldValue[] { SearchFieldValue.FromBytes(value) };
                return true;
            }
            values = Array.Empty<SearchFieldValue>();
            return false;
        }

        #endregion
    }
}
