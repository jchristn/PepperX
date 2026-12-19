namespace PepperX.StorageNode.Core.Enums
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// Why a storage node refused or failed a request.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum StorageNodeErrorEnum
    {
        /// <summary>
        /// The request is malformed.
        /// </summary>
        BadRequest,

        /// <summary>
        /// A frame is malformed, out of order, or damaged.
        /// </summary>
        InvalidFrame,

        /// <summary>
        /// A chunk or digest does not match. Nothing was stored.
        /// </summary>
        ChecksumMismatch,

        /// <summary>
        /// The signature is missing or wrong.
        /// </summary>
        NotAuthorized,

        /// <summary>
        /// The shard is not on this storage node.
        /// </summary>
        NotFound,

        /// <summary>
        /// The shard exists already. Shards are never overwritten.
        /// </summary>
        Conflict,

        /// <summary>
        /// The request is meant for another storage node.
        /// </summary>
        WrongStorageNode,

        /// <summary>
        /// The protocol or format versions are too far apart.
        /// </summary>
        ProtocolMismatch,

        /// <summary>
        /// The range starts after the end of the shard.
        /// </summary>
        RangeNotSatisfiable,

        /// <summary>
        /// The content type is not that of a shard.
        /// </summary>
        UnsupportedMediaType,

        /// <summary>
        /// The storage node has as many requests in progress as it takes.
        /// </summary>
        TooManyRequests,

        /// <summary>
        /// The shard is damaged.
        /// </summary>
        ShardCorrupt,

        /// <summary>
        /// The storage node failed.
        /// </summary>
        InternalError,

        /// <summary>
        /// The volume cannot take writes.
        /// </summary>
        VolumeReadOnly,

        /// <summary>
        /// The volume has no space left.
        /// </summary>
        InsufficientStorage,

        /// <summary>
        /// The inventory is still being built after a start.
        /// </summary>
        InventoryNotReady,

        /// <summary>
        /// The storage node did not answer. Never sent by a storage node.
        /// </summary>
        Unavailable
    }
}
