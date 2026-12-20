namespace PepperX.StorageNode.Core.Enums
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// How an extent is spread over its shards.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum ShardSchemeEnum
    {
        /// <summary>
        /// Every shard is a full copy.
        /// </summary>
        Replication,

        /// <summary>
        /// Data shards hold parts of the payload, and parity shards can stand in for lost ones.
        /// </summary>
        ErasureCoding
    }
}
