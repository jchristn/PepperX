namespace PepperX.Core.Models
{
    /// <summary>
    /// How many files have no row, and their size.
    /// </summary>
    public class OrphanShardTotals
    {
        /// <summary>
        /// Number of files.
        /// </summary>
        public long Count { get; set; } = 0;

        /// <summary>
        /// Their size in bytes.
        /// </summary>
        public long Bytes { get; set; } = 0;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public OrphanShardTotals()
        {
        }
    }
}
