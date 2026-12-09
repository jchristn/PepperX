namespace PepperX.Sdk.Warden
{
    using System.Collections.Generic;

    /// <summary>
    /// One page of a Warden collection. Pass <see cref="ContinuationToken"/> back in the next query to read the next page;
    /// <see cref="EndOfResults"/> is true on the last page.
    /// </summary>
    /// <typeparam name="T">Record type.</typeparam>
    public class WardenEnumerationResult<T>
    {
        #region Public-Members

        /// <summary>
        /// Whether the enumeration succeeded.
        /// </summary>
        public bool Success { get; set; } = true;

        /// <summary>
        /// Page size the server applied.
        /// </summary>
        public int MaxResults { get; set; } = 0;

        /// <summary>
        /// Records skipped.
        /// </summary>
        public int Skip { get; set; } = 0;

        /// <summary>
        /// Token for the next page, or null on the last page.
        /// </summary>
        public string? ContinuationToken { get; set; } = null;

        /// <summary>
        /// Whether this is the last page.
        /// </summary>
        public bool EndOfResults { get; set; } = true;

        /// <summary>
        /// Records matching the query.
        /// </summary>
        public long TotalRecords { get; set; } = 0;

        /// <summary>
        /// Records after this page.
        /// </summary>
        public long RecordsRemaining { get; set; } = 0;

        /// <summary>
        /// Server time spent, in milliseconds.
        /// </summary>
        public double TotalMs { get; set; } = 0;

        /// <summary>
        /// Records on this page. Never null.
        /// </summary>
        public List<T> Objects
        {
            get
            {
                return _Objects;
            }
            set
            {
                _Objects = value ?? new List<T>();
            }
        }

        #endregion

        #region Private-Members

        private List<T> _Objects = new List<T>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenEnumerationResult()
        {
        }

        #endregion
    }
}
