namespace PepperX.Core.Models
{
    /// <summary>
    /// How much data a policy protects.
    /// </summary>
    public class ProtectionCount
    {
        /// <summary>
        /// Extents.
        /// </summary>
        public long Extents { get; set; } = 0;

        /// <summary>
        /// Their size, before copies and parity.
        /// </summary>
        public long Bytes { get; set; } = 0;

        /// <summary>
        /// Extents stored another way than the policy that they should follow says.
        /// </summary>
        public long Outdated { get; set; } = 0;
    }
}
