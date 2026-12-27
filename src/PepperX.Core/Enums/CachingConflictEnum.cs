namespace PepperX.Core.Enums
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// What an access does to what file protocol clients cache (archive/FILE_PROTOCOLS_PLAN.md FP13): it decides which delegations, oplocks,
    /// and leases are in its way.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum CachingConflictEnum
    {
        /// <summary>
        /// The content is read, so writes that only a client has must arrive first. Clients may go on caching reads.
        /// </summary>
        Read,

        /// <summary>
        /// The content, the attributes, or the name changes, so nothing of the file may stay cached.
        /// </summary>
        Write,

        /// <summary>
        /// Something in the folder changes, so its listing may not stay cached.
        /// </summary>
        Listing
    }
}
