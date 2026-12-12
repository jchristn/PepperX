namespace PepperX.Core.Models
{
    using System;

    /// <summary>
    /// A request for one page of a container's versions (<c>ListObjectVersions</c>): keys in byte order of their
    /// UTF-8 encoding (as <c>ListObjects</c>), newest version first within a key, with S3 prefix, delimiter, and
    /// key and version ID markers. Not thread-safe.
    /// </summary>
    public class ObjectVersionEnumerationQuery
    {
        #region Public-Members

        /// <summary>
        /// Largest accepted <see cref="MaxResults"/>: 1,000.
        /// </summary>
        public const int MaxPageSize = 1000;

        /// <summary>
        /// Only keys that start with this prefix. Null or empty for every key.
        /// </summary>
        public string? Prefix { get; set; } = null;

        /// <summary>
        /// Group keys that contain this delimiter after the <see cref="Prefix"/> into common prefixes (up to and
        /// including the first delimiter). Null or empty for no grouping.
        /// </summary>
        public string? Delimiter { get; set; } = null;

        /// <summary>
        /// Start after this key. With <see cref="VersionIdMarker"/>, start after that version of this key instead (the
        /// remaining older versions of the key come first). Null to start at the first key.
        /// </summary>
        public string? KeyMarker { get; set; } = null;

        /// <summary>
        /// With <see cref="KeyMarker"/>, the version of that key the previous page ended on. Null to start after the
        /// whole key.
        /// </summary>
        public string? VersionIdMarker { get; set; } = null;

        /// <summary>
        /// Most entries (versions, delete markers, and common prefixes together) in one page. Clamped to 1 to 1,000.
        /// Default 1,000.
        /// </summary>
        public int MaxResults
        {
            get
            {
                return _MaxResults;
            }
            set
            {
                _MaxResults = Math.Clamp(value, 1, MaxPageSize);
            }
        }

        #endregion

        #region Private-Members

        private int _MaxResults = MaxPageSize;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a query for the first page of every version.
        /// </summary>
        public ObjectVersionEnumerationQuery()
        {
        }

        #endregion
    }
}
