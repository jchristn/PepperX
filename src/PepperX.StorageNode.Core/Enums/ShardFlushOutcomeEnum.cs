namespace PepperX.StorageNode.Core.Enums
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// Outcome of a flush of one shard.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum ShardFlushOutcomeEnum
    {
        /// <summary>
        /// The shard is on disk.
        /// </summary>
        Flushed,

        /// <summary>
        /// The storage node does not have the shard.
        /// </summary>
        Missing,

        /// <summary>
        /// The shard may not be on disk, or the storage node did not write it since it started.
        /// </summary>
        Failed
    }
}
