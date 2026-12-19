namespace PepperX.StorageNode.Core.Models
{
    /// <summary>
    /// Where a storage node is. Shards of one extent go to different domains, so that one failure takes at most one of them.
    /// </summary>
    public class FailureDomain
    {
        /// <summary>
        /// Zone, such as a data center or an availability zone.
        /// </summary>
        public string Zone { get; set; } = "default";

        /// <summary>
        /// Rack within the zone.
        /// </summary>
        public string Rack { get; set; } = "default";

        /// <summary>
        /// Machine. Null means the host name of the operating system.
        /// </summary>
        public string? Host { get; set; } = null;
    }
}
