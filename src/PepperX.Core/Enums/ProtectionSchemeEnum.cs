namespace PepperX.Core.Enums
{
    /// <summary>
    /// How a protection policy keeps extents safe.
    /// </summary>
    public enum ProtectionSchemeEnum
    {
        /// <summary>
        /// Whole copies.
        /// </summary>
        Replication,

        /// <summary>
        /// Data shards and parity shards.
        /// </summary>
        ErasureCoding
    }
}
