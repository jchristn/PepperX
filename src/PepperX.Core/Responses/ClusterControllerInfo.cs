namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// What only a controller has to say about itself.
    /// </summary>
    public class ClusterControllerInfo
    {
        /// <summary>
        /// When it started.
        /// </summary>
        public DateTime StartedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Time since its last sign of life.
        /// </summary>
        public double HeartbeatAgeSeconds { get; set; } = 0;

        /// <summary>
        /// Whether it takes part in repair, drains, and rebalancing.
        /// </summary>
        public bool RunBackgroundJobs { get; set; } = false;

        /// <summary>
        /// Protocols that it listens on.
        /// </summary>
        public List<string> Protocols { get; set; } = new List<string>();

        /// <summary>
        /// Storage node that it runs itself, or null.
        /// </summary>
        public string? InProcessStorageNodeId { get; set; } = null;

        /// <summary>
        /// The settings for storage nodes and repair that this controller uses, by name. They should be the same on every controller.
        /// </summary>
        public Dictionary<string, long> StorageSettings { get; set; } = new Dictionary<string, long>();
    }
}
