namespace PepperX.Core.Models
{
    using PepperX.Core.Enumeration;

    /// <summary>
    /// Which files without a row to list. Null filters match everything.
    /// </summary>
    public class OrphanShardQuery
    {
        /// <summary>
        /// Page, order, and times. Both apply to the last write of the file.
        /// </summary>
        public EnumerationQuery Page { get; set; } = new EnumerationQuery();

        /// <summary>
        /// Storage node that has the file.
        /// </summary>
        public string? StorageNodeId { get; set; } = null;

        /// <summary>
        /// Volume that has the file.
        /// </summary>
        public string? VolumeId { get; set; } = null;

        /// <summary>
        /// Extent that the file says it belongs to.
        /// </summary>
        public string? ExtentId { get; set; } = null;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public OrphanShardQuery()
        {
        }
    }
}
