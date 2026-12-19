namespace PepperX.Core.Settings
{
    using System.Collections.Generic;
    using PepperX.StorageNode.Core.Models;
    using PepperX.StorageNode.Core.Settings;

    /// <summary>
    /// The storage node that runs inside a controller.
    /// </summary>
    public class InProcessStorageNodeSettings
    {
        /// <summary>
        /// Identifier. Null: it is generated on the first start, and then read from the label of the volume.
        /// </summary>
        public string? StorageNodeId { get; set; } = null;

        /// <summary>
        /// Where it keeps shards.
        /// </summary>
        public List<StorageVolumeSettings> Volumes { get; set; } = new List<StorageVolumeSettings> { new StorageVolumeSettings() };

        /// <summary>
        /// Where it is.
        /// </summary>
        public FailureDomain FailureDomain { get; set; } = new FailureDomain();

        /// <summary>
        /// How it looks for damage.
        /// </summary>
        public StorageScrubSettings Scrub { get; set; } = new StorageScrubSettings();
    }
}
