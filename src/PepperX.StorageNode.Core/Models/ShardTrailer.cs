namespace PepperX.StorageNode.Core.Models
{
    using System;
    using System.Text.Json;

    /// <summary>
    /// What is known about a shard only once its extent has been read to the end. Every shard of an extent has the same trailer, so any
    /// one of them is enough to describe the extent.
    /// </summary>
    public class ShardTrailer
    {
        /// <summary>
        /// Size of the whole extent, in bytes.
        /// </summary>
        public long ExtentSizeBytes { get; set; } = 0;

        /// <summary>
        /// SHA-256 of the whole extent, lowercase hexadecimal.
        /// </summary>
        public string ExtentSha256 { get; set; } = String.Empty;

        /// <summary>
        /// MD5 of the whole extent, lowercase hexadecimal.
        /// </summary>
        public string ExtentMd5 { get; set; } = String.Empty;

        /// <summary>
        /// The extent header (key, labels, tags, metadata), which storage nodes store and do not interpret. Null for a system extent.
        /// </summary>
        public JsonElement? Header { get; set; } = null;
    }
}
