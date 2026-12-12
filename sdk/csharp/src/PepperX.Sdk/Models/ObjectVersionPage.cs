namespace PepperX.Sdk.Models
{
    using System.Collections.Generic;

    /// <summary>
    /// One page of a container's object versions and delete markers, in key order (the byte order of the UTF-8 key) and
    /// newest first within a key.
    /// </summary>
    public class ObjectVersionPage
    {
        #region Public-Members

        /// <summary>The prefix the page was listed with, or null.</summary>
        public string? Prefix { get; set; } = null;

        /// <summary>The delimiter the page was listed with, or null.</summary>
        public string? Delimiter { get; set; } = null;

        /// <summary>The key marker the page was listed with, or null.</summary>
        public string? KeyMarker { get; set; } = null;

        /// <summary>The version ID marker the page was listed with, or null.</summary>
        public string? VersionIdMarker { get; set; } = null;

        /// <summary>The key marker for the next page, or null when <see cref="IsTruncated"/> is false.</summary>
        public string? NextKeyMarker { get; set; } = null;

        /// <summary>The version ID marker for the next page, or null.</summary>
        public string? NextVersionIdMarker { get; set; } = null;

        /// <summary>The page size in effect.</summary>
        public int MaxResults { get; set; } = 1000;

        /// <summary>True when more versions follow this page.</summary>
        public bool IsTruncated { get; set; } = false;

        /// <summary>Keys rolled up by the delimiter. Never null.</summary>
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

        /// <summary>The versions and delete markers. Never null.</summary>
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
        public ObjectVersionPage()
        {
        }

        #endregion
    }
}
