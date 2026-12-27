namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Jobs;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// Open handles and unlink while open (archive/FILE_PROTOCOLS_PLAN.md F26, FP3.11), the API a file protocol host calls by object ID:
    /// <see cref="OpenAsync"/> when it opens an object (OpenNFS <c>RetainObjectAsync</c>, OpenCIFS <c>CreateAsync</c>),
    /// reads and writes through <see cref="FileDataService"/> by the same object ID, and <see cref="CloseAsync"/> when the handle
    /// closes (OpenNFS <c>ReleaseObjectAsync</c>, OpenCIFS <c>CloseAsync</c>). Removing the object's last name while any handle
    /// remains, on any controller and through any protocol (<see cref="FsNamespaceService.RemoveAsync"/>, a rename that replaces
    /// it, an S3, REST, WebSocket, or MCP delete), takes the name away at once and defers the delete: the object keeps its
    /// content, readable and writable by object ID, until its last handle closes or the controller holding it loses its lease.
    /// Each unlinked object is a <c>DeferredDelete</c> job (archive/FILE_PROTOCOLS_PLAN.md F27) that frees it once no live handle holds
    /// it (<see cref="ReapObjectAsync"/>); this service's own loop, a liveness loop named <c>files.handle-lease</c>, only renews
    /// this controller's handle lease, removes handles whose lease lapsed, and reports the pending count. One instance per
    /// controller. Thread-safe.
    /// </summary>
    public sealed class FsHandleService : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Name of the handle lease loop in the liveness registry.
        /// </summary>
        public const string LoopName = "files.handle-lease";

        /// <summary>
        /// True when the metadata database can hold objects open.
        /// </summary>
        public bool Available
        {
            get
            {
                return _Db.DeferredDeletes != null;
            }
        }

        /// <summary>
        /// True when objects can be held open (the same as <see cref="Available"/>).
        /// </summary>
        public bool Enabled
        {
            get
            {
                return Available;
            }
        }

        /// <summary>
        /// This controller's node ID; its handles are counted while its lease lasts.
        /// </summary>
        public string NodeId { get; }

        /// <summary>
        /// The handle lease, from <c>Files.LockLeaseSeconds</c>.
        /// </summary>
        public TimeSpan Lease
        {
            get
            {
                return TimeSpan.FromSeconds(_Settings.Files.LockLeaseSeconds);
            }
        }

        #endregion

        #region Private-Members

        private const string _Header = "[FsHandleService] ";
        private const int _RenewalsPerLease = 3;
        private const string _ReasonClose = "close";
        private const string _ReasonReaper = "reaper";
        private const int _DefaultList = 1000;
        private readonly IMetadataDatabaseDriver _Db;
        private readonly ObjectDeleteService _Deletes;
        private readonly PepperXSettings _Settings;
        private readonly FileDataService? _FileData;
        private readonly TimeProvider _Clock;
        private readonly LoggingModule? _Logging;
        private Timer? _Timer;
        private LivenessHandle? _Loop;
        private int _Running;
        private int _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate. Call <see cref="Start"/> to run the handle lease loop.
        /// </summary>
        /// <param name="db">Metadata database.</param>
        /// <param name="deletes">Delete service, which reclaims freed objects.</param>
        /// <param name="settings">Settings; the Files section is read live.</param>
        /// <param name="nodeId">This controller's node ID.</param>
        /// <param name="fileData">This controller's file data path, told of each open and close (write sessions, and a close commits buffered writes), or null.</param>
        /// <param name="clock">Clock for leases; null for the system clock.</param>
        /// <param name="logging">Logging, or null.</param>
        public FsHandleService(IMetadataDatabaseDriver db, ObjectDeleteService deletes, PepperXSettings settings, string nodeId, FileDataService? fileData = null, TimeProvider? clock = null, LoggingModule? logging = null)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Deletes = deletes ?? throw new ArgumentNullException(nameof(deletes));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            if (String.IsNullOrEmpty(nodeId)) throw new ArgumentNullException(nameof(nodeId));
            NodeId = nodeId;
            _FileData = fileData;
            _Clock = clock ?? TimeProvider.System;
            _Logging = logging;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start the handle lease loop: every third of <c>Files.LockLeaseSeconds</c> it renews this controller's handle lease,
        /// removes handles whose lease lapsed, and reports the pending count. The objects themselves are freed by their
        /// <c>DeferredDelete</c> jobs.
        /// </summary>
        /// <param name="liveness">Registry the loop reports its ticks to, or null.</param>
        public void Start(LivenessRegistry? liveness = null)
        {
            if (!Available || _Timer != null) return;
            TimeSpan interval = TickInterval();
            if (liveness != null) _Loop = liveness.Register(LoopName, "Renews this controller's file handle lease and removes handles whose lease lapsed (F26).", interval);
            _Timer = new Timer(_ => Tick(), null, interval, interval);
        }

        /// <summary>
        /// One pass of the handle lease loop: renew this controller's lease, remove lapsed handles, report the pending count.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Handles removed because their controller's lease lapsed.</returns>
        public async Task<int> RenewLeaseAsync(CancellationToken token = default)
        {
            IDeferredDeleteMethods deferred = Require();
            DateTimeOffset now = _Clock.GetUtcNow();
            await deferred.RenewAsync(NodeId, Lease, now, token).ConfigureAwait(false);
            int expired = await deferred.ExpireHandlesAsync(now, token).ConfigureAwait(false);
            if (expired > 0) _Logging?.Warn(_Header + expired + " open handle(s) of controllers whose lease lapsed were released");
            FsDeferredDeleteStatistics stats = await deferred.ReadStatisticsAsync(token).ConfigureAwait(false);
            FileDataTelemetry.SetDeferredPending(stats.Pending);
            return expired;
        }

        /// <summary>
        /// Open a handle on an object (NFSv4 <c>OPEN</c>, SMB <c>CREATE</c>). The object may already be unlinked (a second handle
        /// of a client that holds one).
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The handle, to give to <see cref="CloseAsync"/>.</returns>
        /// <exception cref="ObjectNotFoundException">No current object has the ID.</exception>
        /// <exception cref="NotSupportedException">The metadata database cannot hold objects open.</exception>
        public async Task<FsOpenHandle> OpenAsync(long objectId, CancellationToken token = default)
        {
            IDeferredDeleteMethods deferred = Require();
            Extent current = await _Db.Extents.ReadCurrentByObjectIdAsync(objectId, token).ConfigureAwait(false) ?? throw NotFound(objectId);
            DateTimeOffset now = _Clock.GetUtcNow();
            FsOpenHandle handle = new FsOpenHandle
            {
                HandleKey = IdGenerator.GenerateHandleId(),
                ContainerId = current.ContainerId,
                ObjectId = objectId,
                NodeId = NodeId,
                OpenedUtc = now
            };
            await deferred.RegisterHandleAsync(handle, Lease, now, token).ConfigureAwait(false);
            // The reaper may have freed the object between the read and the registration: then the handle holds nothing.
            if (await _Db.Extents.ReadCurrentByObjectIdAsync(objectId, token).ConfigureAwait(false) == null)
            {
                await deferred.ReleaseHandleAsync(handle.HandleKey, token).ConfigureAwait(false);
                throw NotFound(objectId);
            }
            _FileData?.Open(objectId);
            return handle;
        }

        /// <summary>
        /// Close a handle (NFSv4 <c>CLOSE</c> or lease expiry, SMB <c>CLOSE</c>): this controller's buffered writes to the object
        /// are committed first, then the handle goes, and an unlinked object that no live handle holds any more is freed now.
        /// Closing a handle twice, or one whose object is gone, is harmless.
        /// </summary>
        /// <param name="handle">The handle <see cref="OpenAsync"/> returned.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when this close freed the object (it was the last handle on an unlinked object).</returns>
        public async Task<bool> CloseAsync(FsOpenHandle handle, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(handle);
            IDeferredDeleteMethods deferred = Require();
            if (_FileData != null)
            {
                try
                {
                    await _FileData.CloseAsync(handle.ObjectId, token).ConfigureAwait(false);
                }
                catch (ObjectNotFoundException)
                {
                    // The object is gone (freed with its container, or deleted in a versioned container): nothing to commit.
                }
            }
            await deferred.ReleaseHandleAsync(handle.HandleKey, token).ConfigureAwait(false);
            DeferredDeleteReap reap = await deferred.ReapAsync(_Clock.GetUtcNow(), 1, handle.ContainerId, handle.ObjectId, false, token).ConfigureAwait(false);
            await FinishAsync(reap, _ReasonClose, token).ConfigureAwait(false);
            return reap.Tombstoned.Count > 0;
        }

        /// <summary>
        /// Whether an object has a handle whose controller holds a lease, on any controller.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="objectId">Object ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when open.</returns>
        public Task<bool> IsOpenAsync(string containerId, long objectId, CancellationToken token = default)
        {
            return Require().IsOpenAsync(containerId, objectId, _Clock.GetUtcNow(), token);
        }

        /// <summary>
        /// A full reaper pass, run on demand (an operator's "free now", and tests): renew this controller's handle lease, then
        /// free unlinked objects no live handle holds, in batches of <c>Files.DeferredDeleteBatchSize</c>, until none is left to
        /// free. Their <c>DeferredDelete</c> jobs complete with them.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What the pass did.</returns>
        public async Task<FsReapResult> ReapAsync(CancellationToken token = default)
        {
            IDeferredDeleteMethods deferred = Require();
            FsReapResult result = new FsReapResult();
            DateTimeOffset now = _Clock.GetUtcNow();
            await deferred.RenewAsync(NodeId, Lease, now, token).ConfigureAwait(false);
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int batch = _Settings.Files.DeferredDeleteBatchSize;
                DeferredDeleteReap reap = await deferred.ReapAsync(now, batch, null, null, false, token).ConfigureAwait(false);
                result.HandlesExpired += reap.HandlesExpired;
                result.Freed += reap.Tombstoned.Count;
                foreach (Extent tomb in reap.Tombstoned) result.FreedBytes += tomb.SizeBytes;
                await FinishAsync(reap, _ReasonReaper, token).ConfigureAwait(false);
                if (reap.Tombstoned.Count < batch) break;
            }
            if (result.HandlesExpired > 0) _Logging?.Warn(_Header + result.HandlesExpired + " open handle(s) of controllers whose lease lapsed were released");
            FsDeferredDeleteStatistics stats = await deferred.ReadStatisticsAsync(token).ConfigureAwait(false);
            FileDataTelemetry.SetDeferredPending(stats.Pending);
            return result;
        }

        /// <summary>
        /// Free one unlinked object now if no live handle holds it (judged by this service's clock), without the rest of a
        /// reaper pass: no lease renewal and no removal of other controllers' lapsed handles.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="objectId">Object ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the object was freed.</returns>
        public async Task<bool> ReapObjectAsync(string containerId, long objectId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            IDeferredDeleteMethods deferred = Require();
            DeferredDeleteReap reap = await deferred.ReapAsync(_Clock.GetUtcNow(), 1, containerId, objectId, false, token).ConfigureAwait(false);
            await FinishAsync(reap, _ReasonReaper, token).ConfigureAwait(false);
            return reap.Tombstoned.Count > 0;
        }

        /// <summary>
        /// The objects unlinked while open and not yet freed, oldest first.
        /// </summary>
        /// <param name="containerId">Only this container, or null.</param>
        /// <param name="maxResults">Most rows, 1 or more.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Deferred deletes.</returns>
        public Task<IReadOnlyList<FsDeferredDelete>> ListDeferredAsync(string? containerId = null, int maxResults = _DefaultList, CancellationToken token = default)
        {
            return Require().ListAsync(containerId, maxResults, token);
        }

        /// <summary>
        /// Counts of unlinked objects and recorded handles, cluster-wide.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Counts.</returns>
        public Task<FsDeferredDeleteStatistics> GetStatisticsAsync(CancellationToken token = default)
        {
            return Require().ReadStatisticsAsync(token);
        }

        /// <summary>
        /// Stop the handle lease loop. Handles this controller holds stay recorded until they close or its lease lapses.
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _Disposed, 1) != 0) return;
            _Timer?.Dispose();
            _Timer = null;
            _Loop?.Dispose();
            _Loop = null;
        }

        #endregion

        #region Private-Methods

        private IDeferredDeleteMethods Require()
        {
            return _Db.DeferredDeletes ?? throw new NotSupportedException("This metadata database cannot hold objects open.");
        }

        private static ObjectNotFoundException NotFound(long objectId)
        {
            return new ObjectNotFoundException(String.Empty, "object " + objectId);
        }

        private async Task FinishAsync(DeferredDeleteReap reap, string reason, CancellationToken token)
        {
            long bytes = 0;
            foreach (Extent tomb in reap.Tombstoned)
            {
                bytes += tomb.SizeBytes;
                try
                {
                    await _Deletes.FinishTombstonedAsync(tomb, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // The janitor finishes a tombstone it finds later.
                    _Logging?.Warn(_Header + "finishing freed object " + tomb.ObjectId + " (" + tomb.Id + ") failed, left to the janitor: " + ex.Message);
                }
            }
            FileDataTelemetry.RecordDeferredFreed(reason, reap.Tombstoned.Count, bytes);
            if (reap.Tombstoned.Count > 0) _Logging?.Debug(_Header + reap.Tombstoned.Count + " unlinked object(s) freed (" + reason + ")");
        }

        private TimeSpan TickInterval()
        {
            return TimeSpan.FromSeconds((double)_Settings.Files.LockLeaseSeconds / _RenewalsPerLease);
        }

        private void Tick()
        {
            if (Volatile.Read(ref _Disposed) != 0) return;
            if (Interlocked.Exchange(ref _Running, 1) != 0) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    await RenewLeaseAsync(CancellationToken.None).ConfigureAwait(false);
                    _Loop?.Tick();
                    TimeSpan interval = TickInterval();
                    _Timer?.Change(interval, interval);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _Loop?.Fail(ex.Message);
                    _Logging?.Warn(_Header + "handle lease renewal failed: " + ex.Message);
                }
                finally
                {
                    Interlocked.Exchange(ref _Running, 0);
                }
            });
        }

        #endregion
    }
}
