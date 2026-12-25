namespace PepperX.Core.Enums
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// Kind of a caching grant taken through the filesystem state routes.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum FileGrantKindEnum
    {
        /// <summary>
        /// A read delegation: the client caches reads until it is recalled.
        /// </summary>
        ReadDelegation,

        /// <summary>
        /// A write delegation: the client caches reads and writes until it is recalled.
        /// </summary>
        WriteDelegation
    }
}
