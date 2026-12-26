namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Jobs;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// Periodically records this node's heartbeat so the cluster can identify live nodes and reclaim leases
    /// held by dead ones.
    /// </summary>
    public sealed class NodeHeartbeatService : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Registry that shows this service's loops, or null. Set it before the service starts.
        /// </summary>
        public LivenessRegistry? Liveness { get; set; } = null;

        #endregion

        #region Private-Members

        private LivenessHandle? _Live = null;
        private readonly string _Header = "[NodeHeartbeatService] ";
        private readonly IMetadataDatabaseDriver _Db;
        private readonly ClusterSettings _Cluster;
        private readonly DistributedStorageSettings? _Storage;
        private readonly LoggingModule? _Logging;
        private readonly NodeRecord _Node;
        private Timer? _Timer;
        private bool _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the heartbeat service.
        /// </summary>
        /// <param name="db">Metadata database driver.</param>
        /// <param name="settings">Application settings.</param>
        /// <param name="nodeId">This node's identifier.</param>
        /// <param name="hostname">This node's host name.</param>
        /// <param name="logging">Optional logging module.</param>
        /// <param name="inProcessStorageNodeId">Storage node that this controller runs itself, or null.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public NodeHeartbeatService(IMetadataDatabaseDriver db, PepperXSettings settings, string nodeId, string? hostname, LoggingModule? logging = null, string? inProcessStorageNodeId = null)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Cluster = settings.Cluster;
            _Storage = settings.GetMode() == ServerModeEnum.Durable ? settings.Storage.Distributed : null;
            _Logging = logging;
            _Node = new NodeRecord
            {
                Id = String.IsNullOrEmpty(nodeId) ? throw new ArgumentNullException(nameof(nodeId)) : nodeId,
                Hostname = hostname,
                StartedUtc = DateTime.UtcNow,
                Version = Constants.ProductVersion,
                InProcessStorageNodeId = inProcessStorageNodeId,
                Capabilities = new List<string> { Constants.CapabilityContentForms }
            };
            if (settings.Rest.Enabled) _Node.Protocols.Add("REST");
            if (settings.S3.Enabled) _Node.Protocols.Add("S3");
            if (settings.Resp.Enabled) _Node.Protocols.Add("RESP");
            if (settings.Websocket.Enabled) _Node.Protocols.Add("WebSockets");
            if (settings.Mcp.Enabled) _Node.Protocols.Add("MCP");
            if (settings.Smb.Enabled) _Node.Protocols.Add("SMB");
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Record the first heartbeat and start the periodic timer.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task StartAsync(CancellationToken token = default)
        {
            await BeatAsync(token).ConfigureAwait(false);
            int intervalMs = _Cluster.HeartbeatIntervalSeconds * 1000;
            _Live = Liveness?.Register("node.heartbeat", "Records that this controller is alive.", TimeSpan.FromMilliseconds(intervalMs));
            _Timer = new Timer(_ => Beat(), null, intervalMs, intervalMs);
        }

        /// <summary>
        /// Stop the heartbeat timer.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Timer?.Dispose();
            _Live?.Dispose();
            _Timer = null;
            _Disposed = true;
        }

        #endregion

        #region Private-Methods

        private void Beat()
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await BeatAsync(CancellationToken.None).ConfigureAwait(false);
                    _Live?.Tick();
                }
                catch (Exception ex)
                {
                    _Live?.Fail(ex.Message);
                    _Logging?.Warn(_Header + "heartbeat failed: " + ex.Message);
                }
            });
        }

        private async Task BeatAsync(CancellationToken token)
        {
            using Activity? __act = PepperXTelemetry.StartActivity("heartbeat.beat", ActivityKind.Internal);
            try
            {
                _Node.LastHeartbeatUtc = DateTime.UtcNow;
                _Node.RunsBackgroundJobs = _Storage != null && _Storage.RunBackgroundJobs;
                if (_Storage != null)
                {
                    _Node.StorageSettings = new Dictionary<string, long>
                    {
                        [nameof(_Storage.StorageNodeSuspectAfterSeconds)] = _Storage.StorageNodeSuspectAfterSeconds,
                        [nameof(_Storage.StorageNodeDownAfterSeconds)] = _Storage.StorageNodeDownAfterSeconds,
                        [nameof(_Storage.RepairDelaySeconds)] = _Storage.RepairDelaySeconds,
                        [nameof(_Storage.RepairConcurrency)] = _Storage.RepairConcurrency,
                        [nameof(_Storage.RepairBytesPerSecond)] = _Storage.RepairBytesPerSecond,
                        [nameof(_Storage.RebalanceTolerancePercent)] = _Storage.RebalanceTolerancePercent,
                        [nameof(_Storage.VolumeErrorLimit)] = _Storage.VolumeErrorLimit,
                        [nameof(_Storage.OrphanGraceSeconds)] = _Storage.OrphanGraceSeconds
                    };
                }
                await _Db.Nodes.UpsertHeartbeatAsync(_Node, token).ConfigureAwait(false);
                PepperXTelemetry.RecordHeartbeat(true);
            }
            catch (Exception __ex)
            {
                PepperXTelemetry.RecordHeartbeat(false);
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
        }

        #endregion
    }
}
