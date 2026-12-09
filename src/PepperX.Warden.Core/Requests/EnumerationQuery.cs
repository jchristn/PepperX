namespace PepperX.Warden.Core.Requests
{
    using System;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// Paging, ordering, and common filters for every collection (<c>BACKEND_ARCHITECTURE.md</c>, EnumerationQuery).
    /// </summary>
    public class EnumerationQuery
    {
        /// <summary>
        /// Page size. Default 100; clamped to 1 to 1000. There is no value that means "all".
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
        /// Records to skip (offset paging). Default 0; negative becomes 0. Ignored when
        /// <see cref="ContinuationToken"/> is set.
        /// </summary>
        public int Skip
        {
            get
            {
                return _Skip;
            }
            set
            {
                _Skip = value < 0 ? 0 : value;
            }
        }

        /// <summary>
        /// Opaque keyset token copied from the previous result. Null for the first page.
        /// </summary>
        public string? ContinuationToken { get; set; } = null;

        /// <summary>
        /// Ordering. Default <see cref="EnumerationOrderEnum.CreatedDescending"/>.
        /// </summary>
        public EnumerationOrderEnum Ordering { get; set; } = EnumerationOrderEnum.CreatedDescending;

        /// <summary>
        /// Only records created after this UTC time. Null for no bound.
        /// </summary>
        public DateTime? CreatedAfterUtc { get; set; } = null;

        /// <summary>
        /// Only records created before this UTC time. Null for no bound.
        /// </summary>
        public DateTime? CreatedBeforeUtc { get; set; } = null;

        /// <summary>
        /// Case-insensitive substring filter over the resource's searchable fields. Null or empty for none.
        /// </summary>
        public string? Search { get; set; } = null;

        private int _MaxResults = 100;
        private int _Skip = 0;
    }
}
