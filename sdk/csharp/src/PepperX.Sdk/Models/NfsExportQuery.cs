namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// Which NFS exports to list, ordered by name. Null filters match everything.
    /// </summary>
    public class NfsExportQuery
    {
        #region Public-Members

        /// <summary>
        /// Maximum number of results to return. Clamped to the range 1 to 1000. Default 100.
        /// </summary>
        public int MaxResults
        {
            get
            {
                return _MaxResults;
            }
            set
            {
                _MaxResults = Math.Clamp(value, 1, 1000);
            }
        }

        /// <summary>
        /// Number of matching records to skip. Zero or greater. Mutually exclusive with
        /// <see cref="ContinuationToken"/>.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
        public int Skip
        {
            get
            {
                return _Skip;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(Skip), "Skip must be zero or greater.");
                _Skip = value;
            }
        }

        /// <summary>
        /// Continuation token from a previous page.
        /// </summary>
        public string? ContinuationToken { get; set; } = null;

        /// <summary>
        /// Keep only exports of this container (by name).
        /// </summary>
        public string? ContainerName { get; set; } = null;

        /// <summary>
        /// Keep only exports whose name starts with this prefix.
        /// </summary>
        public string? Prefix { get; set; } = null;

        #endregion

        #region Private-Members

        private int _MaxResults = 100;
        private int _Skip = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a default query.
        /// </summary>
        public NfsExportQuery()
        {
        }

        #endregion

        #region Internal-Methods

        internal NfsExportQuery Copy()
        {
            return (NfsExportQuery)MemberwiseClone();
        }

        #endregion
    }
}
