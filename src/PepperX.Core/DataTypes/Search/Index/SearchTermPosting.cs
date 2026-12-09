namespace PepperX.Core.DataTypes.Search.Index
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One inverted-index record of a text term: the document, its weighted frequency, the fields, and the positions.
    /// </summary>
    internal sealed class SearchTermPosting
    {
        #region Internal-Members

        internal long DocId { get; set; } = 0;

        /// <summary>
        /// The document's metadata, set when the document is indexed, so a query scoring a term's postings needs no
        /// lookup by id.
        /// </summary>
        internal SearchDocumentMetadata? Document { get; set; } = null;

        internal int Frequency { get; set; } = 0;

        internal UInt128 FieldMask { get; set; } = UInt128.Zero;

        internal List<int> Offsets { get; } = new List<int>();

        #endregion
    }
}
