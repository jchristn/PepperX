namespace PepperX.Sdk.Models
{
    /// <summary>
    /// A page of a folder listing: <see cref="EnumerationQuery.MaxResults"/> (1 to 1000),
    /// <see cref="EnumerationQuery.ContinuationToken"/>, <see cref="EnumerationQuery.Skip"/> (accepted, not stable),
    /// <see cref="EnumerationQuery.Prefix"/> on names, and <see cref="IncludeAttributes"/>. A folder lists in the byte order of
    /// its names: <see cref="EnumerationQuery.Ordering"/> is <c>KeyAscending</c>, and the server refuses any other. The other
    /// filters of <see cref="EnumerationQuery"/> do not apply to a folder.
    /// </summary>
    public class FileEntryQuery : EnumerationQuery
    {
        #region Public-Members

        /// <summary>
        /// True adds each entry's <see cref="FileEntry.Attributes"/>.
        /// </summary>
        public bool IncludeAttributes { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the object.
        /// </summary>
        public FileEntryQuery()
        {
            Ordering = EnumerationOrderEnum.KeyAscending;
        }

        #endregion
    }
}
