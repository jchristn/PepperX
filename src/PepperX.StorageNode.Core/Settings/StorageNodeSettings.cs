namespace PepperX.StorageNode.Core.Settings
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Models;

    /// <summary>
    /// Settings of a storage node.
    /// </summary>
    public class StorageNodeSettings
    {
        /// <summary>
        /// When the settings were created, in UTC.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Logging.
        /// </summary>
        public StorageNodeLoggingSettings Logging { get; set; } = new StorageNodeLoggingSettings();

        /// <summary>
        /// Identifier. Null means the one in the labels of the volumes, or a new one when they have none.
        /// </summary>
        public string? StorageNodeId { get; set; } = null;

        /// <summary>
        /// Listener.
        /// </summary>
        public StorageNodeRestSettings Rest { get; set; } = new StorageNodeRestSettings();

        /// <summary>
        /// Keys.
        /// </summary>
        public StorageNodeAuthSettings Auth { get; set; } = new StorageNodeAuthSettings();

        /// <summary>
        /// Where the storage node is.
        /// </summary>
        public FailureDomain FailureDomain { get; set; } = new FailureDomain();

        /// <summary>
        /// Where shards are kept.
        /// </summary>
        public StorageBackendEnum Backend { get; set; } = StorageBackendEnum.Disk;

        /// <summary>
        /// Volumes, 1 to 64. Ignored by the Memory backend.
        /// </summary>
        [JsonObjectCreationHandling(JsonObjectCreationHandling.Replace)]
        public List<StorageVolumeSettings> Volumes { get; set; } = new List<StorageVolumeSettings> { new StorageVolumeSettings() };

        /// <summary>
        /// Limits of the Memory backend.
        /// </summary>
        public StorageNodeMemorySettings Memory { get; set; } = new StorageNodeMemorySettings();

        /// <summary>
        /// Scrub.
        /// </summary>
        public StorageScrubSettings Scrub { get; set; } = new StorageScrubSettings();

        /// <summary>
        /// Whether small shards go through a journal on each volume, where the system can do that safely: Linux 5.8 or later with ext4, XFS, or Btrfs. Default true. A change takes effect at
        /// the next start, which writes back whatever a journal still has.
        /// </summary>
        public bool SmallWriteJournal
        {
            get
            {
                return Journal.IsEnabled;
            }
            set
            {
                Journal.IsEnabled = value;
            }
        }

        /// <summary>
        /// More about the journal, for tests.
        /// </summary>
        internal PepperX.StorageNode.Core.Volumes.JournalOptions Journal { get; } = new PepperX.StorageNode.Core.Volumes.JournalOptions();

        /// <summary>
        /// Telemetry.
        /// </summary>
        public StorageNodeTelemetrySettings Telemetry { get; set; } = new StorageNodeTelemetrySettings();
    }
}
