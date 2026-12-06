namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A stream entry: an id and its fields, as a flat list of field, value pairs (Redis allows repeated field
    /// names within one entry).
    /// </summary>
    public class StreamEntry
    {
        #region Public-Members

        /// <summary>The entry id, for example <c>1733400000000-0</c>.</summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>Field, value, field, value, and so on.</summary>
        public List<string> Fields
        {
            get
            {
                return _Fields;
            }
            set
            {
                _Fields = value ?? new List<string>();
            }
        }

        #endregion

        #region Private-Members

        private List<string> _Fields = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty entry.
        /// </summary>
        public StreamEntry()
        {
        }

        /// <summary>
        /// Instantiate an entry.
        /// </summary>
        /// <param name="id">The entry id.</param>
        /// <param name="fields">Field, value pairs as a flat list.</param>
        public StreamEntry(string id, IEnumerable<string> fields)
        {
            Id = id ?? String.Empty;
            if (fields != null) _Fields.AddRange(fields);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The fields as a map. When a field name repeats, the last value wins.
        /// </summary>
        /// <returns>Field to value.</returns>
        public Dictionary<string, string> FieldMap()
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i + 1 < _Fields.Count; i += 2) map[_Fields[i]] = _Fields[i + 1];
            return map;
        }

        #endregion
    }
}
