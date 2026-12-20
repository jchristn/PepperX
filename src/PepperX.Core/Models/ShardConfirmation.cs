namespace PepperX.Core.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// What became of the shards of one extent.
    /// </summary>
    public class ShardConfirmation
    {
        /// <summary>
        /// Extent.
        /// </summary>
        public string ExtentId { get; set; } = String.Empty;

        /// <summary>
        /// Size of the extent.
        /// </summary>
        public long ExtentSizeBytes { get; set; } = 0;

        /// <summary>
        /// SHA-256 of the extent, hexadecimal.
        /// </summary>
        public string ExtentSha256 { get; set; } = String.Empty;

        /// <summary>
        /// Its shards.
        /// </summary>
        public List<ShardResult> Shards { get; set; } = new List<ShardResult>();
    }
}
