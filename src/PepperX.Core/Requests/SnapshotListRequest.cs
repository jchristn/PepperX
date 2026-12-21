namespace PepperX.Core.Requests
{
    using PepperX.Core.Enums;

    /// <summary>
    /// List a container's snapshots, newest first (the JSON body of <c>POST .../snapshots/enumerate</c>).
    /// </summary>
    public class SnapshotListRequest
    {
        #region Public-Members

        /// <summary>
        /// Page size, 1 to 1000. Default 100.
        /// </summary>
        public int MaxResults { get; set; } = 100;

        /// <summary>
        /// Token from the previous page, or null.
        /// </summary>
        public string? ContinuationToken { get; set; } = null;

        /// <summary>
        /// Records to skip before the page, 0 or more. Default 0.
        /// </summary>
        public int Skip { get; set; } = 0;

        /// <summary>
        /// Only snapshots of this kind, or null for all.
        /// </summary>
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
