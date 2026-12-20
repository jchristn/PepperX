namespace PepperX.StorageNode.Core.Volumes
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The file <c>volume.json</c> at the root of a disk volume. It says whose volume this is, and which volumes its storage node has, so
    /// that a disk that did not mount is noticed.
    /// </summary>
    public class VolumeLabel
    {
        /// <summary>
        /// Version of the shard format on the volume.
        /// </summary>
        public int FormatVersion { get; set; } = StorageNodeConstants.FormatVersion;

        /// <summary>
        /// Storage node that the volume belongs to.
        /// </summary>
        public string StorageNodeId { get; set; } = String.Empty;

        /// <summary>
        /// Identifier of the volume.
        /// </summary>
        public string VolumeId { get; set; } = String.Empty;

        /// <summary>
        /// Every volume of the storage node, this one included.
        /// </summary>
        public List<string> Volumes { get; set; } = new List<string>();

        /// <summary>
        /// When the volume was set up, in UTC.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// When the last complete scrub of the volume ended, in UTC. Null when there was none.
        /// </summary>
        public DateTime? LastScrubUtc { get; set; } = null;
    }
}
