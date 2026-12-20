namespace PepperX.Core.Storage.Distributed
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Services;
    using PepperX.StorageNode.Core.Enums;

    /// <summary>
    /// One view of the storage nodes, volumes, and protection policies. It never changes: a newer one takes its place.
    /// </summary>
    public sealed class StorageTopology
    {
        /// <summary>
        /// Storage nodes by identifier, the retired ones included.
        /// </summary>
        public IReadOnlyDictionary<string, TopologyNode> StorageNodes { get; }

        /// <summary>
        /// Volumes by identifier, the retired ones included.
        /// </summary>
        public IReadOnlyDictionary<string, TopologyVolume> Volumes { get; }

        /// <summary>
        /// Volumes that take new shards.
        /// </summary>
        public IReadOnlyList<TopologyVolume> Writable { get; }

        /// <summary>
        /// Those of them that keep what they store on disk.
        /// </summary>
        public IReadOnlyList<TopologyVolume> WritableOnDisk { get; }

        /// <summary>
        /// Whether every storage node keeps its data in RAM.
        /// </summary>
        public bool IsAllInRam { get; }

        /// <summary>
        /// Protection policies by identifier.
        /// </summary>
        public IReadOnlyDictionary<string, ProtectionPolicy> Policies { get; }

        /// <summary>
        /// The policy of containers without one of their own.
        /// </summary>
        public ProtectionPolicy DefaultPolicy { get; }

        private readonly Dictionary<string, ContainerProtectionRow> _Containers;

        /// <summary>
        /// Instantiate a view.
        /// </summary>
        /// <param name="state">What the database says.</param>
        /// <param name="links">How this controller reaches storage nodes.</param>
        public StorageTopology(StorageClusterState state, IReadOnlyDictionary<string, StorageNodeLink> links)
        {
            ArgumentNullException.ThrowIfNull(state);
            ArgumentNullException.ThrowIfNull(links);
            Dictionary<string, TopologyNode> nodes = new Dictionary<string, TopologyNode>(StringComparer.Ordinal);
            foreach (StorageNodeRow row in state.StorageNodes) nodes[row.Record.Id] = new TopologyNode(row, links.GetValueOrDefault(row.Record.Id));
            Dictionary<string, TopologyVolume> volumes = new Dictionary<string, TopologyVolume>(StringComparer.Ordinal);
            foreach (StorageVolumeRecord record in state.Volumes)
            {
                if (!nodes.TryGetValue(record.StorageNodeId, out TopologyNode? node)) continue;
                TopologyVolume volume = new TopologyVolume(record, node);
                node.Volumes.Add(volume);
                volumes[record.Id] = volume;
            }
            StorageNodes = nodes;
            Volumes = volumes;
            Writable = volumes.Values.Where(volume => volume.IsWritable).ToList();
            WritableOnDisk = Writable.Where(volume => !volume.IsInRam).ToList();
            IsAllInRam = nodes.Values.Any(node => node.Row.AdminState != "Retired") && nodes.Values.All(node => node.Row.AdminState == "Retired" || node.Row.Record.Backend == StorageBackendEnum.Memory);
            Policies = state.Policies.ToDictionary(policy => policy.Id, StringComparer.Ordinal);
            DefaultPolicy = state.Policies.Find(policy => policy.IsDefault) ?? new ProtectionPolicy { Id = Constants.DefaultProtectionPolicyId, Name = "default", Copies = 1, IsDefault = true };
            _Containers = state.Containers.ToDictionary(container => container.ContainerId, StringComparer.Ordinal);
        }

        /// <summary>
        /// The policy that new extents of a container follow.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <returns>Policy.</returns>
        public ProtectionPolicy PolicyOf(string containerId)
        {
            if (_Containers.TryGetValue(containerId, out ContainerProtectionRow? row) && row.PolicyId != null && Policies.TryGetValue(row.PolicyId, out ProtectionPolicy? policy)) return policy;
            return DefaultPolicy;
        }

        /// <summary>
        /// Count the containers that name a policy.
        /// </summary>
        /// <param name="policyId">Policy.</param>
        /// <returns>Containers.</returns>
        public int ContainersOf(string policyId)
        {
            return _Containers.Values.Count(container => container.PolicyId == policyId);
        }

        /// <summary>
        /// Whether a container that is not marked volatile follows a policy by name.
        /// </summary>
        /// <param name="policyId">Policy.</param>
        /// <returns>True when there is one.</returns>
        public bool HasLastingContainers(string policyId)
        {
            return _Containers.Values.Any(container => container.PolicyId == policyId && !container.Volatile);
        }

        /// <summary>
        /// What a container asks of its storage, or null when it simply uses the default.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <returns>Row, or null.</returns>
        public ContainerProtectionRow? ProtectionOf(string containerId)
        {
            return _Containers.GetValueOrDefault(containerId);
        }

        /// <summary>
        /// Count the failure domains that take new shards.
        /// </summary>
        /// <param name="level">Level.</param>
        /// <param name="without">Leaves out this storage node or volume. Null: none.</param>
        /// <param name="diskOnly">Leaves out storage nodes that keep shards in RAM.</param>
        /// <returns>Failure domains.</returns>
        public int CountDomains(FailureDomainLevelEnum level, string? without = null, bool diskOnly = false)
        {
            HashSet<string> domains = new HashSet<string>(StringComparer.Ordinal);
            foreach (TopologyVolume volume in Writable)
            {
                if (volume.Id == without || volume.Node.Id == without) continue;
                if (diskOnly && volume.IsInRam) continue;
                domains.Add(volume.Node.DomainOf(level));
            }
            return domains.Count;
        }

        /// <summary>
        /// Count the space of the volumes that are in use. Space of a volume that takes no shards now is not free.
        /// </summary>
        /// <returns>What clients can store under the default policy, and what the volumes have. Never null.</returns>
        public StorageCapacity ReadCapacity()
        {
            long total = 0;
            long free = 0;
            foreach (TopologyVolume volume in Volumes.Values)
            {
                if (volume.Node.Row.AdminState != "Active" || volume.Record.State != StorageVolumeStateEnum.Active || volume.Record.Health == VolumeHealthEnum.Failed) continue;
                total += volume.Record.TotalBytes;
                // Memory mode has no link to a storage node, because the store of the process takes its place.
                if (volume.IsWritable || (volume.IsInRam && volume.Node.Row.Record.IsInProcess)) free += volume.Record.FreeBytes;
            }
            // An object of the default policy takes this many times its size.
            double overhead = Math.Max(1, ProtectionPolicyService.OverheadOf(DefaultPolicy));
            return new StorageCapacity((long)(total / overhead), (long)(free / overhead)) { RawTotalBytes = total, RawFreeBytes = free };
        }
    }
}
