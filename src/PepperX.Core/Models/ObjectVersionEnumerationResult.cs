namespace PepperX.Core.Models
{
    using System.Collections.Generic;

    /// <summary>
    /// One page of a container's versions (<c>ListObjectVersions</c>): the versions and delete markers in key order,
    /// newest first within a key, the common prefixes a delimiter rolled up, and the markers that continue the
    /// listing. Member order is fixed with <see cref="Versions"/> last.
    /// </summary>
    public class ObjectVersionEnumerationResult
    {
        #region Public-Members

        /// <summary>
        /// The prefix the page was filtered by, or null.
        /// </summary>
        public string? Prefix { get; set; } = null;

        /// <summary>
        /// The delimiter the page was grouped by, or null.
        /// </summary>
        public string? Delimiter { get; set; } = null;

        /// <summary>
        /// The key marker the page started after, or null.
        /// </summary>
        public string? KeyMarker { get; set; } = null;

        /// <summary>
        /// The version ID marker the page started after, or null.
        /// </summary>
        public string? VersionIdMarker { get; set; } = null;

        /// <summary>
        /// The page size that applied (1 to 1,000).
        /// </summary>
        public int MaxResults { get; set; } = ObjectVersionEnumerationQuery.MaxPageSize;

        /// <summary>
        /// True when more entries follow; continue with <see cref="NextKeyMarker"/> and <see cref="NextVersionIdMarker"/>.
        /// </summary>
        public bool IsTruncated { get; set; } = false;

        /// <summary>
        /// When <see cref="IsTruncated"/>, the key marker of the next page (the last key, or the last common prefix,
        /// of this page); otherwise null.
        /// </summary>
        public string? NextKeyMarker { get; set; } = null;

        /// <summary>
        /// When <see cref="IsTruncated"/> and the page ended on a version, the version ID marker of the next page;
        /// otherwise null.
        /// </summary>
        public string? NextVersionIdMarker { get; set; } = null;

        /// <summary>
        /// Common prefixes rolled up by <see cref="Delimiter"/>, in key order. Never null.
        /// </summary>
        public List<string> CommonPrefixes
        {
            get
            {
                return _CommonPrefixes;
            }
            set
            {
                _CommonPrefixes = value ?? new List<string>();
            }
        }

        /// <summary>
        /// The versions and delete markers of the page, in key order and newest first within a key. Never null.
        /// </summary>
        public List<ObjectVersion> Versions
        {
            get
            {
                return _Versions;
            }
            set
            {
                _Versions = value ?? new List<ObjectVersion>();
            }
        }

        #endregion

        #region Private-Members

        private List<string> _CommonPrefixes = new List<string>();
        private List<ObjectVersion> _Versions = new List<ObjectVersion>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty page.
        /// </summary>
        public ObjectVersionEnumerationResult()
        {
        }

        #endregion
    }
}
