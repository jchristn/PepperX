namespace PepperX.Core.DataTypes.Search.Index
{
    using System;

    /// <summary>
    /// One inverted-index record of a text term: the document, its weighted frequency, the fields, and the positions.
    /// </summary>
    internal sealed class SearchTermPosting
    {
        #region Internal-Members

        internal long DocId { get; set; } = 0;

        /// <summary>
        /// The document, set when it is indexed, so a query scoring a term's postings needs no lookup by id. The entry and not
        /// its metadata, which a later write replaces while the posting stays.
        /// </summary>
        internal SearchDocumentEntry? Document { get; set; } = null;

        internal int Frequency { get; set; } = 0;

        internal UInt128 FieldMask { get; set; } = UInt128.Zero;

        /// <summary>
        /// The term's positions in the document, in the order they were added. An exact-size array once the document
        /// is built (<see cref="TrimOffsets"/>): one object per posting rather than a list and its array.
        /// </summary>
        internal int[] Offsets
        {
            get
            {
                return _Offsets;
            }
        }

        #endregion

        #region Private-Members

        private int[] _Offsets = Array.Empty<int>();
        private int _OffsetCount = 0;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Add a position while the document is being built.
        /// </summary>
        /// <param name="position">Position.</param>
        internal void AddOffset(int position)
        {
            if (_OffsetCount == _Offsets.Length)
            {
                int[] grown = new int[_Offsets.Length == 0 ? 4 : _Offsets.Length * 2];
                Array.Copy(_Offsets, grown, _OffsetCount);
                _Offsets = grown;
            }
            _Offsets[_OffsetCount++] = position;
        }

        /// <summary>
        /// Shrink the positions to their exact count once the document is built.
        /// </summary>
        internal void TrimOffsets()
        {
            if (_OffsetCount == _Offsets.Length) return;
            if (_OffsetCount == 0)
            {
                _Offsets = Array.Empty<int>();
                return;
            }
            int[] exact = new int[_OffsetCount];
            Array.Copy(_Offsets, exact, _OffsetCount);
            _Offsets = exact;
        }

        #endregion
    }
}
