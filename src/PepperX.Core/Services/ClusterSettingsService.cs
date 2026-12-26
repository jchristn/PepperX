namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Jobs;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage.Distributed;
    using PepperX.StorageNode.Core.Models;
    using SyslogLogging;

    /// <summary>
    /// Settings with one value for the whole cluster. The database keeps them, and every controller uses them: at once when they change, and when it
    /// starts or comes back. Separate storage nodes get the ones about scrubbing from the controllers.
    /// </summary>
    public sealed class ClusterSettingsService : IAsyncDisposable
    {
        #region Public-Members

        /// <summary>
        /// Registry that shows this service's loops, or null. Set it before the service starts.
        /// </summary>
        public LivenessRegistry? Liveness { get; set; } = null;

        #endregion

        #region Private-Members

        private static readonly TimeSpan _LookAgain = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan _Reconnect = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan _WaitForControllers = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan _WaitStep = TimeSpan.FromMilliseconds(50);
        private readonly string _Header = "[ClusterSettingsService] ";
        private readonly IClusterSettingsMethods _Methods;
        private readonly INodeMethods _Nodes;
        private readonly SettingsUpdateService _Updates;
        private readonly StorageCluster? _Storage;
        private readonly ClusterSettings _Settings;
        private readonly string _NodeId;
        private readonly LoggingModule? _Logging;
        private readonly SemaphoreSlim _Syncing = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _Changed = new SemaphoreSlim(0);
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private readonly List<Task> _Loops = new List<Task>();
        private ControllerSettingsStatus _Status = new ControllerSettingsStatus();
        private int _IsDisposed = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="methods">Where the settings are kept.</param>
        /// <param name="nodes">Controllers.</param>
        /// <param name="updates">Settings of this controller.</param>
        /// <param name="storage">Storage nodes, or null.</param>
        /// <param name="settings">Settings that say when a controller counts as dead.</param>
        /// <param name="nodeId">Identifier of this controller.</param>
        /// <param name="logging">Logging module, or null.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public ClusterSettingsService(IClusterSettingsMethods methods, INodeMethods nodes, SettingsUpdateService updates, StorageCluster? storage, ClusterSettings settings, string nodeId, LoggingModule? logging)
        {
            _Methods = methods ?? throw new ArgumentNullException(nameof(methods));
            _Nodes = nodes ?? throw new ArgumentNullException(nameof(nodes));
            _Updates = updates ?? throw new ArgumentNullException(nameof(updates));
            _Storage = storage;
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _NodeId = nodeId ?? throw new ArgumentNullException(nameof(nodeId));
            _Logging = logging;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Use the settings of the cluster and watch them.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task StartAsync(CancellationToken token = default)
        {
            await SyncAsync(token).ConfigureAwait(false);
            _Loops.Add(Task.Run(() => ListenAsync(_Stop.Token)));
            _Loops.Add(Task.Run(() => WatchAsync(_Stop.Token)));
        }

        /// <summary>
        /// The settings of the cluster, and which controllers and storage nodes use them.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Settings.</returns>
        public async Task<ClusterSettingsResponse> ReadAsync(CancellationToken token = default)
        {
            ClusterSettingsRecord record = await _Methods.ReadAsync(token).ConfigureAwait(false);
            Dictionary<string, ControllerSettingsStatus> reports = await _Methods.ListReportsAsync(token).ConfigureAwait(false);
            ClusterSettingsResponse response = new ClusterSettingsResponse
            {
                Revision = record.Revision,
                Settings = record.Settings.OrderBy(value => value.Key, StringComparer.Ordinal).ToDictionary(),
                UpdatedUtc = record.UpdatedUtc,
                UpdatedBy = record.UpdatedBy
            };
            DateTime dead = DateTime.UtcNow.AddSeconds(-_Settings.NodeDeadAfterSeconds);
            foreach (NodeRecord node in (await _Nodes.ListAsync(token).ConfigureAwait(false)).OrderBy(node => node.Id, StringComparer.Ordinal))
            {
                ControllerSettingsState state = new ControllerSettingsState { NodeId = node.Id, Hostname = node.Hostname ?? String.Empty };
                ControllerSettingsStatus? report = reports.GetValueOrDefault(node.Id);
                if (node.LastHeartbeatUtc < dead) state.State = ControllerSettingsStateEnum.Offline;
                else if (report != null && report.Revision == record.Revision)
                {
                    state.State = report.Error == null ? ControllerSettingsStateEnum.Applied : ControllerSettingsStateEnum.Failed;
                    state.Error = report.Error;
                    state.RestartRequired = report.RestartRequired;
                }
                response.Controllers.Add(state);
            }
            if (_Storage != null) response.StorageNodes = _Storage.ListSettingsStates();
            return response;
        }

        /// <summary>
        /// Give settings one value for the whole cluster, and wait a moment for the controllers to use them.
        /// </summary>
        /// <param name="update">The settings.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The settings of this controller, with <see cref="ServerSettingsResponse.Cluster"/>.</returns>
        /// <exception cref="PepperXException">A value is invalid (400).</exception>
        public async Task<ServerSettingsResponse> UpdateAsync(UpdateSettingsRequest update, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(update);
            Dictionary<string, JsonElement> values = _Updates.CheckForCluster(update, await _Methods.ReadAsync(token).ConfigureAwait(false));
            if (values.Count > 0)
            {
                await _Methods.MergeAsync(values, _NodeId, token).ConfigureAwait(false);
                _Logging?.Info(_Header + "set for the whole cluster: " + String.Join(", ", values.Keys));
            }
            ClusterSettingsResponse cluster = await SpreadAsync(token).ConfigureAwait(false);
            ServerSettingsResponse response = _Updates.Read();
            update.Mode = null;
            _Updates.Describe(update, response);
            response.Cluster = cluster;
            return response;
        }

        /// <summary>
        /// Let each controller set a setting for itself again. Each keeps the value that it has until then.
        /// </summary>
        /// <param name="name">Name of the setting.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The settings that the cluster still has.</returns>
        /// <exception cref="PepperXException">It is not set for the cluster (404).</exception>
        public async Task<ClusterSettingsResponse> ReleaseAsync(string name, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(name) || await _Methods.RemoveAsync(name, _NodeId, token).ConfigureAwait(false) == null)
                throw new PepperXException(ApiErrorEnum.NotFound, 404, "'" + name + "' is not set for the whole cluster. GET /v1.0/admin/settings/cluster lists what is.");
            _Logging?.Info(_Header + "released, so that each controller has its own again: " + name);
            return await SpreadAsync(token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _IsDisposed, 1) != 0) return;
            await _Stop.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(_Loops).ConfigureAwait(false);
            _Stop.Dispose();
            _Syncing.Dispose();
            _Changed.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task<ClusterSettingsResponse> SpreadAsync(CancellationToken token)
        {
            await SyncAsync(token).ConfigureAwait(false);
            DateTime until = DateTime.UtcNow.Add(_WaitForControllers);
            while (true)
            {
                ClusterSettingsResponse response = await ReadAsync(token).ConfigureAwait(false);
                if (!response.Controllers.Exists(controller => controller.State == ControllerSettingsStateEnum.Pending) || DateTime.UtcNow >= until) return response;
                await Task.Delay(_WaitStep, token).ConfigureAwait(false);
            }
        }

        private async Task SyncAsync(CancellationToken token)
        {
            await _Syncing.WaitAsync(token).ConfigureAwait(false);
            try
            {
                ClusterSettingsRecord record = await _Methods.ReadAsync(token).ConfigureAwait(false);
                // What did not fit may fit after a change of this controller's own settings.
                if (record.Revision != _Status.Revision || _Status.Error != null)
                {
                    _Status = _Updates.ApplyCluster(record);
                    if (_Storage != null) _Storage.SettingsForAll = ForStorageNodes(record);
                }
                // Each time, because the row of a controller that was away is a new one.
                await _Methods.ReportAsync(_NodeId, _Status, token).ConfigureAwait(false);
                if (_Storage != null) await _Storage.SendSettingsAsync(token).ConfigureAwait(false);
            }
            finally
            {
                _Syncing.Release();
            }
        }

        private static StorageNodeRuntimeSettings? ForStorageNodes(ClusterSettingsRecord record)
        {
            StorageNodeRuntimeSettings settings = new StorageNodeRuntimeSettings();
            if (record.Settings.TryGetValue(nameof(UpdateSettingsRequest.DistributedScrubIntervalHours), out JsonElement hours)) settings.ScrubIntervalHours = hours.GetInt32();
            if (record.Settings.TryGetValue(nameof(UpdateSettingsRequest.DistributedScrubBytesPerSecond), out JsonElement speed)) settings.ScrubBytesPerSecond = speed.GetInt64();
            return settings.ScrubIntervalHours.HasValue || settings.ScrubBytesPerSecond.HasValue ? settings : null;
        }

        private async Task WatchAsync(CancellationToken token)
        {
            using LivenessHandle? live = Liveness?.Register("settings.watch", "Applies the settings of the cluster.", _LookAgain);
            while (!token.IsCancellationRequested)
            {
                try
                {
                    // Looking again from time to time covers a notification that was lost.
                    await _Changed.WaitAsync(_LookAgain, token).ConfigureAwait(false);
                    while (_Changed.Wait(0, CancellationToken.None))
                    {
                        // One look covers all that came so far.
                    }
                    await SyncAsync(token).ConfigureAwait(false);
                    live?.Tick();
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    live?.Fail(ex.Message);
                    _Logging?.Warn(_Header + "could not read the settings of the cluster, and will look again: " + ex.Message);
                }
            }
        }

        private async Task ListenAsync(CancellationToken token)
        {
            using LivenessHandle? live = Liveness?.RegisterWaiting("settings.listener", "Hears of changed settings of the cluster.");
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await _Methods.ListenAsync(() =>
                    {
                        live?.Tick();
                        _Changed.Release();
                    }, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    live?.Fail(ex.Message);
                    _Logging?.Debug(_Header + "lost the notifications of changed settings, connecting again: " + ex.Message);
                    await Task.Delay(_Reconnect, token).ContinueWith(ignored => { }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).ConfigureAwait(false);
                }
            }
        }

        #endregion
    }
}
