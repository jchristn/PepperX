namespace PepperX.Sdk.Models
{
    /// <summary>
    /// What two shards of an extent never share.
    /// </summary>
    public enum FailureDomainLevelEnum
    {
        /// <summary>
        /// A zone.
        /// </summary>
        Zone,

        /// <summary>
        /// A rack.
        /// </summary>
        Rack,

        /// <summary>
        /// A host.
        /// </summary>
        Host
    }
}
