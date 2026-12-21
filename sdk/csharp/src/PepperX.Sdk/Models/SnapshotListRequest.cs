namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// Paging and filters for a list of snapshots.
    /// </summary>
    public class SnapshotListRequest
    {
        #region Public-Members

        /// <summary>Page size, 1 to 1000.</summary>
        public int MaxResults { get; set; } = 100;

        /// <summary>Records to skip.</summary>
        public int Skip { get; set; } = 0;

        /// <summary>Token from the previous page, or null.</summary>
        public string? ContinuationToken { get; set; } = null;

        /// <summary>Only snapshots of this kind, or null for all.</summary>
        public SnapshotKindEnum? Kind { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SnapshotListRequest()
        {
        }

        #endregion
    }
}
