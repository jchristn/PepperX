namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Runtime.CompilerServices;
    using System.Security.Cryptography.X509Certificates;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Server;
    using OpenNFS.Server.Delegations;
    using OpenNFS.Server.State;
    using PepperX.Core.Enums;
    using PepperX.Core.FileState;
    using PepperX.Core.Models;
    using PepperX.Core.Nfs;
    using PepperX.Core.Services;
    using PepperX.Warden.Core.Enums;
    using SyslogLogging;

    /// <summary>
    /// The opens and locks of NFS clients of this Warden, held by the nodes (FP9.8): with those of other Wardens, of the nodes' own
    /// NFS and SMB servers, and of SMB through Warden. The nodes decide every open and lock. This class remembers what its own
    /// clients hold, to let it go when they do. While no node answers, or while it is not known what the nodes made of an earlier
    /// call, opens and locks are delayed or refused and never granted from memory; a close or an unlock always succeeds, and is told
    /// to the nodes as soon as they answer. Client IDs, identities, and files name the tenant, so state of two tenants never meets.
    /// Thread-safe.
    /// </summary>
    internal sealed partial class WardenNfsStateStore : INfsStateStore
    {
        /// <summary>
        /// The instance ID OpenNFS puts before its keys. The nodes get the registered one instead.
        /// </summary>
        public const string LibraryInstanceId = "warden";

        /// <summary>
        /// Opens and lock owners with something held or to be told to the nodes.
        /// </summary>
        public int Count
        {
            get
            {
                lock (_Lock) return _Locks.Count + _Opens.Count;
            }
        }

        private const string _Header = "[WardenNfsState] ";
        private const string _Unknown = "This Warden does not hold it, though the nodes say so. If it restarted, the client may still take it back in the grace period.";
        private const string _PendingFile = "pending|";
        private const string _NlmTag = "nlm";
        private const int _NfsV4 = 4;
        private const int _ReclaimKeySkip = 8;
        private const int _ShareBits = 3;
        private const int _SettleAttempts = 3;
        private const long _GraceCacheMs = 1000;
        private static readonly TimeSpan _SettleInterval = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan _ReclaimRetry = TimeSpan.FromMilliseconds(500);
        private static readonly TimeSpan _ReclaimLimit = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan _ForgetClientAfter = TimeSpan.FromMinutes(10);
        private static readonly string _FilePrefix = "id|" + WardenNfsFileSystem.IdentityScheme.Length.ToString(CultureInfo.InvariantCulture) + "|" + WardenNfsFileSystem.IdentityScheme + "|";
        private static readonly string _SnapshotFilePrefix = "id|" + WardenNfsFileSystem.SnapshotIdentityScheme.Length.ToString(CultureInfo.InvariantCulture) + "|" + WardenNfsFileSystem.SnapshotIdentityScheme + "|";
        private readonly FileStateInstanceClient _Instance;
        private readonly Func<string, FrontendContainerName?> _Containers;
        private readonly Func<ulong, KeyValuePair<string, FrontendContainerName>?> _ContainersByKey;
        private readonly Func<NfsCallerContext, CancellationToken, Task<WardenNfsPrincipal?>> _Principals;
        private readonly LoggingModule? _Logging;
        private readonly object _Lock = new object();
        private readonly Dictionary<string, NfsStateLockEntry> _Locks = new Dictionary<string, NfsStateLockEntry>(StringComparer.Ordinal);
        private readonly Dictionary<string, NfsStateOpenEntry> _Opens = new Dictionary<string, NfsStateOpenEntry>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, NfsStateClientEntry> _Clients = new ConcurrentDictionary<string, NfsStateClientEntry>(StringComparer.Ordinal);
        private readonly SemaphoreSlim _GraceGate = new SemaphoreSlim(1, 1);
        private NfsGracePeriod? _Grace = null;
        private long _GraceReadMs = Int64.MinValue / 2;
        private long _Sequence = 0;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="instance">The NFS server's registration with the nodes.</param>
        /// <param name="containers">A container a client has used, by ID, or null.</param>
        /// <param name="containersByKey">A container a client has used, by the key snapshot handles hold, with its ID; or null.</param>
        /// <param name="principals">The principal of a caller, or null when it is refused.</param>
        /// <param name="logging">Logging, or null.</param>
        public WardenNfsStateStore(FileStateInstanceClient instance, Func<string, FrontendContainerName?> containers, Func<ulong, KeyValuePair<string, FrontendContainerName>?> containersByKey, Func<NfsCallerContext, CancellationToken, Task<WardenNfsPrincipal?>> principals, LoggingModule? logging)
        {
            _Instance = instance ?? throw new ArgumentNullException(nameof(instance));
            _Containers = containers ?? throw new ArgumentNullException(nameof(containers));
            _ContainersByKey = containersByKey ?? throw new ArgumentNullException(nameof(containersByKey));
            _Principals = principals ?? throw new ArgumentNullException(nameof(principals));
            _Logging = logging;
        }

        /// <summary>
        /// Forget everything: the registration it was held under was lost.
        /// </summary>
        public void Reset()
        {
            lock (_Lock)
            {
                _Locks.Clear();
                _Opens.Clear();
            }

            _Clients.Clear();
            _GraceReadMs = Int64.MinValue / 2;
        }

        /// <summary>
        /// The lock owners of NLM clients that hold locks.
        /// </summary>
        /// <returns>New list.</returns>
        public List<NfsStateLockEntry> NlmLocks()
        {
            lock (_Lock)
            {
                List<NfsStateLockEntry> found = new List<NfsStateLockEntry>();
                foreach (NfsStateLockEntry entry in _Locks.Values)
                {
                    if (entry.PrincipalKey != null && entry.Ranges.Count > 0) found.Add(entry);
                }

                return found;
            }
        }

        /// <summary>
        /// Release all locks of a lock owner on a file.
        /// </summary>
        /// <param name="entry">Lock owner.</param>
        /// <returns>Task.</returns>
        public async Task ReleaseAsync(NfsStateLockEntry entry)
        {
            ArgumentNullException.ThrowIfNull(entry);
            lock (_Lock) entry.Users++;
            try
            {
                await entry.Gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    entry.Ranges = new List<NfsStateLock>();
                    entry.Unsettled = true;
                    await SettleAsync(entry).ConfigureAwait(false);
                }
                finally
                {
                    entry.Gate.Release();
                }
            }
            finally
            {
                Return(entry);
            }
        }

        /// <summary>
        /// Take an open or the locks of an owner away from its client, as an administrator ordered.
        /// </summary>
        /// <param name="order">Order.</param>
        /// <param name="revoker">Removes them from the server's memory; null when the library has no way to.</param>
        /// <returns>Null when nothing is held any more; else why not.</returns>
        public async Task<string?> ReleaseAsync(FileHoldOrder order, NfsStateRevoker? revoker)
        {
            ArgumentNullException.ThrowIfNull(order);
            const string noWay = "This Warden cannot release what an NFSv4 client holds: its NFS server is starting, or its OpenNFS version has no way to.";
            if (order.Kind == FileHoldKindEnum.Open)
            {
                string? openKey = null;
                // Read before the open is revoked: the library removes it from this store while that runs.
                string? client = null;
                lock (_Lock)
                {
                    foreach (KeyValuePair<string, NfsStateOpenEntry> open in _Opens)
                    {
                        if (!String.Equals(OpenIdOf(open.Key), order.OpenId, StringComparison.Ordinal)) continue;
                        openKey = open.Key;
                        client = open.Value.ClientKey;
                    }
                }

                if (openKey == null) return _Unknown;
                if (revoker == null) return noWay;
                List<KeyValuePair<string, string>> locksGone = await revoker.RevokeOpenAsync(openKey, CancellationToken.None).ConfigureAwait(false);
                List<NfsStateLockEntry> owners = new List<NfsStateLockEntry>();
                lock (_Lock)
                {
                    foreach (NfsStateLockEntry entry in _Locks.Values)
                    {
                        if (!String.Equals(entry.ClientKey, client, StringComparison.Ordinal) || entry.Ranges.Count == 0) continue;
                        if (NfsStateRevoker.WentWith(locksGone, entry.Owner.OwnerHandle, entry.Ranges[0].FileKey)) owners.Add(entry);
                    }
                }

                foreach (NfsStateLockEntry entry in owners) await ReleaseAsync(entry).ConfigureAwait(false);
                await ChangeOpenAsync(openKey, open => open.Held = false).ConfigureAwait(false);
                return null;
            }

            NfsStateLockEntry? held = null;
            string? fileKey = null;
            lock (_Lock)
            {
                foreach (NfsStateLockEntry entry in _Locks.Values)
                {
                    if (!String.Equals(Own(entry.NodeClient), order.ClientId, StringComparison.Ordinal) || !IsOwner(entry.Owner, order.LockOwner)) continue;
                    // A file in a snapshot has no object ID; its owner's locks there are told apart by nothing else, and all go.
                    if (order.ObjectId > 0 && (entry.File.ObjectId != order.ObjectId || !String.Equals(entry.File.BackendName, order.Container, StringComparison.Ordinal))) continue;
                    if (order.ObjectId <= 0 && entry.File.SnapshotFile == null) continue;
                    held = entry;
                    fileKey = entry.Ranges.Count > 0 ? entry.Ranges[0].FileKey : null;
                    if (fileKey != null) break;
                }
            }

            if (held == null) return _Unknown;
            if (held.PrincipalKey == null && fileKey != null)
            {
                if (revoker == null) return noWay;
                await revoker.RevokeLocksAsync(held.ClientKey, held.Owner.OwnerHandle, fileKey, CancellationToken.None).ConfigureAwait(false);
            }

            await ReleaseAsync(held).ConfigureAwait(false);
            return null;
        }

        /// <summary>
        /// Tell the nodes what was let go while they did not answer, until cancelled.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task RunAsync(CancellationToken token)
        {
            using (PeriodicTimer timer = new PeriodicTimer(_SettleInterval))
            {
                while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                {
                    if (_Instance.InstanceId == null) continue;
                    try
                    {
                        await SettleAllAsync().ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException && ex is not OperationCanceledException)
                    {
                        _Logging?.Warn(_Header + "telling the nodes of closed files failed: " + ex.GetType().Name + ": " + ex.Message);
                    }
                }
            }
        }

        /// <inheritdoc />
        public async Task UpsertClientAsync(NfsStateClient client, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(client);
            NfsStateClientEntry entry = _Clients.GetOrAdd(client.ClientKey, _ => new NfsStateClientEntry(client));
            await entry.Gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                entry.Client = client;
                entry.Removed = false;
                // A renewal that fails is repeated by the next one; the lease has room for that.
                foreach (string tenant in entry.Tenants) await SetClientAsync(entry, tenant).ConfigureAwait(false);
            }
            finally
            {
                entry.Gate.Release();
            }
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<NfsStateClient>> FindClientsAsync(string identity, CancellationToken cancellationToken)
        {
            List<NfsStateClient> found = new List<NfsStateClient>();
            foreach (NfsStateClientEntry entry in _Clients.Values)
            {
                if (!entry.Removed && String.Equals(entry.Client.Identity, identity, StringComparison.Ordinal)) found.Add(entry.Client);
            }

            return Task.FromResult<IReadOnlyList<NfsStateClient>>(found);
        }

        /// <inheritdoc />
        public async Task RemoveClientAsync(string clientKey, CancellationToken cancellationToken)
        {
            // What was settled goes with the client's records. What was not is told to the nodes on its own.
            lock (_Lock)
            {
                foreach (NfsStateLockEntry held in new List<NfsStateLockEntry>(_Locks.Values))
                {
                    if (!String.Equals(held.ClientKey, clientKey, StringComparison.Ordinal) || held.PrincipalKey != null) continue;
                    held.Ranges = new List<NfsStateLock>();
                    if (!held.Unsettled && held.Users == 0) _Locks.Remove(held.Key);
                    else held.Unsettled = true;
                }

                foreach (NfsStateOpenEntry open in new List<NfsStateOpenEntry>(_Opens.Values))
                {
                    if (!String.Equals(open.ClientKey, clientKey, StringComparison.Ordinal)) continue;
                    open.Held = false;
                    if (!open.Unsettled) _Opens.Remove(open.Key);
                }
            }

            if (!_Clients.TryGetValue(clientKey, out NfsStateClientEntry? entry)) return;
            entry.Removed = true;
            await RemoveRecordsAsync(clientKey, entry).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<NfsStateClient>> RemoveExpiredClientsAsync(DateTimeOffset now, CancellationToken cancellationToken)
        {
            // The nodes do this for the whole cluster, and OpenNFS for its own clients.
            return Task.FromResult<IReadOnlyList<NfsStateClient>>(Array.Empty<NfsStateClient>());
        }

        /// <inheritdoc />
        public Task<NfsStateOpenResult> TryAddOpenAsync(NfsStateOpen open, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(open);
            return RecordAsync("OPEN", unanswered => AddOpenAsync(open, scope, unanswered), result => result.Succeeded);
        }

        private async Task<NfsStateOpenResult> AddOpenAsync(NfsStateOpen open, NfsStateConflictScope scope, StrongBox<bool> unanswered)
        {
            NfsStateFile? file = FileOf(open.FileKey);
            FileNfsStateRequest? request = file == null ? null : await OpenRequestAsync(file, open, scope).ConfigureAwait(false);
            if (request == null)
            {
                unanswered.Value = file != null;
                return Delayed(open);
            }

            NfsStateOpenEntry entry = new NfsStateOpenEntry(open.OpenKey, open.ClientKey, open.ShareAccess, open.ShareDeny);
            lock (_Lock) _Opens[open.OpenKey] = entry;
            await entry.Gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                request.Operation = FileNfsStateOperationEnum.AddOpen;
                request.OpenId = OpenIdOf(open.OpenKey);
                request.Sequence = Interlocked.Increment(ref _Sequence);
                request.GraceGeneration = KnownGrace();
                FileNfsStateResult? result = await SendAsync(request, true, CancellationToken.None).ConfigureAwait(false);
                if (result != null && result.Outcome == FileNfsStateOutcomeEnum.Done)
                {
                    if (IsKnown(open.ClientKey))
                    {
                        entry.Held = true;
                        return NfsStateOpenResult.Allowed;
                    }

                    // The client's lease ended meanwhile, and the open is not among what was removed with it.
                    lock (_Lock) _Opens[open.OpenKey] = entry;
                    entry.Unsettled = true;
                    return Delayed(open);
                }

                // Without an answer the nodes may have the open, or get it yet; a later removal ends both.
                entry.Unsettled = result == null;
                unanswered.Value = result == null;
                return RefusedOpen(open, result);
            }
            finally
            {
                entry.Gate.Release();
                Forget(entry);
            }
        }

        /// <inheritdoc />
        public async Task<NfsStateOpenResult> CheckOpenAsync(NfsStateOpen open, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(open);
            // OpenNFS checks before it creates a file, with a key nothing else has. TryAddOpenAsync decides once there is a file.
            if (open.FileKey.StartsWith(_PendingFile, StringComparison.Ordinal)) return NfsStateOpenResult.Allowed;
            NfsStateFile? file = FileOf(open.FileKey);
            long started = Stopwatch.GetTimestamp();
            FileNfsStateRequest? request = file == null ? null : await OpenRequestAsync(file, open, scope).ConfigureAwait(false);
            FileNfsStateResult? result = null;
            if (request != null)
            {
                request.Operation = FileNfsStateOperationEnum.CheckOpen;
                result = await SendAsync(request, false, cancellationToken).ConfigureAwait(false);
                if (result != null && result.Outcome == FileNfsStateOutcomeEnum.Done) return NfsStateOpenResult.Allowed;
            }

            // A refusal ends the OPEN here. An open that may go on is recorded when it is added.
            WardenFileCall.StartedAt(ProtocolEnum.Nfs, "OPEN", started).End(file != null && result == null ? RequestOutcomeEnum.BackendError : RequestOutcomeEnum.ClientError);
            return request == null ? Delayed(open) : RefusedOpen(open, result);
        }

        /// <inheritdoc />
        public Task UpdateOpenAsync(string openKey, uint shareAccess, uint shareDeny, CancellationToken cancellationToken)
        {
            return ChangeOpenAsync(openKey, open =>
            {
                open.Access = shareAccess;
                open.Deny = shareDeny;
            });
        }

        /// <inheritdoc />
        public Task RemoveOpenAsync(string openKey, CancellationToken cancellationToken)
        {
            return RecordAsync("CLOSE", async _ =>
            {
                await ChangeOpenAsync(openKey, open => open.Held = false).ConfigureAwait(false);
                return true;
            }, done => done);
        }

        /// <inheritdoc />
        public Task<NfsStateLockResult> TryAcquireLockAsync(NfsStateLock lockRequest, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(lockRequest);
            return RecordAsync("LOCK", unanswered => AcquireLockAsync(lockRequest, unanswered, cancellationToken), result => result.Granted);
        }

        private async Task<NfsStateLockResult> AcquireLockAsync(NfsStateLock lockRequest, StrongBox<bool> unanswered, CancellationToken cancellationToken)
        {
            NfsStateLockEntry? entry = await RentAsync(lockRequest, true, cancellationToken).ConfigureAwait(false);
            if (entry == null) return NfsStateLockResult.LimitExceededResult;
            try
            {
                await entry.Gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                try
                {
                    if ((entry.Unsettled && !await SettleAsync(entry).ConfigureAwait(false)) || (entry.PrincipalKey == null && !await BindAsync(entry.ClientKey, entry.File.TenantId).ConfigureAwait(false)))
                    {
                        unanswered.Value = true;
                        return NfsStateLockResult.LimitExceededResult;
                    }

                    FileNfsStateRequest request = LockRequestOf(entry, FileNfsStateOperationEnum.AcquireLock);
                    request.Ranges = new List<FileStateRange> { RangeOf(lockRequest) };
                    request.Sequence = Interlocked.Increment(ref _Sequence);
                    request.GraceGeneration = KnownGrace();
                    FileNfsStateResult? result = await SendAsync(request, true, CancellationToken.None).ConfigureAwait(false);
                    if (result == null)
                    {
                        entry.Unsettled = true;
                        unanswered.Value = true;
                        return NfsStateLockResult.LimitExceededResult;
                    }

                    if (result.Outcome == FileNfsStateOutcomeEnum.Done)
                    {
                        if (entry.PrincipalKey == null && !IsKnown(entry.ClientKey))
                        {
                            // The client's lease ended meanwhile, and the lock is not among what was removed with it.
                            entry.Ranges = new List<NfsStateLock>();
                            entry.Unsettled = true;
                            return NfsStateLockResult.LimitExceededResult;
                        }

                        entry.Ranges = NfsLockRanges.With(entry.Ranges, lockRequest);
                        return NfsStateLockResult.GrantedResult;
                    }

                    return result.Outcome == FileNfsStateOutcomeEnum.Conflict ? NfsStateLockResult.Denied(HolderOf(lockRequest, result)) : NfsStateLockResult.LimitExceededResult;
                }
                finally
                {
                    entry.Gate.Release();
                }
            }
            finally
            {
                Return(entry);
            }
        }

        /// <inheritdoc />
        public Task<NfsStateLockResult> TestLockAsync(NfsStateLock lockRequest, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(lockRequest);
            // A question, not a refusal: a held range is an answer.
            return RecordAsync("LOCKT", unanswered => CheckLockAsync(lockRequest, unanswered, cancellationToken), _ => true);
        }

        private async Task<NfsStateLockResult> CheckLockAsync(NfsStateLock lockRequest, StrongBox<bool> unanswered, CancellationToken cancellationToken)
        {
            NfsStateLockEntry? entry = await RentAsync(lockRequest, true, cancellationToken).ConfigureAwait(false);
            try
            {
                FileNfsStateResult? result = null;
                if (entry != null)
                {
                    FileNfsStateRequest request = LockRequestOf(entry, FileNfsStateOperationEnum.TestLock);
                    request.Ranges = new List<FileStateRange> { RangeOf(lockRequest) };
                    result = await SendAsync(request, false, cancellationToken).ConfigureAwait(false);
                    unanswered.Value = result == null;
                }

                if (result != null && result.Outcome == FileNfsStateOutcomeEnum.Done) return NfsStateLockResult.GrantedResult;
                // NLM would report a test without an answer as free.
                return NfsStateLockResult.Denied(HolderOf(lockRequest, result));
            }
            finally
            {
                if (entry != null) Return(entry);
            }
        }

        /// <inheritdoc />
        public Task ReleaseLockAsync(NfsStateLock lockRequest, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(lockRequest);
            return RecordAsync("LOCKU", async _ =>
            {
                await UnlockAsync(lockRequest).ConfigureAwait(false);
                return true;
            }, done => done);
        }

        private async Task UnlockAsync(NfsStateLock lockRequest)
        {
            // A kernel client repeats an unlock that ends in an error for ever, so this never throws.
            NfsStateLockEntry? entry = null;
            try
            {
                entry = await RentAsync(lockRequest, false, CancellationToken.None).ConfigureAwait(false);
                if (entry == null) return;
                await entry.Gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                try
                {
                    if (entry.Ranges.Count == 0 && !entry.Unsettled) return;
                    entry.Ranges = NfsLockRanges.Without(entry.Ranges, lockRequest);
                    entry.Unsettled = true;
                    await SettleAsync(entry).ConfigureAwait(false);
                }
                finally
                {
                    entry.Gate.Release();
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _Logging?.Warn(_Header + "unlock: " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                if (entry != null) Return(entry);
            }
        }

        /// <inheritdoc />
        public Task UpsertLockOwnerAsync(NfsStateLockOwner lockOwner, CancellationToken cancellationToken)
        {
            // The nodes know a lock owner by its locks.
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task RemoveLockOwnerAsync(NfsStateLockOwner lockOwner, CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<bool> TryAddDelegationAsync(NfsStateDelegation delegation, DateTimeOffset now, CancellationToken cancellationToken)
        {
            return Task.FromResult(false);
        }

        /// <inheritdoc />
        public Task RemoveDelegationAsync(string delegationKey, CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<NfsStateDelegation>> GetRecallRequestsAsync(string instanceId, CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlyList<NfsStateDelegation>>(Array.Empty<NfsStateDelegation>());
        }

        /// <inheritdoc />
        public async Task<NfsGracePeriod?> GetGracePeriodAsync(CancellationToken cancellationToken)
        {
            if (Environment.TickCount64 - Volatile.Read(ref _GraceReadMs) < _GraceCacheMs) return Volatile.Read(ref _Grace);
            await _GraceGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (Environment.TickCount64 - Volatile.Read(ref _GraceReadMs) < _GraceCacheMs) return Volatile.Read(ref _Grace);
                FileNfsStateResult? result = await SendAsync(new FileNfsStateRequest { Operation = FileNfsStateOperationEnum.ReadGrace }, false, cancellationToken).ConfigureAwait(false);
                // Without an answer the last known one stands. A change under the wrong one is refused by the nodes.
                if (result != null) NoteGrace(result.Grace);
                return Volatile.Read(ref _Grace);
            }
            finally
            {
                _GraceGate.Release();
            }
        }

        /// <inheritdoc />
        public Task<NfsGracePeriod> BeginGraceAsync(NfsGraceRequest request, CancellationToken cancellationToken)
        {
            throw new NotSupportedException("The nodes begin grace periods.");
        }

        /// <inheritdoc />
        public async Task<bool> EndGraceAsync(long generation, CancellationToken cancellationToken)
        {
            FileNfsStateResult? result = await SendAsync(new FileNfsStateRequest { Operation = FileNfsStateOperationEnum.EndGrace, GraceGeneration = generation }, false, cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref _GraceReadMs, Int64.MinValue / 2);
            return result != null && result.Value;
        }

        /// <inheritdoc />
        public Task<bool> HasReclaimableOpenAsync(string identity, string ownerKey, string fileKey, uint shareAccess, uint shareDeny, CancellationToken cancellationToken)
        {
            return CanReclaimAsync(fileKey, identity, new FileNfsStateRequest
            {
                Operation = FileNfsStateOperationEnum.CanReclaimOpen,
                OpenOwner = ownerKey,
                Access = (int)(shareAccess & _ShareBits),
                Deny = (int)(shareDeny & _ShareBits)
            }, cancellationToken);
        }

        /// <inheritdoc />
        public Task<bool> HasReclaimableLockAsync(string identity, string ownerKey, string fileKey, CancellationToken cancellationToken)
        {
            return CanReclaimAsync(fileKey, identity, new FileNfsStateRequest { Operation = FileNfsStateOperationEnum.CanReclaimLock, ReclaimKey = ownerKey }, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<int> CompleteReclaimAsync(string identity, CancellationToken cancellationToken)
        {
            // Another number than 0 only keeps the grace period running.
            NfsCallerContext? caller = WardenNfsCallerAccess.Current;
            WardenNfsPrincipal? principal = caller == null ? null : await _Principals(caller, cancellationToken).ConfigureAwait(false);
            if (principal == null) return 1;
            FileNfsStateResult? result = await SendAsync(new FileNfsStateRequest { Operation = FileNfsStateOperationEnum.CompleteReclaim, Identity = IdentityOf(principal.TenantId, identity) }, false, cancellationToken).ConfigureAwait(false);
            return result == null ? 1 : result.Remaining;
        }

        /// <inheritdoc />
        public async Task<bool> HasReclaimableConflictAsync(string fileKey, string? requesterIdentity, NfsStateIoKind kind, ulong offset, ulong length, DateTimeOffset now, CancellationToken cancellationToken)
        {
            NfsGracePeriod? grace = await GetGracePeriodAsync(cancellationToken).ConfigureAwait(false);
            if (grace == null || !grace.IsActive(DateTimeOffset.UtcNow)) return false;
            NfsStateFile? file = FileOf(fileKey);
            if (file == null) return true;
            FileNfsStateResult? result = await SendAsync(new FileNfsStateRequest
            {
                Operation = FileNfsStateOperationEnum.ConflictsWithReclaim,
                Container = file.BackendName,
                ObjectId = file.ObjectId,
                SnapshotFile = file.SnapshotFile,
                Identity = requesterIdentity == null ? null : IdentityOf(file.TenantId, requesterIdentity),
                Write = kind == NfsStateIoKind.Write,
                Ranges = new List<FileStateRange> { new FileStateRange { Offset = offset, Length = length } }
            }, false, cancellationToken).ConfigureAwait(false);
            return result == null || result.Value;
        }

        // Record a call that OpenNFS makes here once per operation of a client. An operation without an answer from the nodes is their
        // failure, not the client's.
        private static async Task<T> RecordAsync<T>(string operation, Func<StrongBox<bool>, Task<T>> body, Func<T, bool> succeeded)
        {
            WardenFileCall call = WardenFileCall.Start(ProtocolEnum.Nfs, operation);
            StrongBox<bool> unanswered = new StrongBox<bool>(false);
            try
            {
                T result = await body(unanswered).ConfigureAwait(false);
                call.End(unanswered.Value ? RequestOutcomeEnum.BackendError : succeeded(result) ? RequestOutcomeEnum.Success : RequestOutcomeEnum.ClientError);
                return result;
            }
            catch (Exception ex)
            {
                call.End(ex is OperationCanceledException ? RequestOutcomeEnum.ClientError : WardenFileCall.OutcomeOf(ex), ex);
                throw;
            }
        }

        private async Task<bool> CanReclaimAsync(string fileKey, string identity, FileNfsStateRequest request, CancellationToken token)
        {
            NfsStateFile? file = FileOf(fileKey);
            if (file == null) return false;
            request.Container = file.BackendName;
            request.ObjectId = file.ObjectId;
            request.SnapshotFile = file.SnapshotFile;
            request.Identity = IdentityOf(file.TenantId, identity);
            // A client that is told no gives the lock up, so an unreachable node is worth waiting for.
            DateTime deadline = DateTime.UtcNow.Add(_ReclaimLimit);
            while (true)
            {
                FileNfsStateResult? result = await SendAsync(request, false, token).ConfigureAwait(false);
                if (result != null) return result.Value;
                if (DateTime.UtcNow >= deadline) return false;
                await Task.Delay(_ReclaimRetry, token).ConfigureAwait(false);
            }
        }

        private async Task ChangeOpenAsync(string openKey, Action<NfsStateOpenEntry> change)
        {
            NfsStateOpenEntry? entry;
            lock (_Lock) _Opens.TryGetValue(openKey, out entry);
            if (entry == null) return;
            await entry.Gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                change(entry);
                entry.Unsettled = true;
                await SettleAsync(entry).ConfigureAwait(false);
            }
            finally
            {
                entry.Gate.Release();
                Forget(entry);
            }
        }

        // The nodes get what the client has now, after everything sent before. The gate is held.
        private async Task<bool> SettleAsync(NfsStateOpenEntry entry)
        {
            FileNfsStateRequest request = new FileNfsStateRequest
            {
                Operation = entry.Held ? FileNfsStateOperationEnum.SetOpen : FileNfsStateOperationEnum.RemoveOpen,
                OpenId = OpenIdOf(entry.Key),
                Access = (int)(entry.Access & _ShareBits),
                Deny = (int)(entry.Deny & _ShareBits),
                Sequence = Interlocked.Increment(ref _Sequence)
            };
            FileNfsStateResult? result = await SendAsync(request, true, CancellationToken.None).ConfigureAwait(false);
            if (result == null || result.Outcome == FileNfsStateOutcomeEnum.Stale) return false;
            entry.Unsettled = false;
            return true;
        }

        // The nodes get the ranges the owner has now, after everything sent before. The gate is held. It adds nothing to what was
        // granted, so it can always be done.
        private async Task<bool> SettleAsync(NfsStateLockEntry entry)
        {
            for (int attempt = 0; attempt < _SettleAttempts; attempt++)
            {
                FileNfsStateRequest request = LockRequestOf(entry, FileNfsStateOperationEnum.SetLocks);
                request.Ranges = new List<FileStateRange>();
                foreach (NfsStateLock held in entry.Ranges) request.Ranges.Add(RangeOf(held));
                request.Sequence = Interlocked.Increment(ref _Sequence);
                FileNfsStateResult? result = await SendAsync(request, true, CancellationToken.None).ConfigureAwait(false);
                if (result == null) return false;
                if (result.Outcome != FileNfsStateOutcomeEnum.Done) continue;
                if (!result.Value && entry.Ranges.Count > 0)
                {
                    _Logging?.Warn(_Header + "locks on " + entry.File.Description + " of container " + entry.File.ContainerId + " were lost to another client");
                    entry.Ranges = new List<NfsStateLock>();
                }

                entry.Unsettled = false;
                return true;
            }

            return false;
        }

        private async Task SettleAllAsync()
        {
            List<NfsStateLockEntry> locks = new List<NfsStateLockEntry>();
            List<NfsStateOpenEntry> opens = new List<NfsStateOpenEntry>();
            lock (_Lock)
            {
                foreach (NfsStateLockEntry entry in _Locks.Values)
                {
                    if (!entry.Unsettled) continue;
                    entry.Users++;
                    locks.Add(entry);
                }

                foreach (NfsStateOpenEntry entry in _Opens.Values)
                {
                    if (entry.Unsettled) opens.Add(entry);
                }
            }

            bool answered = true;
            foreach (NfsStateLockEntry entry in locks)
            {
                try
                {
                    if (!answered) continue;
                    await entry.Gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                    try
                    {
                        if (entry.Unsettled) answered = await SettleAsync(entry).ConfigureAwait(false);
                    }
                    finally
                    {
                        entry.Gate.Release();
                    }
                }
                finally
                {
                    Return(entry);
                }
            }

            foreach (NfsStateOpenEntry entry in opens)
            {
                if (!answered) return;
                await entry.Gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                try
                {
                    if (entry.Unsettled) answered = await SettleAsync(entry).ConfigureAwait(false);
                }
                finally
                {
                    entry.Gate.Release();
                    Forget(entry);
                }
            }

            DateTimeOffset old = DateTimeOffset.UtcNow.Subtract(_ForgetClientAfter);
            foreach (KeyValuePair<string, NfsStateClientEntry> pair in _Clients)
            {
                if (!answered) return;
                if (pair.Value.Removed) answered = await RemoveRecordsAsync(pair.Key, pair.Value).ConfigureAwait(false);
                else if (pair.Value.Client.ExpiresUtc < old) _Clients.TryRemove(pair);
            }
        }

        private async Task<bool> RemoveRecordsAsync(string clientKey, NfsStateClientEntry entry)
        {
            await entry.Gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                foreach (string tenant in new List<string>(entry.Tenants))
                {
                    FileNfsStateResult? result = await SendAsync(new FileNfsStateRequest { Operation = FileNfsStateOperationEnum.RemoveClient, ClientId = Own(NodeClientOf(tenant, clientKey, null)) }, true, CancellationToken.None).ConfigureAwait(false);
                    if (result == null) return false;
                    entry.Tenants.Remove(tenant);
                }

                if (entry.Removed) _Clients.TryRemove(new KeyValuePair<string, NfsStateClientEntry>(clientKey, entry));
                return true;
            }
            finally
            {
                entry.Gate.Release();
            }
        }

        // The client must have a record with a lease before it holds anything in a tenant, so that what it holds ends with it.
        private async Task<bool> BindAsync(string clientKey, string tenantId)
        {
            if (!_Clients.TryGetValue(clientKey, out NfsStateClientEntry? entry) || entry.Removed) return false;
            await entry.Gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                if (entry.Removed) return false;
                if (entry.Tenants.Contains(tenantId)) return true;
                // A record made without an answer holds nothing and ends with its lease.
                bool set = await SetClientAsync(entry, tenantId).ConfigureAwait(false);
                if (set) entry.Tenants.Add(tenantId);
                return set;
            }
            finally
            {
                entry.Gate.Release();
            }
        }

        private bool IsKnown(string clientKey)
        {
            return _Clients.TryGetValue(clientKey, out NfsStateClientEntry? entry) && !entry.Removed;
        }

        private async Task<bool> SetClientAsync(NfsStateClientEntry entry, string tenantId)
        {
            NfsStateClient client = entry.Client;
            FileNfsStateResult? result = await SendAsync(new FileNfsStateRequest
            {
                Operation = FileNfsStateOperationEnum.SetClient,
                ClientId = Own(NodeClientOf(tenantId, client.ClientKey, null)),
                Identity = IdentityOf(tenantId, client.Identity),
                ClientProtocol = client.Protocol,
                // Times go as spans: the clocks of the nodes and of Warden may differ.
                ExpiresInMs = client.ExpiresUtc.HasValue ? (long)Math.Max(0, (client.ExpiresUtc.Value - DateTimeOffset.UtcNow).TotalMilliseconds) : null
            }, true, CancellationToken.None).ConfigureAwait(false);
            return result != null && result.Outcome == FileNfsStateOutcomeEnum.Done;
        }

        private async Task<FileNfsStateRequest?> OpenRequestAsync(NfsStateFile file, NfsStateOpen open, NfsStateConflictScope scope)
        {
            if (!await BindAsync(open.ClientKey, file.TenantId).ConfigureAwait(false)) return null;
            return new FileNfsStateRequest
            {
                Container = file.BackendName,
                ObjectId = file.ObjectId,
                SnapshotFile = file.SnapshotFile,
                ClientId = Own(NodeClientOf(file.TenantId, open.ClientKey, null)),
                OpenOwner = open.OwnerKey,
                Access = (int)(open.ShareAccess & _ShareBits),
                Deny = (int)(open.ShareDeny & _ShareBits),
                // OpenNFS checks its own opens by handle, and a snapshot's file has one for each folder it is reached through.
                OtherInstancesOnly = scope == NfsStateConflictScope.OtherInstances && file.SnapshotFile == null
            };
        }

        private async Task<FileNfsStateResult?> SendAsync(FileNfsStateRequest request, bool changes, CancellationToken token)
        {
            FileNfsStateResult? result;
            try
            {
                result = await _Instance.NfsAsync(request, changes, token).ConfigureAwait(false);
            }
            catch (FileStateDeniedException ex)
            {
                // The container is gone, or the request is one the nodes do not take. Nothing is held for it: an unlock or a close is
                // done, and anything else refused.
                _Logging?.Debug(_Header + ex.Message);
                bool lets = request.Operation == FileNfsStateOperationEnum.SetLocks || request.Operation == FileNfsStateOperationEnum.RemoveOpen || request.Operation == FileNfsStateOperationEnum.SetOpen || request.Operation == FileNfsStateOperationEnum.RemoveClient;
                return new FileNfsStateResult { Outcome = lets ? FileNfsStateOutcomeEnum.Done : FileNfsStateOutcomeEnum.LimitReached, Value = lets };
            }

            if (result != null && result.Outcome == FileNfsStateOutcomeEnum.Grace) NoteGrace(result.Grace);
            return result;
        }

        private async Task<NfsStateLockEntry?> RentAsync(NfsStateLock held, bool create, CancellationToken token)
        {
            NfsStateFile? file = FileOf(held.FileKey);
            if (file == null) return null;
            string? reclaimKey = null;
            string? principalKey = null;
            // An NLM caller can also name itself like the key of an NFSv4 client. Only the call says which of the two it is.
            NfsCallerContext? caller = WardenNfsCallerAccess.Current;
            string identity;
            if (caller == null || caller.ProtocolVersion == _NfsV4)
            {
                caller = null;
                if (!_Clients.TryGetValue(held.ClientKey, out NfsStateClientEntry? client)) return null;
                ReadOnlySpan<byte> handle = held.Owner.OwnerHandle.Span;
                reclaimKey = Convert.ToHexString(handle.Length > _ReclaimKeySkip ? handle.Slice(_ReclaimKeySkip) : handle);
                identity = IdentityOf(file.TenantId, client.Client.Identity);
            }
            else
            {
                // An NLM caller names itself as it likes. Two callers with one name are the same only as the same principal.
                WardenNfsPrincipal? principal = await _Principals(caller, token).ConfigureAwait(false);
                if (principal == null || !String.Equals(principal.TenantId, file.TenantId, StringComparison.Ordinal)) return null;
                principalKey = principal.Key;
                identity = NlmIdentityOf(file.TenantId, principalKey, held.Owner.CallerName);
            }

            string nodeClient = NodeClientOf(file.TenantId, held.ClientKey, principalKey);
            string key = nodeClient + "|" + held.OwnerKey + "|" + held.FileKey;
            lock (_Lock)
            {
                if (!_Locks.TryGetValue(key, out NfsStateLockEntry? entry))
                {
                    if (!create) return null;
                    entry = new NfsStateLockEntry(key, file, held.Owner, held.ClientKey, nodeClient, identity, reclaimKey, principalKey);
                    _Locks[key] = entry;
                }

                entry.Users++;
                if (caller != null) entry.Caller ??= Detached(caller);
                return entry;
            }
        }

        // A caller to ask about after its connection, which owns its certificate, is gone.
        private static NfsCallerContext Detached(NfsCallerContext caller)
        {
            X509Certificate2? certificate = caller.ClientCertificate == null ? null : X509CertificateLoader.LoadCertificate(caller.ClientCertificate.RawData);
            return new NfsCallerContext(caller.Transport, caller.RemoteEndPoint, caller.LocalEndPoint, caller.AuthFlavor, caller.ProtocolVersion, caller.MinorVersion, caller.AuthSys, caller.GssPrincipal, caller.GssService, certificate);
        }

        private void Return(NfsStateLockEntry entry)
        {
            lock (_Lock)
            {
                entry.Users--;
                if (entry.Users == 0 && entry.Ranges.Count == 0 && !entry.Unsettled && _Locks.TryGetValue(entry.Key, out NfsStateLockEntry? current) && ReferenceEquals(current, entry)) _Locks.Remove(entry.Key);
            }
        }

        private void Forget(NfsStateOpenEntry entry)
        {
            lock (_Lock)
            {
                if (!entry.Held && !entry.Unsettled && _Opens.TryGetValue(entry.Key, out NfsStateOpenEntry? current) && ReferenceEquals(current, entry)) _Opens.Remove(entry.Key);
            }
        }

        private FileNfsStateRequest LockRequestOf(NfsStateLockEntry entry, FileNfsStateOperationEnum operation)
        {
            return new FileNfsStateRequest
            {
                Operation = operation,
                Container = entry.File.BackendName,
                ObjectId = entry.File.ObjectId,
                SnapshotFile = entry.File.SnapshotFile,
                ClientId = Own(entry.NodeClient),
                Identity = entry.Identity,
                ReclaimKey = entry.ReclaimKey,
                LockOwner = new FileNfsLockOwner { Caller = entry.Owner.CallerName, ProcessId = entry.Owner.ProcessId, Handle = Convert.ToHexString(entry.Owner.OwnerHandle.Span) }
            };
        }

        private static FileStateRange RangeOf(NfsStateLock held)
        {
            return new FileStateRange { Offset = held.Range.Offset, Length = held.Range.Length, Exclusive = held.Exclusive };
        }

        // The conflicting lock to report. It may be of another tenant's client only in name: a file is in one tenant's container.
        private static NfsStateLock HolderOf(NfsStateLock request, FileNfsStateResult? result)
        {
            NfsLockOwner owner = new NfsLockOwner(LibraryInstanceId, new byte[] { 0 }, 0);
            if (result?.Holder == null || result.Held == null) return new NfsStateLock(request.FileKey, LibraryInstanceId, LibraryInstanceId, owner, request.Range, true);
            if (!String.IsNullOrWhiteSpace(result.Holder.Caller) && result.Holder.Handle.Length > 1) owner = new NfsLockOwner(result.Holder.Caller, Convert.FromHexString(result.Holder.Handle), result.Holder.ProcessId);
            return new NfsStateLock(request.FileKey, LibraryInstanceId, LibraryInstanceId, owner, new NfsLockRange(result.Held.Offset, result.Held.Length), result.Held.Exclusive);
        }

        // OpenNFS answers NFS4ERR_DELAY for this one, and the client tries again.
        private static NfsStateOpenResult Delayed(NfsStateOpen open)
        {
            return NfsStateOpenResult.DelegationConflict(new NfsStateDelegation(LibraryInstanceId, open.FileKey, LibraryInstanceId, LibraryInstanceId, NfsDelegationKind.Write));
        }

        private static NfsStateOpenResult RefusedOpen(NfsStateOpen open, FileNfsStateResult? result)
        {
            if (result == null || result.Outcome != FileNfsStateOutcomeEnum.Conflict || result.Delegated) return Delayed(open);
            return NfsStateOpenResult.ShareConflict(new NfsStateOpen(LibraryInstanceId, open.FileKey, LibraryInstanceId, LibraryInstanceId, LibraryInstanceId, _ShareBits, _ShareBits));
        }

        private long KnownGrace()
        {
            NfsGracePeriod? grace = Volatile.Read(ref _Grace);
            return grace != null && grace.IsActive(DateTimeOffset.UtcNow) ? grace.Generation : 0;
        }

        private void NoteGrace(FileStateGrace? grace)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            Volatile.Write(ref _Grace, grace == null ? null : new NfsGracePeriod(Math.Max(1, grace.Generation), now.AddMilliseconds(-grace.ElapsedMs), now.AddMilliseconds(grace.RemainingMs), NfsGraceReason.InstanceRestarted, null));
            Volatile.Write(ref _GraceReadMs, Environment.TickCount64);
        }

        // id|<scheme length>|pepperx-warden|<container ID>/<object ID>
        private NfsStateFile? FileOf(string fileKey)
        {
            if (fileKey.StartsWith(_SnapshotFilePrefix, StringComparison.Ordinal))
            {
                if (!WardenNfsSnapshotSourceId.TryParse(WardenNfsSnapshotSourceId.Prefix + fileKey.Substring(_SnapshotFilePrefix.Length), out WardenNfsSnapshotSourceId old) || old.IsList) return null;
                KeyValuePair<string, FrontendContainerName>? of = _ContainersByKey(old.ContainerKey);
                // The folder it was reached through does not count: it is the same file.
                return of == null ? null : new NfsStateFile(of.Value.Value.TenantId, of.Value.Key, of.Value.Value.BackendName, 0, SnapshotTreeNode.StateNameOf(old.SnapshotKey, old.NodeId));
            }

            if (!fileKey.StartsWith(_FilePrefix, StringComparison.Ordinal)) return null;
            int slash = fileKey.LastIndexOf('/');
            if (slash <= _FilePrefix.Length || !Int64.TryParse(fileKey.AsSpan(slash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out long objectId) || objectId <= 0) return null;
            string containerId = fileKey.Substring(_FilePrefix.Length, slash - _FilePrefix.Length);
            FrontendContainerName? container = _Containers(containerId);
            return container == null ? null : new NfsStateFile(container.TenantId, containerId, container.BackendName, objectId);
        }

        private static bool IsOwner(NfsLockOwner owner, FileNfsLockOwner? asked)
        {
            return asked != null && owner.ProcessId == asked.ProcessId && String.Equals(owner.CallerName, asked.Caller, StringComparison.Ordinal)
                && String.Equals(Convert.ToHexString(owner.OwnerHandle.Span), asked.Handle, StringComparison.OrdinalIgnoreCase);
        }

        private static string Bare(string key)
        {
            int bar = key.IndexOf('|', StringComparison.Ordinal);
            return bar < 0 ? key : key.Substring(bar + 1);
        }

        private string Own(string key)
        {
            return (_Instance.InstanceId ?? LibraryInstanceId) + "|" + key;
        }

        private string OpenIdOf(string openKey)
        {
            return Own(Bare(openKey));
        }

        private static string NodeClientOf(string tenantId, string clientKey, string? principalKey)
        {
            return tenantId + "|" + (principalKey == null ? "v4" : _NlmTag + "|" + NameOf(principalKey)) + "|" + Bare(clientKey);
        }

        private static string IdentityOf(string tenantId, string identity)
        {
            return FileSystemApiService.RemoteIdentityPrefix + tenantId + ":" + identity;
        }

        private static string NlmIdentityOf(string tenantId, string principalKey, string caller)
        {
            return FileSystemApiService.RemoteIdentityPrefix + tenantId + ":" + _NlmTag + ":" + NameOf(principalKey) + ":" + caller;
        }

        // A principal's key may hold a Kerberos name; its hash has a fixed length and no separators.
        private static string NameOf(string principalKey)
        {
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(principalKey)), 0, 16);
        }
    }
}
