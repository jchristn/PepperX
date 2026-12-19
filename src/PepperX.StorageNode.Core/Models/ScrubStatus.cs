namespace PepperX.StorageNode.Core.Models
{
    using System;

    /// <summary>
    /// Progress of the scrub of a volume.
    /// </summary>
    public class ScrubStatus
    {
        /// <summary>
        /// When the running scrub started, in UTC. Null when none runs.
        /// </summary>
        public DateTime? StartedUtc { get; set; } = null;

        /// <summary>
        /// When the last complete scrub ended, in UTC. Null when there was none.
        /// </summary>
        public DateTime? CompletedUtc { get; set; } = null;

        /// <summary>
        /// Bytes that the running scrub has read.
        /// </summary>
        public long BytesVerified { get; set; } = 0;

        /// <summary>
        /// Bytes of shards on the volume.
        /// </summary>
        public long BytesTotal { get; set; } = 0;
    }
}
