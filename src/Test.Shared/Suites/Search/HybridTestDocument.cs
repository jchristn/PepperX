namespace Test.Shared.Suites.Search
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Search.Index;

    /// <summary>
    /// A search document with any number of values per field, for the hybrid pre-filter cases: a hash holds one value
    /// per field, so this is how a test indexes a document with two values in one numeric field.
    /// </summary>
    internal sealed class HybridTestDocument : ISearchDocument
    {
        #region Public-Members

        /// <summary>
        /// Key.
        /// </summary>
        public string Key { get; }

        #endregion

        #region Private-Members

        private readonly Dictionary<string, List<SearchFieldValue>> _Values = new Dictionary<string, List<SearchFieldValue>>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="key">Key.</param>
        internal HybridTestDocument(string key)
        {
            Key = key ?? throw new ArgumentNullException(nameof(key));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The values of a field.
        /// </summary>
        /// <param name="path">Field path.</param>
        /// <param name="values">Values.</param>
        /// <returns>True when the field is present.</returns>
        public bool TryGetValues(string path, out IReadOnlyList<SearchFieldValue> values)
        {
            List<SearchFieldValue>? list;
            if (path != null && _Values.TryGetValue(path, out list))
            {
                values = list;
                return true;
            }
            values = Array.Empty<SearchFieldValue>();
            return false;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Add a value to a field.
        /// </summary>
        /// <param name="path">Field path.</param>
        /// <param name="value">Value.</param>
        /// <returns>This document.</returns>
        internal HybridTestDocument Add(string path, SearchFieldValue value)
        {
            List<SearchFieldValue>? list;
            if (!_Values.TryGetValue(path, out list))
            {
                list = new List<SearchFieldValue>();
                _Values[path] = list;
            }
            list.Add(value);
            return this;
        }

        #endregion
    }
}
