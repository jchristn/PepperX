namespace PepperX.Core.Models
{
    using System.Collections.Generic;

    /// <summary>
    /// Everything that a controller needs to choose where shards go.
    /// </summary>
    public class StorageClusterState
    {
        /// <summary>
        /// Storage nodes, the retired ones included.
        /// </summary>
        public List<StorageNodeRow> StorageNodes { get; set; } = new List<StorageNodeRow>();

        /// <summary>
        /// Volumes, the retired ones included.
        /// </summary>
        public List<StorageVolumeRecord> Volumes { get; set; } = new List<StorageVolumeRecord>();

        /// <summary>
        /// Protection policies.
        /// </summary>
        public List<ProtectionPolicy> Policies { get; set; } = new List<ProtectionPolicy>();

        /// <summary>
        /// Containers that do not simply use the default.
        /// </summary>
        public List<ContainerProtectionRow> Containers { get; set; } = new List<ContainerProtectionRow>();
    }
}
