namespace PepperX.Core.Requests
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// List a container's snapshot schedules by name (the JSON body of <c>POST .../snapshot-schedules/enumerate</c>).
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class SnapshotScheduleListRequest
    {
        #region Public-Members

        /// <summary>
        /// Page size, at least 1; more than 1000 is read as 1000. Default 100.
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
