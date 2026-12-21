namespace PepperX.Core.Requests
{
    using System.Collections.Generic;
    using PepperX.Core.Enums;
    using System.Text.Json.Serialization;

    /// <summary>
    /// List a container's snapshots, newest first (the JSON body of <c>POST .../snapshots/enumerate</c>).
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class SnapshotListRequest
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

        /// <summary>
        /// Only snapshots of this kind, or null for all.
        /// </summary>
        public SnapshotKindEnum? Kind { get; set; } = null;

        /// <summary>
        /// Node-wide listing (<c>POST /v1.0/snapshots/enumerate</c>) only: those of containers with this name, or null.
        /// </summary>
        public string? Container { get; set; } = null;

        /// <summary>
        /// Node-wide listing only: those of these container names (at most 1000), or null.
        /// </summary>
        public List<string>? Containers { get; set; } = null;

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
