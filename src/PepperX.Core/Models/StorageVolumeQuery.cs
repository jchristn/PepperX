namespace PepperX.Core.Models
{
    using System.Text.Json.Serialization;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.StorageNode.Core.Enums;

    /// <summary>
    /// Which volumes to list. Retired ones are left out unless asked for. Null filters match everything.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class StorageVolumeQuery : EnumerationQuery
    {
        /// <summary>
        /// Storage node.
        /// </summary>
        public string? StorageNodeId { get; set; } = null;

        /// <summary>
        /// State that operators set.
        /// </summary>
        public StorageVolumeStateEnum? State { get; set; } = null;

        /// <summary>
        /// Health that its storage node measured.
        /// </summary>
        public VolumeHealthEnum? Health { get; set; } = null;

        /// <summary>
        /// Only volumes that are at least this full.
        /// </summary>
        public double? MinFillPercent { get; set; } = null;

        /// <summary>
        /// List the fullest first, instead of by Ordering.
        /// </summary>
        public bool FullestFirst { get; set; } = false;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public StorageVolumeQuery()
        {
        }
    }
}
