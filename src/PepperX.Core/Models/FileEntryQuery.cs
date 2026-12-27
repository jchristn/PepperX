namespace PepperX.Core.Models
{
    using System.Text.Json.Serialization;
    using PepperX.Core.Enumeration;

    /// <summary>
    /// Which names of a folder to list (<c>GET .../entries</c>, <c>POST .../entries/enumerate</c>). <c>Prefix</c> filters names;
    /// <c>ContinuationToken</c> resumes after the last name of the previous page and is stable while the folder changes;
    /// <c>Skip</c> is accepted and is not stable. Names come in byte order: <c>Ordering</c> is <c>KeyAscending</c>, the default
    /// here, and any other value is refused.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class FileEntryQuery : EnumerationQuery
    {
        #region Public-Members

        /// <summary>
        /// Add each entry's attributes (file attributes, size, link target, value type).
        /// </summary>
        public bool IncludeAttributes { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileEntryQuery()
        {
            Ordering = EnumerationOrderEnum.KeyAscending;
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// The token of a folder listing is the last name, so it continues name order.
        /// </summary>
        private protected override bool TokenContinuesKeyOrder
        {
            get
            {
                return true;
            }
        }

        #endregion
    }
}
