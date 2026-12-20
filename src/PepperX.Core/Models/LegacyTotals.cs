namespace PepperX.Core.Models
{
    /// <summary>
    /// How far the conversion from the old Disk driver has come.
    /// </summary>
    public class LegacyTotals
    {
        /// <summary>
        /// Extents whose row still names the old driver.
        /// </summary>
        public long Extents { get; set; } = 0;

        /// <summary>
        /// Payload bytes of those extents.
        /// </summary>
        public long Bytes { get; set; } = 0;

        /// <summary>
        /// Extents on storage nodes.
        /// </summary>
        public long Converted { get; set; } = 0;
    }
}
