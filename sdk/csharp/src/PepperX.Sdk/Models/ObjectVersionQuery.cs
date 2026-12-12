namespace PepperX.Sdk.Models
{
    /// <summary>
    /// Query for one page of a container's object versions and delete markers. Every field is optional. To page, set
    /// <see cref="KeyMarker"/> and <see cref="VersionIdMarker"/> to the previous page's
    /// <see cref="ObjectVersionPage.NextKeyMarker"/> and <see cref="ObjectVersionPage.NextVersionIdMarker"/>.
    /// </summary>
    public class ObjectVersionQuery
    {
        #region Public-Members

        /// <summary>Only keys that start with this prefix, or null.</summary>
        public string? Prefix { get; set; } = null;

        /// <summary>Roll keys up to the first delimiter after the prefix into
        /// <see cref="ObjectVersionPage.CommonPrefixes"/>, or null.</summary>
        public string? Delimiter { get; set; } = null;

        /// <summary>Start after this key (with <see cref="VersionIdMarker"/>, after that version of it), or null.</summary>
        public string? KeyMarker { get; set; } = null;

        /// <summary>Start after this version of <see cref="KeyMarker"/>; needs <see cref="KeyMarker"/>.</summary>
        public string? VersionIdMarker { get; set; } = null;

        /// <summary>Page size, 1 to 1000 (versions and common prefixes together), or null for the server default of
        /// 1000.</summary>
        public int? MaxResults { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a query for the first page of every version.
        /// </summary>
        public ObjectVersionQuery()
        {
        }

        #endregion
    }
}
