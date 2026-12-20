namespace PepperX.Core.Models
{
    /// <summary>
    /// What would be lost with volumes that do not come back.
    /// </summary>
    public class StorageLoss
    {
        /// <summary>
        /// Shards on them that are not rebuilt elsewhere.
        /// </summary>
        public long Shards { get; set; } = 0;

        /// <summary>
        /// Extents that could not be read any more.
        /// </summary>
        public long Extents { get; set; } = 0;

        /// <summary>
        /// Their size.
        /// </summary>
        public long Bytes { get; set; } = 0;
    }
}
