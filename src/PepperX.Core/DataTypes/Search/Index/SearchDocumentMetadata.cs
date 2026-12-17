namespace PepperX.Core.DataTypes.Search.Index
{
    using System;
    using System.Collections.Generic;
    using System.Text;

    /// <summary>
    /// What the index keeps per document (<c>RSDocumentMetadata</c>): id, key, score, payload, length statistics for
    /// the scorers, language, and the sortable values.
    /// </summary>
    public sealed class SearchDocumentMetadata
    {
        #region Public-Members

        /// <summary>
        /// Document id (assigned in insertion order from 1; a re-indexed document gets a new id, as in Redis).
        /// </summary>
        public long DocId { get; set; } = 0;

        /// <summary>
        /// Key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Document score (<c>SCORE_FIELD</c> or the index's <c>SCORE</c>).
        /// </summary>
        public double Score { get; set; } = 1.0;

        /// <summary>
        /// Payload (<c>PAYLOAD_FIELD</c>), or null.
        /// </summary>
        public byte[]? Payload { get; set; } = null;

        /// <summary>
        /// Document length: the sum of the field weights of every indexed (non-stop-word) token (<c>docLen</c>).
        /// </summary>
        public int DocLength { get; set; } = 0;

        /// <summary>
        /// The highest term frequency in the document (<c>maxTermFreq</c>), stems and phonetic terms included.
        /// </summary>
        public int MaxTermFrequency { get; set; } = 0;

        /// <summary>
        /// Language the document was indexed with.
        /// </summary>
        public SearchLanguageEnum Language { get; set; } = SearchLanguageEnum.English;

        /// <summary>
        /// The document as indexed (for loading fields outside the schema), or null.
        /// </summary>
        public ISearchDocument? Source { get; set; } = null;

        #endregion

        #region Private-Members

        // The document's values per schema field (for SORTBY and sortable fields), as read at indexing time, by
        // SearchFieldDefinition.Index: a hash field's bytes as the byte[] itself, otherwise the values as read. Null
        // when no field had a value. One array instead of a dictionary, and no decoded copy of each hash value
        // (the PF6 memory work: these were most of an index's per-document cost).
        private object?[]? _FieldValues = null;

        #endregion

        #region Public-Methods

        /// <summary>
        /// A field's values as read at indexing time (for <c>SORTBY</c> and sortable fields).
        /// </summary>
        /// <param name="field">Field.</param>
        /// <param name="values">Values, or an empty list.</param>
        /// <returns>True when the document had the field.</returns>
        public bool TryGetValues(SearchFieldDefinition field, out IReadOnlyList<SearchFieldValue> values)
        {
            if (field == null) throw new ArgumentNullException(nameof(field));
            object? slot = _FieldValues != null && field.Index >= 0 && field.Index < _FieldValues.Length ? _FieldValues[field.Index] : null;
            byte[]? bytes = slot as byte[];
            if (bytes != null)
            {
                values = new SearchFieldValue[] { SearchFieldValue.FromBytes(bytes) };
                return true;
            }
            IReadOnlyList<SearchFieldValue>? list = slot as IReadOnlyList<SearchFieldValue>;
            if (list != null)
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
        /// Whether a field had a value.
        /// </summary>
        /// <param name="index">Field position in the schema.</param>
        /// <returns>True when it had.</returns>
        internal bool HasValues(int index)
        {
            return _FieldValues != null && index >= 0 && index < _FieldValues.Length && _FieldValues[index] != null;
        }

        /// <summary>
        /// A field's raw bytes when its one value is a hash field's bytes, without decoding them; otherwise null.
        /// </summary>
        /// <param name="index">Field index.</param>
        /// <returns>Bytes or null.</returns>
        internal byte[]? FieldBytes(int index)
        {
            if (_FieldValues == null || index < 0 || index >= _FieldValues.Length) return null;
            object? slot = _FieldValues[index];
            byte[]? bytes = slot as byte[];
            if (bytes != null) return bytes;
            IReadOnlyList<SearchFieldValue>? list = slot as IReadOnlyList<SearchFieldValue>;
            return list != null && list.Count > 0 ? list[0].Bytes : null;
        }

        /// <summary>
        /// Record a field's values while the document is built.
        /// </summary>
        /// <param name="index">Field index.</param>
        /// <param name="fieldCount">Number of schema fields.</param>
        /// <param name="values">Values.</param>
        internal void SetValues(int index, int fieldCount, IReadOnlyList<SearchFieldValue> values)
        {
            if (_FieldValues == null) _FieldValues = new object?[fieldCount];
            else if (index >= _FieldValues.Length) Array.Resize(ref _FieldValues, Math.Max(fieldCount, index + 1));
            SearchFieldValue? single = values.Count == 1 ? values[0] : null;
            _FieldValues[index] = single != null && single.IsFromBytes ? single.Bytes : values;
        }

        /// <summary>
        /// Estimated bytes of the values, by the index's long-standing formula: 24 per value plus two per character
        /// of its text (eight when it has none).
        /// </summary>
        /// <returns>Bytes.</returns>
        internal long EstimateValueBytes()
        {
            if (_FieldValues == null) return 0;
            long bytes = 0;
            foreach (object? slot in _FieldValues)
            {
                byte[]? raw = slot as byte[];
                if (raw != null)
                {
                    bytes += 24 + 2L * Encoding.UTF8.GetCharCount(raw);
                    continue;
                }
                IReadOnlyList<SearchFieldValue>? list = slot as IReadOnlyList<SearchFieldValue>;
                if (list == null) continue;
                foreach (SearchFieldValue v in list) bytes += 24 + (v.Text != null ? 2L * v.Text.Length : 8);
            }
            return bytes;
        }

        #endregion
    }
}
