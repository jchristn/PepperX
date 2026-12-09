namespace PepperX.Core.DataTypes.Search.Index
{
    /// <summary>
    /// One slot of a <see cref="SearchPostingList"/>: a document id and its posting. A removed document leaves its id
    /// with a null posting, so the slots stay sorted for binary search until the list is compacted.
    /// </summary>
    internal struct SearchPostingSlot
    {
        #region Internal-Members

        /// <summary>
        /// Document id.
        /// </summary>
        internal long DocId;

        /// <summary>
        /// The posting, or null once the document was removed.
        /// </summary>
        internal SearchTermPosting? Posting;

        #endregion
    }
}
