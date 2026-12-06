namespace PepperX.Core.DataTypes.Search.Index
{
    using System;
    using System.Collections.Generic;
    using System.Text;

    /// <summary>
    /// A hash as an <see cref="ISearchDocument"/>: each field name is a path with one value.
    /// </summary>
    public sealed class HashSearchDocument : ISearchDocument
    {
        #region Public-Members

        /// <inheritdoc/>
        public string Key { get; }

        /// <summary>
        /// The hash fields in insertion order.
        /// </summary>
        public IReadOnlyList<KeyValuePair<string, byte[]>> Fields => _Fields;

        #endregion

        #region Private-Members

        private readonly List<KeyValuePair<string, byte[]>> _Fields = new List<KeyValuePair<string, byte[]>>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="key">Key.</param>
        public HashSearchDocument(string key)
        {
            Key = key ?? throw new ArgumentNullException(nameof(key));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Set a field (replacing an existing value).
        /// </summary>
        /// <param name="field">Field.</param>
        /// <param name="value">Value.</param>
        /// <returns>This document.</returns>
        public HashSearchDocument Set(string field, byte[] value)
        {
            if (field == null) throw new ArgumentNullException(nameof(field));
            if (value == null) throw new ArgumentNullException(nameof(value));
            for (int i = 0; i < _Fields.Count; i++)
            {
                if (String.Equals(_Fields[i].Key, field, StringComparison.Ordinal))
                {
                    _Fields[i] = new KeyValuePair<string, byte[]>(field, value);
                    return this;
                }
            }
            _Fields.Add(new KeyValuePair<string, byte[]>(field, value));
            return this;
        }

        /// <summary>
        /// Set a field from text (UTF-8).
        /// </summary>
        /// <param name="field">Field.</param>
        /// <param name="value">Value.</param>
        /// <returns>This document.</returns>
        public HashSearchDocument Set(string field, string value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            return Set(field, Encoding.UTF8.GetBytes(value));
        }

        /// <inheritdoc/>
        public bool TryGetValues(string path, out IReadOnlyList<SearchFieldValue> values)
        {
            for (int i = 0; i < _Fields.Count; i++)
            {
                if (String.Equals(_Fields[i].Key, path, StringComparison.Ordinal))
                {
                    values = new SearchFieldValue[] { SearchFieldValue.FromBytes(_Fields[i].Value) };
                    return true;
                }
            }
            values = Array.Empty<SearchFieldValue>();
            return false;
        }

        #endregion
    }
}
