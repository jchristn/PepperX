namespace PepperX.StorageNode.Core
{
    /// <summary>
    /// Values fixed by the shard format and the protocol between controllers and storage nodes.
    /// </summary>
    public static class StorageNodeConstants
    {
        /// <summary>
        /// Version of the protocol between controllers and storage nodes. A controller and a storage node work together when the major number is equal and the minor numbers differ by one at most.
        /// </summary>
        public const string ProtocolVersion = "1.0";

        /// <summary>
        /// Version of the shard file format.
        /// </summary>
        public const int FormatVersion = 1;

        /// <summary>
        /// Media type of a framed shard.
        /// </summary>
        public const string ShardMediaType = "application/vnd.pepperx.shard";

        /// <summary>
        /// Default port of a storage node.
        /// </summary>
        public const int DefaultPort = 8010;

        /// <summary>
        /// Largest chunk, in bytes. A frame with more data is refused.
        /// </summary>
        public const int MaxChunkBytes = 16777216;

        /// <summary>
        /// Smallest chunk size a policy can have, in bytes.
        /// </summary>
        public const int MinChunkBytes = 65536;

        /// <summary>
        /// Largest head or trailer, in bytes. It holds the extent header with its metadata object.
        /// </summary>
        public const int MaxMetadataBytes = 83886080;

        /// <summary>
        /// Largest head, in bytes.
        /// </summary>
        public const int MaxHeadBytes = 65536;

        /// <summary>
        /// Most shards that one flush or verification names, and most findings that one acknowledgement does.
        /// </summary>
        public const int MaxShardsPerRequest = 1000;

        /// <summary>
        /// Smallest length of a cluster key.
        /// </summary>
        public const int MinClusterKeyLength = 32;

        /// <summary>
        /// Largest length of a cluster key.
        /// </summary>
        public const int MaxClusterKeyLength = 512;

        /// <summary>
        /// Prefix of a finding identifier.
        /// </summary>
        public const string FindingIdPrefix = "fnd_";

        /// <summary>
        /// Extension of a shard file.
        /// </summary>
        public const string ShardExtension = ".pxs";

        /// <summary>
        /// Prefix of a storage node identifier.
        /// </summary>
        public const string StorageNodeIdPrefix = "stn_";

        /// <summary>
        /// Prefix of a volume identifier.
        /// </summary>
        public const string VolumeIdPrefix = "vol_";
    }
}
