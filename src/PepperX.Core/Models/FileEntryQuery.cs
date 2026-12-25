namespace PepperX.Core.Models
{
    using System.Text.Json.Serialization;
    using PepperX.Core.Enumeration;

    /// <summary>
    /// Which names of a folder to list (<c>GET .../entries</c>, <c>POST .../entries/enumerate</c>). <c>Prefix</c> filters names;
    /// <c>ContinuationToken</c> resumes after the last name of the previous page and is stable while the folder changes;
    /// <c>Skip</c> is accepted and is not stable.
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
        }

        #endregion
    }
}
