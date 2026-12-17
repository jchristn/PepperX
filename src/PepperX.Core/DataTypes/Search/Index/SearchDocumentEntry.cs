namespace PepperX.Core.DataTypes.Search.Index
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Everything the index holds for one document, kept so the document can be removed and its non-text fields
    /// filtered.
    /// </summary>
    /// <remarks>
    /// Compact by design: an index of a million documents holds a million of these. The text terms are two sorted
    /// arrays, and every other field's data sits in one array by field index (numbers, tags, points, shapes, or a
    /// vector), with a marker for a missing field. Before, each document held seven dictionaries and a set, most of
    /// them empty, which cost more than the document itself.
    /// </remarks>
    internal sealed class SearchDocumentEntry
    {
        #region Internal-Members

        /// <summary>
        /// Marks a field the document lacks, for an index with <c>INDEXMISSING</c> on it.
        /// </summary>
        internal static readonly object MissingMarker = new object();

        internal SearchDocumentMetadata Metadata { get; private set; } = new SearchDocumentMetadata();

        /// <summary>
        /// The document's text terms, sorted by ordinal comparison; <see cref="TermPostings"/> holds each one's
        /// posting at the same position.
        /// </summary>
        internal string[] TermKeys { get; private set; } = Array.Empty<string>();

        /// <summary>
        /// The postings of <see cref="TermKeys"/>, in the same order.
        /// </summary>
        internal SearchTermPosting[] TermPostings { get; private set; } = Array.Empty<SearchTermPosting>();

        /// <summary>
        /// Number of text terms.
        /// </summary>
        internal int TermCount => TermKeys.Length;

        internal long Bytes { get; set; } = 0;

        /// <summary>
        /// The part of <see cref="Bytes"/> that the text terms account for.
        /// </summary>
        internal long TermBytes { get; set; } = 0;

        /// <summary>
        /// The state of the index's synonyms when the text terms were read (<see cref="MemorySearchIndex.Synonyms"/>).
        /// </summary>
        internal int SynonymsVersion { get; set; } = 0;

        #endregion

        #region Private-Members

        // By SearchFieldDefinition.Index: double[] for a NUMERIC field, string[] for TAG, double[][] for GEO,
        // SearchGeometry[] for GEOSHAPE, double[] for VECTOR, or MissingMarker. Read through the index, which knows
        // each field's type.
        private object?[]? _Slots = null;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Set the text terms (sorted here).
        /// </summary>
        /// <param name="keys">Terms.</param>
        /// <param name="postings">Postings, in the order of the terms.</param>
        internal void SetTerms(string[] keys, SearchTermPosting[] postings)
        {
            if (keys.Length > 1) Array.Sort(keys, postings, StringComparer.Ordinal);
            TermKeys = keys;
            TermPostings = postings;
        }

        /// <summary>
        /// A text term's posting.
        /// </summary>
        /// <param name="term">Term.</param>
        /// <param name="posting">Posting, or null.</param>
        /// <returns>True when the document has the term.</returns>
        internal bool TryGetPosting(string term, out SearchTermPosting? posting)
        {
            int i = TermKeys.Length == 0 ? -1 : Array.BinarySearch(TermKeys, term, StringComparer.Ordinal);
            posting = i >= 0 ? TermPostings[i] : null;
            return i >= 0;
        }

        /// <summary>
        /// Take everything but the text terms from another reading of the same document.
        /// </summary>
        /// <param name="other">The new reading, which is not used any more.</param>
        internal void TakeValues(SearchDocumentEntry other)
        {
            Metadata = other.Metadata;
            _Slots = other._Slots;
        }

        /// <summary>
        /// A field's slot, or null.
        /// </summary>
        /// <param name="index">Field index.</param>
        /// <returns>Slot.</returns>
        internal object? Slot(int index)
        {
            return _Slots != null && index >= 0 && index < _Slots.Length ? _Slots[index] : null;
        }

        /// <summary>
        /// Set a field's slot while the document is built.
        /// </summary>
        /// <param name="index">Field index.</param>
        /// <param name="fieldCount">Number of schema fields.</param>
        /// <param name="value">Slot value.</param>
        internal void SetSlot(int index, int fieldCount, object value)
        {
            if (_Slots == null) _Slots = new object?[Math.Max(fieldCount, index + 1)];
            else if (index >= _Slots.Length) Array.Resize(ref _Slots, Math.Max(fieldCount, index + 1));
            _Slots[index] = value;
        }

        /// <summary>
        /// Every slot set, with its field index, in field order.
        /// </summary>
        /// <returns>Slots.</returns>
        internal IEnumerable<KeyValuePair<int, object>> Slots()
        {
            if (_Slots == null) yield break;
            for (int i = 0; i < _Slots.Length; i++)
            {
                object? s = _Slots[i];
                if (s != null) yield return new KeyValuePair<int, object>(i, s);
            }
        }

        #endregion
    }
}
