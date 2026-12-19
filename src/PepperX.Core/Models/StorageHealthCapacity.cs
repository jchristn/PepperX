namespace PepperX.Core.Models
{
    /// <summary>
    /// Space of the cluster.
    /// </summary>
    public class StorageHealthCapacity
    {
        /// <summary>
        /// Size of all volumes.
        /// </summary>
        public long RawTotalBytes { get; set; } = 0;

        /// <summary>
        /// Bytes that shards can still take.
        /// </summary>
        public long RawFreeBytes { get; set; } = 0;

        /// <summary>
        /// Data that the volumes hold with the default policy.
        /// </summary>
        public long UsableTotalBytes { get; set; } = 0;

        /// <summary>
        /// Data that still fits with the default policy.
        /// </summary>
        public long UsableFreeBytes { get; set; } = 0;
    }
}
