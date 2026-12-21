namespace PepperX.Core.Requests
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// List the objects in a snapshot, in key order (the JSON body of <c>POST .../snapshots/{snapshot}/objects/enumerate</c>).
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class SnapshotObjectListRequest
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
        /// Only keys that start with this prefix, or null.
        /// </summary>
        public string? Prefix { get; set; } = null;

        /// <summary>
        /// List noncurrent versions and delete markers too (newest first within a key). Default false: current objects only.
        /// </summary>
        public bool IncludeVersions { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SnapshotObjectListRequest()
        {
        }

        #endregion
    }
}
