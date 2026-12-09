namespace PepperX.Sdk.Warden
{
    using System;

    /// <summary>
    /// Paging, ordering, and search for a Warden collection. Properties left null are not sent and take the server's
    /// defaults (100 results, newest first).
    /// </summary>
    public class WardenEnumerationQuery
    {
        #region Public-Members

        /// <summary>
        /// Page size. Default null (the server's default, 100). Minimum 1, maximum 1000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is below 1 or above 1000.</exception>
        public int? MaxResults
        {
            get
            {
                return _MaxResults;
            }
            set
            {
                if (value != null && (value.Value < 1 || value.Value > 1000)) throw new ArgumentOutOfRangeException(nameof(MaxResults), "MaxResults must be 1 to 1000.");
                _MaxResults = value;
            }
        }

        /// <summary>
        /// Records to skip. Default null (none). Minimum 0.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
        public int? Skip
        {
            get
            {
                return _Skip;
            }
            set
            {
                if (value != null && value.Value < 0) throw new ArgumentOutOfRangeException(nameof(Skip), "Skip must not be negative.");
                _Skip = value;
            }
        }

        /// <summary>
        /// Continuation token from the previous page, or null for the first page.
        /// </summary>
        public string? ContinuationToken { get; set; } = null;

        /// <summary>
        /// Ordering, or null for the server's default (newest first).
        /// </summary>
        public WardenEnumerationOrderEnum? Ordering { get; set; } = null;

        /// <summary>
        /// Only records created after this time (UTC). Sent by enumerate only.
        /// </summary>
        public DateTime? CreatedAfterUtc { get; set; } = null;

        /// <summary>
        /// Only records created before this time (UTC). Sent by enumerate only.
        /// </summary>
        public DateTime? CreatedBeforeUtc { get; set; } = null;

        /// <summary>
        /// Case-insensitive search text, or null.
        /// </summary>
        public string? Search { get; set; } = null;

        #endregion

        #region Private-Members

        private int? _MaxResults = null;
        private int? _Skip = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenEnumerationQuery()
        {
        }

        #endregion
    }
}
