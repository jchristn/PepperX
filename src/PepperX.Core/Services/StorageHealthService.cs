namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Distributed;
    using PepperX.Core.Telemetry;
    using PepperX.StorageNode.Core.Enums;
    using SyslogLogging;

    /// <summary>
    /// Answers whether the data is safe. It reads every extent, so the answer is kept for a while.
    /// </summary>
    public sealed class StorageHealthService : IAsyncDisposable
    {
        #region Private-Members

        private const int _CostFactor = 20;
        private readonly IMetadataDatabaseDriver _Db;
        private readonly StorageTopologyService _Topology;
        private readonly PepperXSettings _Settings;
        private readonly StorageMaintenance? _Maintenance;
        private readonly SemaphoreSlim _Computing = new SemaphoreSlim(1, 1);
        private StorageHealth? _Health = null;
        private DateTime _ExpiresUtc = DateTime.MinValue;
        private static readonly TimeSpan _RefreshInterval = TimeSpan.FromSeconds(30);
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private readonly LoggingModule? _Logging;
        private Task? _Refreshing = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="db">Database.</param>
        /// <param name="topology">Topology.</param>
        /// <param name="settings">Application settings.</param>
        /// <param name="maintenance">Background work, or null in Memory mode.</param>
        /// <param name="logging">Logging.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public StorageHealthService(IMetadataDatabaseDriver db, StorageTopologyService topology, PepperXSettings settings, StorageMaintenance? maintenance, LoggingModule? logging = null)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Topology = topology ?? throw new ArgumentNullException(nameof(topology));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Maintenance = maintenance;
            _Logging = logging;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read the health of the storage.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Health. ComputedUtc says how old it is.</returns>
        public async Task<StorageHealth> ReadAsync(CancellationToken token = default)
        {
            await _Computing.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_Health != null && DateTime.UtcNow < _ExpiresUtc) return _Health;
                Stopwatch watch = Stopwatch.StartNew();
                StorageTopology topology = await _Topology.ReadAsync(token).ConfigureAwait(false);
                _Health = _Db.StorageAudit == null ? await ComputeInMemoryAsync(topology, token).ConfigureAwait(false) : await ComputeAsync(topology, _Db.StorageAudit, token).ConfigureAwait(false);
                DistributedStorageTelemetry.SetHealth(_Health, ZonesOf(topology));
                // On a large cluster, spend at most a twentieth of the time on counting.
                _ExpiresUtc = DateTime.UtcNow + TimeSpan.FromSeconds(Math.Max(_Settings.Storage.Distributed.StorageNodeHealthIntervalSeconds, watch.Elapsed.TotalSeconds * _CostFactor));
                return _Health;
            }
            finally
            {
                _Computing.Release();
            }
        }

        /// <summary>
        /// List the objects that cannot be read now, and those that are lost.
        /// </summary>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Page. Always empty in Memory mode.</returns>
        /// <exception cref="ArgumentException">A filter or order does not apply.</exception>
        public async Task<EnumerationResult<UnreadableObject>> EnumerateUnreadableAsync(UnreadableObjectQuery query, CancellationToken token = default)
        {
            StorageListPage.Check(query, "unreadable objects", false);
            if (_Db.StorageAudit == null) return new EnumerationResult<UnreadableObject> { MaxResults = query.MaxResults };
            StorageTopology topology = await _Topology.ReadAsync(token).ConfigureAwait(false);
            return await _Db.StorageAudit.EnumerateUnreadableAsync(query, UnreadableOf(topology), RetiredOf(topology), token).ConfigureAwait(false);
        }

        /// <summary>
        /// Keep the answer fresh, for metrics that nobody asks for.
        /// </summary>
        public void StartRefreshing()
        {
            _Refreshing ??= Task.Run(() => RefreshAsync(_Stop.Token));
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            if (_Stop.IsCancellationRequested) return;
            await _Stop.CancelAsync().ConfigureAwait(false);
            if (_Refreshing != null) await _Refreshing.ConfigureAwait(false);
            _Stop.Dispose();
            _Computing.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task RefreshAsync(CancellationToken token)
        {
            try
            {
                while (true)
                {
                    try
                    {
                        await ReadAsync(token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (!token.IsCancellationRequested)
                    {
                        _Logging?.Debug("[StorageHealth] could not be computed: " + ex.Message);
                    }
                    await Task.Delay(_RefreshInterval, token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // The controller stops.
            }
        }

        private static List<StorageZoneCapacity> ZonesOf(StorageTopology topology)
        {
            Dictionary<string, StorageZoneCapacity> zones = new Dictionary<string, StorageZoneCapacity>(StringComparer.Ordinal);
            foreach (TopologyVolume volume in topology.Volumes.Values)
            {
                if (volume.Node.Row.AdminState == "Retired" || volume.Record.State == StorageVolumeStateEnum.Retired) continue;
                string name = volume.Node.Row.Record.FailureDomain.Zone;
                if (!zones.TryGetValue(name, out StorageZoneCapacity? zone)) zones[name] = zone = new StorageZoneCapacity { Zone = name };
                zone.TotalBytes += volume.Record.TotalBytes;
                if (volume.IsWritable) zone.FreeBytes += volume.Record.FreeBytes;
            }
            return zones.Values.ToList();
        }

        private async Task<StorageHealth> ComputeInMemoryAsync(StorageTopology topology, CancellationToken token)
        {
            StorageHealth health = new StorageHealth { Mode = ServerModeEnum.Memory, Summary = "All data is readable. This node runs in Memory mode: every object is in RAM and is lost when the node stops." };
            foreach (ContainerStatistics container in await _Db.Containers.ReadAllStatisticsAsync(token).ConfigureAwait(false)) health.Extents.Total += container.ObjectCount + container.NoncurrentVersionCount;
            health.Extents.FullyProtected = health.Extents.Total;
            health.Extents.SingleCopy = health.Extents.Total;
            health.StorageNodes.Total = 1;
            health.StorageNodes.Healthy = 1;
            AddCapacity(health, topology);
            return health;
        }

        private async Task<StorageHealth> ComputeAsync(StorageTopology topology, IStorageAuditMethods audit, CancellationToken token)
        {
            StorageHealth health = new StorageHealth();
            foreach (TopologyNode node in topology.StorageNodes.Values)
            {
                if (node.Row.AdminState == "Retired") continue;
                health.StorageNodes.Total++;
                if (node.Row.Record.State == StorageNodeStateEnum.Healthy) health.StorageNodes.Healthy++;
                else if (node.Row.Record.State == StorageNodeStateEnum.Suspect) health.StorageNodes.Suspect++;
                else if (node.Row.Record.State == StorageNodeStateEnum.Down) health.StorageNodes.Down++;
                else if (node.Row.Record.State == StorageNodeStateEnum.Draining) health.StorageNodes.Draining++;
                if (node.Row.Health == "Down" && !node.Row.Record.RepairStartedUtc.HasValue && node.Row.Record.RepairStartsUtc.HasValue
                    && (!health.Repair.StartsUtc.HasValue || node.Row.Record.RepairStartsUtc < health.Repair.StartsUtc)) health.Repair.StartsUtc = node.Row.Record.RepairStartsUtc;
            }
            List<TopologyVolume> inUse = topology.Volumes.Values.Where(volume => volume.Node.Row.AdminState != "Retired" && volume.Record.State != StorageVolumeStateEnum.Retired).ToList();
            int failed = inUse.Count(volume => volume.Record.Health == VolumeHealthEnum.Failed && volume.Node.Row.Health != "Down");

            health.Extents = await audit.CountExtentsAsync(UnreadableOf(topology), RetiredOf(topology), token).ConfigureAwait(false);
            DateTime? startsUtc = health.Repair.StartsUtc;
            health.Repair = await audit.ReadRepairAsync(token).ConfigureAwait(false);
            health.Repair.PausedReason = _Maintenance?.PausedReason;
            health.Repair.StartsUtc = health.Repair.PausedReason == null ? startsUtc : null;
            if (health.Repair.ActiveJobs == 0)
            {
                health.Repair.ExtentsRemaining = health.Extents.Degraded + health.Extents.AtRisk;
                health.Repair.BytesRemaining = health.Extents.DegradedBytes + health.Extents.AtRiskBytes;
            }
            else if (health.Repair.BytesPerSecond > 0) health.Repair.EstimatedCompletionUtc = DateTime.UtcNow.AddSeconds(Math.Min(315360000, (double)health.Repair.BytesRemaining / health.Repair.BytesPerSecond));

            foreach (TopologyVolume volume in inUse)
            {
                health.Scrub.BytesVerified += volume.Record.ScrubBytesVerified;
                health.Scrub.BytesTotal += volume.Record.ScrubBytesTotal;
            }
            // A volume that was never read through makes the answer unknown.
            if (inUse.Count > 0 && inUse.TrueForAll(volume => volume.Record.LastScrubCompletedUtc.HasValue)) health.Scrub.OldestCompletedUtc = inUse.Min(volume => volume.Record.LastScrubCompletedUtc);
            health.Scrub.UnresolvedFindings = health.Extents.CorruptShards;

            OrphanShardTotals orphans = await audit.CountOrphansAsync(null, null, token).ConfigureAwait(false);
            health.OrphanShards = orphans.Count;
            health.OrphanBytes = orphans.Bytes;
            AddCapacity(health, topology);

            if (health.Extents.Unavailable > 0) health.Status = StorageHealthStatusEnum.Unavailable;
            else if (health.Extents.AtRisk > 0) health.Status = StorageHealthStatusEnum.AtRisk;
            else if (health.Extents.Degraded > 0 || health.StorageNodes.Suspect > 0 || health.StorageNodes.Down > 0 || failed > 0) health.Status = StorageHealthStatusEnum.Degraded;
            health.Summary = SummaryOf(health, failed);
            return health;
        }

        // Reads still try a storage node that does not answer, but nobody should be told that they work.
        private static List<string> UnreadableOf(StorageTopology topology)
        {
            return topology.Volumes.Values.Where(volume => !volume.IsReadable || volume.Node.Row.Health == "Suspect").Select(volume => volume.Id).ToList();
        }

        private static List<string> RetiredOf(StorageTopology topology)
        {
            return topology.Volumes.Values.Where(volume => volume.Node.Row.AdminState == "Retired" || volume.Record.State == StorageVolumeStateEnum.Retired).Select(volume => volume.Id).ToList();
        }

        private static void AddCapacity(StorageHealth health, StorageTopology topology)
        {
            StorageCapacity capacity = topology.ReadCapacity();
            health.Capacity.RawTotalBytes = capacity.RawTotalBytes;
            health.Capacity.RawFreeBytes = capacity.RawFreeBytes;
            health.Capacity.UsableTotalBytes = capacity.TotalBytes;
            health.Capacity.UsableFreeBytes = capacity.FreeBytes;
        }

        private static string SummaryOf(StorageHealth health, int failedVolumes)
        {
            StorageHealthExtents extents = health.Extents;
            List<string> sentences = new List<string>();
            if (extents.Lost > 0) sentences.Add(Count(extents.Lost, "extent") + Is(extents.Lost) + "lost, because too few of " + (extents.Lost == 1 ? "its" : "their") + " shards are left on storage that can return.");
            if (extents.Unavailable > extents.Lost) sentences.Add(Count(extents.Unavailable - extents.Lost, "extent") + " cannot be read now, because too few of " + (extents.Unavailable - extents.Lost == 1 ? "its" : "their") + " shards are available.");
            else if (extents.Lost == 0) sentences.Add("All data is readable.");
            if (extents.AtRisk > 0) sentences.Add(Count(extents.AtRisk, "extent") + " can lose no more shards.");

            List<string> causes = new List<string>();
            if (health.StorageNodes.Down > 0) causes.Add(health.StorageNodes.Down + " of " + Count(health.StorageNodes.Total, "storage node") + Is(health.StorageNodes.Down) + "down");
            if (health.StorageNodes.Suspect > 0) causes.Add(Count(health.StorageNodes.Suspect, "storage node") + Is(health.StorageNodes.Suspect) + "not answering");
            if (failedVolumes > 0) causes.Add(Count(failedVolumes, "volume") + (failedVolumes == 1 ? " has failed" : " have failed"));
            long missing = extents.Degraded + extents.AtRisk;
            if (missing > 0) causes.Add(Count(missing, "extent") + Is(missing) + "missing a shard");
            if (causes.Count == 1) sentences.Add(causes[0] + ".");
            else if (causes.Count > 1) sentences.Add(String.Join(", ", causes.Take(causes.Count - 1)) + ", and " + causes[causes.Count - 1] + ".");

            if (health.Repair.PausedReason != null) sentences.Add("Automatic repair waits: " + health.Repair.PausedReason);
            else if (health.Repair.ActiveJobs > 0) sentences.Add("Repair is running, with " + Count(health.Repair.ExtentsRemaining, "extent") + " to go.");
            else if (health.Repair.StartsUtc.HasValue && missing > 0) sentences.Add("Repair starts at " + health.Repair.StartsUtc.Value.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) + ".");
            if (extents.SingleCopy > 0) sentences.Add(Count(extents.SingleCopy, "extent") + (extents.SingleCopy == 1 ? " is kept as one copy by policy; losing its disk loses it." : " are kept as one copy by policy; losing their disk loses them."));
            if (health.OrphanShards > 0) sentences.Add(Count(health.OrphanShards, "file") + (health.OrphanShards == 1 ? " has" : " have") + " no database row. Nothing deletes " + (health.OrphanShards == 1 ? "it" : "them") + " by itself.");
            return String.Join(" ", sentences);
        }

        private static string Count(long count, string noun)
        {
            return count + " " + noun + (count == 1 ? String.Empty : "s");
        }

        private static string Is(long count)
        {
            return count == 1 ? " is " : " are ";
        }

        #endregion
    }
}
