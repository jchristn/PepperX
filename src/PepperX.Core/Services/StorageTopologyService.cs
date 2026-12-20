namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage.Distributed;
    using PepperX.StorageNode.Core;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Models;
    using SyslogLogging;

    /// <summary>
    /// What administrators see of controllers, storage nodes, and volumes, and how they take them out of use.
    /// In Memory mode it shows the process as one storage node that keeps its data in RAM, and changes nothing.
    /// </summary>
    public sealed class StorageTopologyService
    {
        #region Private-Members

        private const string _Active = "Active";
        private const string _Draining = "Draining";
        private const string _Drained = "Drained";
        private const string _Retired = "Retired";
        private readonly IMetadataDatabaseDriver _Db;
        private readonly PepperXSettings _Settings;
        private readonly string _NodeId;
        private readonly StorageCluster? _Cluster;
        private readonly MemoryStore? _MemoryStore;
        private readonly LoggingModule? _Logging;
        private readonly DateTime _StartedUtc = DateTime.UtcNow;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="db">Database.</param>
        /// <param name="settings">Application settings.</param>
        /// <param name="nodeId">Identifier of this controller.</param>
        /// <param name="cluster">Storage cluster, or null in Memory mode.</param>
        /// <param name="memoryStore">Memory store, or null in Durable mode.</param>
        /// <param name="logging">Logging. Every change that an operator makes is written to it.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public StorageTopologyService(IMetadataDatabaseDriver db, PepperXSettings settings, string nodeId, StorageCluster? cluster, MemoryStore? memoryStore, LoggingModule? logging = null)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _NodeId = nodeId ?? throw new ArgumentNullException(nameof(nodeId));
            _Cluster = cluster;
            _MemoryStore = memoryStore;
            _Logging = logging;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read storage nodes, volumes, and policies as the database has them now.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>View.</returns>
        public async Task<StorageTopology> ReadAsync(CancellationToken token = default)
        {
            if (_Cluster == null) return InProcess();
            await _Cluster.RefreshAsync(token).ConfigureAwait(false);
            return _Cluster.Topology;
        }

        /// <summary>
        /// The storage cluster, for a change.
        /// </summary>
        /// <returns>Cluster.</returns>
        /// <exception cref="NotSupportedInModeException">Memory mode.</exception>
        public StorageCluster RequireCluster()
        {
            return _Cluster ?? throw new NotSupportedInModeException(ServerModeEnum.Memory, "Storage topology is fixed in Memory mode: one in-process storage node. Changes need Durable mode.");
        }

        /// <summary>
        /// List controllers and storage nodes together.
        /// </summary>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Page.</returns>
        /// <exception cref="ArgumentException">A filter or order does not apply.</exception>
        public async Task<EnumerationResult<ClusterMember>> EnumerateMembersAsync(ClusterQuery query, CancellationToken token = default)
        {
            StorageListPage.Check(query, "cluster members", true);
            List<ClusterMember> members = new List<ClusterMember>();
            if (query.Role != NodeRoleEnum.StorageNode)
            {
                DateTime now = DateTime.UtcNow;
                foreach (NodeRecord node in await _Db.Nodes.ListAsync(token).ConfigureAwait(false))
                {
                    double age = Math.Max(0, (now - node.LastHeartbeatUtc).TotalSeconds);
                    members.Add(new ClusterMember
                    {
                        Id = node.Id,
                        Role = NodeRoleEnum.Controller,
                        Hostname = node.Hostname ?? String.Empty,
                        Version = node.Version,
                        IsHealthy = age <= _Settings.Cluster.NodeDeadAfterSeconds,
                        LastSeenUtc = node.LastHeartbeatUtc,
                        CreatedUtc = node.CreatedUtc,
                        Controller = new ClusterControllerInfo
                        {
                            StartedUtc = node.StartedUtc,
                            HeartbeatAgeSeconds = Math.Round(age, 1),
                            RunBackgroundJobs = node.RunsBackgroundJobs,
                            Protocols = node.Protocols,
                            InProcessStorageNodeId = node.InProcessStorageNodeId,
                            StorageSettings = node.StorageSettings
                        }
                    });
                }
            }
            if (query.Role != NodeRoleEnum.Controller)
            {
                TimeSpan suspectAfter = TimeSpan.FromSeconds(_Settings.Storage.Distributed.StorageNodeSuspectAfterSeconds);
                foreach (TopologyNode node in (await ReadAsync(token).ConfigureAwait(false)).StorageNodes.Values)
                {
                    if (node.Row.AdminState == _Retired) continue;
                    StorageNodeRecord record = node.Row.Record;
                    members.Add(new ClusterMember
                    {
                        Id = record.Id,
                        Role = NodeRoleEnum.StorageNode,
                        Hostname = record.Hostname,
                        Version = record.Version,
                        IsHealthy = node.Row.Health == "Healthy" && record.LastSeenUtc.HasValue && DateTime.UtcNow - record.LastSeenUtc.Value <= suspectAfter,
                        LastSeenUtc = record.LastSeenUtc,
                        CreatedUtc = record.CreatedUtc,
                        StorageNode = record
                    });
                }
            }
            return StorageListPage.Of(members, query, member => member.Id, member => member.Hostname, member => member.CreatedUtc);
        }

        /// <summary>
        /// List storage nodes.
        /// </summary>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Page.</returns>
        /// <exception cref="ArgumentException">A filter or order does not apply.</exception>
        public async Task<EnumerationResult<StorageNodeRecord>> EnumerateStorageNodesAsync(StorageNodeQuery query, CancellationToken token = default)
        {
            StorageListPage.Check(query, "storage nodes", true);
            StorageTopology topology = await ReadAsync(token).ConfigureAwait(false);
            IEnumerable<StorageNodeRecord> nodes = topology.StorageNodes.Values.Select(node => node.Row.Record)
                .Where(node => (query.State.HasValue ? node.State == query.State : node.State != StorageNodeStateEnum.Retired) && (query.Zone == null || node.FailureDomain.Zone == query.Zone));
            return StorageListPage.Of(nodes, query, node => node.Id, node => node.Hostname, node => node.CreatedUtc);
        }

        /// <summary>
        /// Read a storage node.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Storage node.</returns>
        /// <exception cref="StorageNodeNotFoundException">There is no such storage node.</exception>
        public async Task<StorageNodeRecord> ReadStorageNodeAsync(string id, CancellationToken token = default)
        {
            return Find(await ReadAsync(token).ConfigureAwait(false), id).Row.Record;
        }

        /// <summary>
        /// Stop placing shards on a storage node, and move those that it has.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Job that moves them. A storage node that is being drained gives the job that runs.</returns>
        /// <exception cref="StorageNodeNotFoundException">There is no such storage node.</exception>
        /// <exception cref="StorageStateConflictException">It is retired.</exception>
        /// <exception cref="PolicyUnsatisfiableException">The others cannot hold a policy in use.</exception>
        public async Task<StorageJob> DrainStorageNodeAsync(string id, CancellationToken token = default)
        {
            StorageCluster cluster = RequireCluster();
            StorageTopology topology = await ReadAsync(token).ConfigureAwait(false);
            TopologyNode node = Find(topology, id);
            if (node.Row.AdminState == _Retired) throw RetiredNode(id);
            StorageJob? running = await ReadDrainAsync(node.Row.Record.DrainJobId, node.Row.AdminState == _Drained, token).ConfigureAwait(false);
            if (node.Row.AdminState != _Active && running != null) return running;
            await RequireRoomAsync(topology, id, "storage node", token).ConfigureAwait(false);
            StorageJob job = await StartDrainAsync(new StorageJob { StorageNodeId = id }, token).ConfigureAwait(false);
            await _Db.StorageCluster!.SetStorageNodeStateAsync(id, _Draining, new string[] { _Active, _Draining }, job.Id, token).ConfigureAwait(false);
            Audit("storage node " + id + " is being drained by job " + job.Id);
            await cluster.ChangedAsync(token).ConfigureAwait(false);
            return job;
        }

        /// <summary>
        /// Take a storage node back into use. Shards that were moved stay where they are.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Storage node.</returns>
        /// <exception cref="StorageNodeNotFoundException">There is no such storage node.</exception>
        /// <exception cref="StorageStateConflictException">It is retired.</exception>
        public async Task<StorageNodeRecord> UndrainStorageNodeAsync(string id, CancellationToken token = default)
        {
            StorageCluster cluster = RequireCluster();
            TopologyNode node = Find(await ReadAsync(token).ConfigureAwait(false), id);
            if (node.Row.AdminState == _Retired) throw RetiredNode(id);
            if (node.Row.AdminState == _Active) return node.Row.Record;
            await _Db.StorageCluster!.SetStorageNodeStateAsync(id, _Active, new string[] { _Draining, _Drained }, null, token).ConfigureAwait(false);
            Audit("storage node " + id + " is in use again");
            await CancelDrainAsync(node.Row.Record.DrainJobId, token).ConfigureAwait(false);
            await cluster.ChangedAsync(token).ConfigureAwait(false);
            return Find(cluster.Topology, id).Row.Record;
        }

        /// <summary>
        /// Remove a storage node from the cluster for good: one that is drained, or one that is down.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="confirmDataLoss">Give up shards that only it has.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Storage node.</returns>
        /// <exception cref="StorageNodeNotFoundException">There is no such storage node.</exception>
        /// <exception cref="StorageStateConflictException">It is in use.</exception>
        /// <exception cref="DataLossConfirmationRequiredException">Shards on it are not rebuilt elsewhere.</exception>
        public async Task<StorageNodeRecord> RetireStorageNodeAsync(string id, bool confirmDataLoss, CancellationToken token = default)
        {
            StorageCluster cluster = RequireCluster();
            StorageTopology topology = await ReadAsync(token).ConfigureAwait(false);
            TopologyNode node = Find(topology, id);
            if (node.Row.AdminState == _Retired) return node.Row.Record;
            if (node.Row.AdminState != _Drained)
            {
                if (node.Row.Health != "Down") throw new StorageStateConflictException("Storage node '" + id + "' is " + node.Row.Record.State + ". Drain it and wait for Drained before retiring it.");
                await ConfirmLossAsync(topology, node.Volumes, "Storage node '" + id + "'", confirmDataLoss, token).ConfigureAwait(false);
            }
            if (!await _Db.StorageCluster!.SetStorageNodeStateAsync(id, _Retired, new string[] { node.Row.AdminState }, null, token).ConfigureAwait(false))
                throw new StorageStateConflictException("Storage node '" + id + "' changed meanwhile. Read it and try again.");
            Audit("storage node " + id + " is retired" + (confirmDataLoss ? ", with data loss confirmed" : String.Empty));
            await CancelDrainAsync(node.Row.Record.DrainJobId, token).ConfigureAwait(false);
            await cluster.ChangedAsync(token).ConfigureAwait(false);
            return Find(cluster.Topology, id).Row.Record;
        }

        /// <summary>
        /// List volumes.
        /// </summary>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Page.</returns>
        /// <exception cref="ArgumentException">A filter or order does not apply.</exception>
        public async Task<EnumerationResult<StorageVolumeRecord>> EnumerateVolumesAsync(StorageVolumeQuery query, CancellationToken token = default)
        {
            StorageListPage.Check(query, "volumes", true);
            if (query.MinFillPercent < 0 || query.MinFillPercent > 100) throw new ArgumentException("MinFillPercent: " + query.MinFillPercent + " is out of range; use 0 to 100.");
            if (query.FullestFirst && !String.IsNullOrEmpty(query.ContinuationToken)) throw new ArgumentException("ContinuationToken does not apply to volumes with FullestFirst; use Skip.");
            StorageTopology topology = await ReadAsync(token).ConfigureAwait(false);
            IEnumerable<StorageVolumeRecord> volumes = topology.Volumes.Values
                .Where(volume => query.State.HasValue ? volume.Record.State == query.State : volume.Record.State != StorageVolumeStateEnum.Retired && volume.Node.Row.AdminState != _Retired)
                .Select(volume => volume.Record)
                .Where(volume => (query.StorageNodeId == null || volume.StorageNodeId == query.StorageNodeId) && (!query.Health.HasValue || volume.Health == query.Health) && (!query.MinFillPercent.HasValue || volume.FillPercent >= query.MinFillPercent));
            Comparison<StorageVolumeRecord>? order = query.FullestFirst ? (a, b) => b.FillPercent.CompareTo(a.FillPercent) : null;
            return StorageListPage.Of(volumes, query, volume => volume.Id, volume => volume.Path, volume => volume.CreatedUtc, order);
        }

        /// <summary>
        /// Read a volume.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Volume.</returns>
        /// <exception cref="StorageVolumeNotFoundException">There is no such volume.</exception>
        public async Task<StorageVolumeRecord> ReadVolumeAsync(string id, CancellationToken token = default)
        {
            return FindVolume(await ReadAsync(token).ConfigureAwait(false), id).Record;
        }

        /// <summary>
        /// Stop placing shards on a volume, and move those that it has.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Job that moves them. A volume that is being drained gives the job that runs.</returns>
        /// <exception cref="StorageVolumeNotFoundException">There is no such volume.</exception>
        /// <exception cref="StorageStateConflictException">It is retired.</exception>
        /// <exception cref="PolicyUnsatisfiableException">The others cannot hold a policy in use.</exception>
        public async Task<StorageJob> DrainVolumeAsync(string id, CancellationToken token = default)
        {
            StorageCluster cluster = RequireCluster();
            StorageTopology topology = await ReadAsync(token).ConfigureAwait(false);
            TopologyVolume volume = FindVolume(topology, id);
            if (volume.Record.State == StorageVolumeStateEnum.Retired) throw RetiredVolume(id);
            StorageJob? running = await ReadDrainAsync(volume.Record.DrainJobId, volume.Record.State == StorageVolumeStateEnum.Drained, token).ConfigureAwait(false);
            if (volume.Record.State != StorageVolumeStateEnum.Active && running != null) return running;
            await RequireRoomAsync(topology, id, "volume", token).ConfigureAwait(false);
            StorageJob job = await StartDrainAsync(new StorageJob { StorageNodeId = volume.Node.Id, VolumeId = id }, token).ConfigureAwait(false);
            await _Db.StorageCluster!.SetVolumeStateAsync(id, StorageVolumeStateEnum.Draining, new StorageVolumeStateEnum[] { StorageVolumeStateEnum.Active, StorageVolumeStateEnum.Draining }, job.Id, volume.Record.DrainedByErrors, token).ConfigureAwait(false);
            Audit("volume " + id + " is being drained by job " + job.Id);
            await cluster.ChangedAsync(token).ConfigureAwait(false);
            return job;
        }

        /// <summary>
        /// Take a volume back into use.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Volume.</returns>
        /// <exception cref="StorageVolumeNotFoundException">There is no such volume.</exception>
        /// <exception cref="StorageStateConflictException">It is retired.</exception>
        public async Task<StorageVolumeRecord> UndrainVolumeAsync(string id, CancellationToken token = default)
        {
            StorageCluster cluster = RequireCluster();
            TopologyVolume volume = FindVolume(await ReadAsync(token).ConfigureAwait(false), id);
            if (volume.Record.State == StorageVolumeStateEnum.Retired) throw RetiredVolume(id);
            if (volume.Record.State == StorageVolumeStateEnum.Active) return volume.Record;
            await _Db.StorageCluster!.SetVolumeStateAsync(id, StorageVolumeStateEnum.Active, new StorageVolumeStateEnum[] { StorageVolumeStateEnum.Draining, StorageVolumeStateEnum.Drained }, null, false, token).ConfigureAwait(false);
            Audit("volume " + id + " is in use again");
            await CancelDrainAsync(volume.Record.DrainJobId, token).ConfigureAwait(false);
            await cluster.ChangedAsync(token).ConfigureAwait(false);
            return FindVolume(cluster.Topology, id).Record;
        }

        /// <summary>
        /// Remove a volume from the cluster for good: one that is drained, or one that failed or is on a storage node that is down.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="confirmDataLoss">Give up shards that only it has.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Volume.</returns>
        /// <exception cref="StorageVolumeNotFoundException">There is no such volume.</exception>
        /// <exception cref="StorageStateConflictException">It is in use.</exception>
        /// <exception cref="DataLossConfirmationRequiredException">Shards on it are not rebuilt elsewhere.</exception>
        public async Task<StorageVolumeRecord> RetireVolumeAsync(string id, bool confirmDataLoss, CancellationToken token = default)
        {
            StorageCluster cluster = RequireCluster();
            StorageTopology topology = await ReadAsync(token).ConfigureAwait(false);
            TopologyVolume volume = FindVolume(topology, id);
            if (volume.Record.State == StorageVolumeStateEnum.Retired) return volume.Record;
            if (volume.Record.State != StorageVolumeStateEnum.Drained)
            {
                if (volume.Record.Health != VolumeHealthEnum.Failed && volume.Node.Row.Health != "Down")
                    throw new StorageStateConflictException("Volume '" + id + "' is " + volume.Record.State + ". Drain it and wait for Drained before retiring it.");
                await ConfirmLossAsync(topology, new List<TopologyVolume> { volume }, "Volume '" + id + "'", confirmDataLoss, token).ConfigureAwait(false);
            }
            if (!await _Db.StorageCluster!.SetVolumeStateAsync(id, StorageVolumeStateEnum.Retired, new StorageVolumeStateEnum[] { volume.Record.State }, null, volume.Record.DrainedByErrors, token).ConfigureAwait(false))
                throw new StorageStateConflictException("Volume '" + id + "' changed meanwhile. Read it and try again.");
            Audit("volume " + id + " is retired" + (confirmDataLoss ? ", with data loss confirmed" : String.Empty));
            await CancelDrainAsync(volume.Record.DrainJobId, token).ConfigureAwait(false);
            await cluster.ChangedAsync(token).ConfigureAwait(false);
            return FindVolume(cluster.Topology, id).Record;
        }

        #endregion

        #region Private-Methods

        internal void Audit(string message)
        {
            _Logging?.Info("[StorageAdmin] " + message);
        }

        private static TopologyNode Find(StorageTopology topology, string id)
        {
            return topology.StorageNodes.GetValueOrDefault(id) ?? throw new StorageNodeNotFoundException(id);
        }

        private static TopologyVolume FindVolume(StorageTopology topology, string id)
        {
            return topology.Volumes.GetValueOrDefault(id) ?? throw new StorageVolumeNotFoundException(id);
        }

        private static StorageStateConflictException RetiredNode(string id)
        {
            return new StorageStateConflictException("Storage node '" + id + "' is Retired and cannot return. Empty its volumes and start it again to add it as a new storage node.");
        }

        private static StorageStateConflictException RetiredVolume(string id)
        {
            return new StorageStateConflictException("Volume '" + id + "' is Retired and cannot return. Empty it and restart its storage node to add it as a new volume.");
        }

        private async Task<StorageJob?> ReadDrainAsync(string? jobId, bool isDone, CancellationToken token)
        {
            StorageJob? job = jobId == null ? null : (await _Db.StorageJobs!.ReadAsync(jobId, token).ConfigureAwait(false))?.Job;
            return job != null && (isDone || job.State == StorageJobStateEnum.Queued || job.State == StorageJobStateEnum.Running) ? job : null;
        }

        private async Task<StorageJob> StartDrainAsync(StorageJob job, CancellationToken token)
        {
            job.Kind = StorageJobKindEnum.Drain;
            job.Reason = StorageJobReasonEnum.OperatorRequest;
            job.Priority = 50;
            return (await _Db.StorageJobs!.CreateAsync(new StorageJobRow { Job = job }, token).ConfigureAwait(false)).Job;
        }

        private async Task CancelDrainAsync(string? jobId, CancellationToken token)
        {
            if (jobId != null) await _Db.StorageJobs!.FinishAsync(jobId, StorageJobStateEnum.Cancelled, null, token).ConfigureAwait(false);
        }

        private async Task RequireRoomAsync(StorageTopology topology, string without, string kind, CancellationToken token)
        {
            Dictionary<string, ProtectionCount> counts = await _Db.StorageAudit!.CountProtectionAsync(token).ConfigureAwait(false);
            foreach (ProtectionPolicy policy in topology.Policies.Values)
            {
                bool isUsed = policy.IsDefault || topology.ContainersOf(policy.Id) > 0 || (counts.TryGetValue(policy.Id, out ProtectionCount? count) && count.Extents > 0);
                int required = ProtectionPolicyService.DomainsOf(policy);
                int left = topology.CountDomains(policy.FailureDomainLevel, without, !topology.IsAllInRam);
                if (!isUsed || left >= required) continue;
                throw new PolicyUnsatisfiableException("Draining " + kind + " '" + without + "' would leave " + left + " " + ProtectionPolicyService.NameOf(policy.FailureDomainLevel, left) + ", and policy '" + policy.Name + "' needs " + required + ". Add a storage node first, or lower the policy.",
                    PolicyUnsatisfiableException.ContextOf(policy.Name, policy.FailureDomainLevel, required, left));
            }
        }

        private async Task ConfirmLossAsync(StorageTopology topology, List<TopologyVolume> volumes, string what, bool isConfirmed, CancellationToken token)
        {
            if (isConfirmed) return;
            HashSet<string> mine = volumes.Select(volume => volume.Id).ToHashSet(StringComparer.Ordinal);
            List<string> unreadable = topology.Volumes.Values.Where(volume => !volume.IsReadable && !mine.Contains(volume.Id)).Select(volume => volume.Id).ToList();
            StorageLoss loss = await _Db.StorageAudit!.CountLossAsync(mine, unreadable, token).ConfigureAwait(false);
            if (loss.Shards == 0) return;
            throw new DataLossConfirmationRequiredException(
                what + " holds " + loss.Shards + " shard(s) that are not rebuilt elsewhere, and " + loss.Extents + " extent(s) would be lost. Bring it back or wait for repair, or repeat with ?confirmDataLoss=true to give them up.",
                new Dictionary<string, object> { ["UnrebuiltShards"] = loss.Shards, ["LostExtents"] = loss.Extents, ["LostBytes"] = loss.Bytes });
        }

        // Memory mode: the process is its own storage node, and the store its only volume.
        private StorageTopology InProcess()
        {
            string suffix = _NodeId.Contains('_', StringComparison.Ordinal) ? _NodeId.Substring(_NodeId.IndexOf('_', StringComparison.Ordinal) + 1) : _NodeId;
            string host = Environment.MachineName;
            long total = _MemoryStore?.MaxMemoryBytes ?? 0;
            long used = _MemoryStore?.Accountant.UsedBytes ?? 0;
            DateTime now = DateTime.UtcNow;
            StorageNodeRecord node = new StorageNodeRecord
            {
                Id = StorageNodeConstants.StorageNodeIdPrefix + suffix,
                Hostname = host,
                IsInProcess = true,
                Backend = StorageBackendEnum.Memory,
                Version = Constants.ProductVersion,
                ProtocolVersion = StorageNodeConstants.ProtocolVersion,
                FailureDomain = new FailureDomain { Host = host },
                LastSeenUtc = now,
                VolumeCount = 1,
                TotalBytes = total,
                UsedBytes = used,
                FreeBytes = Math.Max(0, total - used),
                CreatedUtc = _StartedUtc,
                LastUpdateUtc = now
            };
            StorageVolumeRecord volume = new StorageVolumeRecord
            {
                Id = StorageNodeConstants.VolumeIdPrefix + suffix,
                StorageNodeId = node.Id,
                Path = "memory",
                TotalBytes = total,
                UsedBytes = used,
                FreeBytes = node.FreeBytes,
                FillPercent = total > 0 ? Math.Round(100.0 * used / total, 1) : 0,
                CreatedUtc = _StartedUtc,
                LastUpdateUtc = now
            };
            ProtectionPolicy policy = new ProtectionPolicy { Id = Constants.DefaultProtectionPolicyId, Name = "default", Copies = 1, IsDefault = true, CreatedUtc = _StartedUtc, LastUpdateUtc = _StartedUtc };
            StorageClusterState state = new StorageClusterState();
            state.StorageNodes.Add(new StorageNodeRow { Record = node });
            state.Volumes.Add(volume);
            state.Policies.Add(policy);
            return new StorageTopology(state, new Dictionary<string, StorageNodeLink>());
        }

        #endregion
    }
}
