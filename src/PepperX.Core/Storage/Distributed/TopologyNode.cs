namespace PepperX.Core.Storage.Distributed
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.StorageNode.Core.Models;

    /// <summary>
    /// A storage node in one view of the topology.
    /// </summary>
    public sealed class TopologyNode
    {
        /// <summary>
        /// What the database says.
        /// </summary>
        public StorageNodeRow Row { get; }

        /// <summary>
        /// Identifier.
        /// </summary>
        public string Id => Row.Record.Id;

        /// <summary>
        /// How to reach it, or null when this controller never did.
        /// </summary>
        public StorageNodeLink? Link { get; }

        /// <summary>
        /// Its volumes.
        /// </summary>
        public List<TopologyVolume> Volumes { get; } = new List<TopologyVolume>();

        /// <summary>
        /// Whether its shards can be asked for.
        /// </summary>
        public bool IsReadable => Link != null && Row.AdminState != "Retired" && Row.Health != "Down";

        /// <summary>
        /// Whether it takes new shards.
        /// </summary>
        public bool IsWritable => Link != null && Row.AdminState == "Active" && Row.Health == "Healthy";

        private readonly string _Zone;
        private readonly string _Rack;
        private readonly string _Host;

        /// <summary>
        /// Instantiate the storage node.
        /// </summary>
        /// <param name="row">What the database says.</param>
        /// <param name="link">How to reach it.</param>
        public TopologyNode(StorageNodeRow row, StorageNodeLink? link)
        {
            Row = row ?? throw new ArgumentNullException(nameof(row));
            Link = link;
            FailureDomain domain = row.Record.FailureDomain;
            // Racks of two zones may have the same name, and hosts of two racks too.
            _Zone = domain.Zone;
            _Rack = domain.Zone + "\n" + domain.Rack;
            _Host = domain.Zone + "\n" + domain.Rack + "\n" + domain.Host;
        }

        /// <summary>
        /// Name of the failure domain at a level, unique in the cluster.
        /// </summary>
        /// <param name="level">Level.</param>
        /// <returns>Name.</returns>
        public string DomainOf(FailureDomainLevelEnum level)
        {
            return level == FailureDomainLevelEnum.Zone ? _Zone : level == FailureDomainLevelEnum.Rack ? _Rack : _Host;
        }
    }
}
