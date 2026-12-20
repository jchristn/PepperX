namespace PepperX.Core.Requests
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// Which files without a database row to delete.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class OrphanPurgeRequest
    {
        /// <summary>
        /// Storage node, or null for all of them.
        /// </summary>
        public string? StorageNodeId { get; set; } = null;

        /// <summary>
        /// Only files last written longer ago. Required.
        /// </summary>
        public int? OlderThanHours { get; set; } = null;

        /// <summary>
        /// Must be true. Otherwise nothing is deleted, and the answer says how many files there are.
        /// </summary>
        public bool Confirm { get; set; } = false;
    }
}
