namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// Paging for a list of snapshot schedules.
    /// </summary>
    public class SnapshotScheduleListRequest
    {
        #region Public-Members

        /// <summary>Page size, 1 to 1000.</summary>
        public int MaxResults { get; set; } = 100;

        /// <summary>Records to skip.</summary>
        public int Skip { get; set; } = 0;

        /// <summary>Token from the previous page, or null.</summary>
        public string? ContinuationToken { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SnapshotScheduleListRequest()
        {
        }

        #endregion
    }
}
