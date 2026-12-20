namespace PepperX.Sdk.Models
{
    /// <summary>
    /// Whether a volume can be used.
    /// </summary>
    public enum VolumeHealthEnum
    {
        /// <summary>
        /// Reads and writes work.
        /// </summary>
        Healthy,

        /// <summary>
        /// A write failed. The volume still serves reads.
        /// </summary>
        ReadOnly,

        /// <summary>
        /// The volume cannot be used.
        /// </summary>
        Failed
    }
}
