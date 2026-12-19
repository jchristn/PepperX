namespace PepperX.Core.Storage.Distributed
{
    using System;
    using System.IO.Hashing;
    using System.Text;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.StorageNode.Core.Enums;

    /// <summary>
    /// A volume in one view of the topology.
    /// </summary>
    public sealed class TopologyVolume
    {
        /// <summary>
        /// What the database says.
        /// </summary>
        public StorageVolumeRecord Record { get; }

        /// <summary>
        /// Storage node that has it.
        /// </summary>
        public TopologyNode Node { get; }

        /// <summary>
        /// Identifier.
        /// </summary>
        public string Id => Record.Id;

        /// <summary>
        /// Whether its shards can be asked for.
        /// </summary>
        public bool IsReadable => Node.IsReadable && Record.Health != VolumeHealthEnum.Failed && Record.State != StorageVolumeStateEnum.Retired;

        /// <summary>
        /// Whether it takes new shards.
        /// </summary>
        public bool IsWritable => Node.IsWritable && Record.Health == VolumeHealthEnum.Healthy && Record.State == StorageVolumeStateEnum.Active;

        internal ulong Hash { get; }

        /// <summary>
        /// Whether a restart of its storage node loses what it holds.
        /// </summary>
        public bool IsInRam => Node.Row.Record.Backend == StorageBackendEnum.Memory;

        /// <summary>
        /// Instantiate the volume.
        /// </summary>
        /// <param name="record">What the database says.</param>
        /// <param name="node">Storage node that has it.</param>
        public TopologyVolume(StorageVolumeRecord record, TopologyNode node)
        {
            Record = record ?? throw new ArgumentNullException(nameof(record));
            Node = node ?? throw new ArgumentNullException(nameof(node));
            Hash = XxHash3.HashToUInt64(Encoding.UTF8.GetBytes(record.Id));
        }
    }
}
