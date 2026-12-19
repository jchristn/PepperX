namespace PepperX.StorageNode.Core.Enums
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// What a scrub or a read found wrong with a shard.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum FindingKindEnum
    {
        /// <summary>
        /// A checksum does not match.
        /// </summary>
        Corrupt,

        /// <summary>
        /// The disk does not give the bytes.
        /// </summary>
        Unreadable,

        /// <summary>
        /// The file is gone.
        /// </summary>
        Missing
    }
}
