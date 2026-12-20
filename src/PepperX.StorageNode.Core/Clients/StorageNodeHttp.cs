namespace PepperX.StorageNode.Core.Clients
{
    /// <summary>
    /// Routes and headers of the storage node API.
    /// </summary>
    public static class StorageNodeHttp
    {
        /// <summary>
        /// Prefix of every route.
        /// </summary>
        public const string Prefix = "/v1.0";

        /// <summary>
        /// Liveness. The only route without a signature.
        /// </summary>
        public const string HealthPath = Prefix + "/api/health";

        /// <summary>
        /// State of the storage node.
        /// </summary>
        public const string StatusPath = Prefix + "/status";

        /// <summary>
        /// Prefix of the routes of one shard.
        /// </summary>
        public const string ShardsPath = Prefix + "/shards/";

        /// <summary>
        /// Flush.
        /// </summary>
        public const string FlushPath = Prefix + "/flush";

        /// <summary>
        /// Verification.
        /// </summary>
        public const string VerifyPath = Prefix + "/verify";

        /// <summary>
        /// Inventory.
        /// </summary>
        public const string InventoryPath = Prefix + "/inventory";

        /// <summary>
        /// Inventory, with the query in the body.
        /// </summary>
        public const string InventoryEnumeratePath = Prefix + "/inventory/enumerate";

        /// <summary>
        /// Acknowledgement of findings.
        /// </summary>
        public const string AcknowledgePath = Prefix + "/findings/acknowledge";

        /// <summary>
        /// Settings that a controller can change.
        /// </summary>
        public const string SettingsPath = Prefix + "/settings";

        /// <summary>
        /// Header with the extent of a shard.
        /// </summary>
        public const string ExtentIdHeader = "x-pepperx-extent-id";

        /// <summary>
        /// Header with the SHA-256 of a shard's body.
        /// </summary>
        public const string Sha256Header = "x-pepperx-sha256";

        /// <summary>
        /// Header with the index of a shard.
        /// </summary>
        public const string ShardIndexHeader = "x-pepperx-shard-index";

        /// <summary>
        /// Header with the generation of a shard.
        /// </summary>
        public const string GenerationHeader = "x-pepperx-generation";

        /// <summary>
        /// Header with the volume of a shard.
        /// </summary>
        public const string VolumeIdHeader = "x-pepperx-volume-id";

        /// <summary>
        /// Header with the size of a shard's whole body.
        /// </summary>
        public const string ShardBytesHeader = "x-pepperx-shard-bytes";
    }
}
