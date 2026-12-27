namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;
    using OpenNFS.Server;
    using OpenNFS.Server.State;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.FileState;
    using PepperX.Core.Models;
    using PepperX.Core.Nfs;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// File protocol state of servers outside the cluster (archive/FILE_PROTOCOLS_PLAN.md FP9.8, FP10.6): Warden's NFS and SMB servers keep
    /// their opens, locks, share modes, and pending deletes here, in the same state the controllers' own servers use. Each such
    /// server is an instance with a lease and a token; it can change only what it holds itself.
    /// </summary>
    public sealed partial class FileSystemApiService
    {
        #region Public-Members

        /// <summary>
        /// Identities of clients of servers outside the cluster start with this, so they never match a client of a controller.
        /// </summary>
        public const string RemoteIdentityPrefix = "warden:";

        /// <summary>
        /// IDs of instances of servers outside the cluster start with this.
        /// </summary>
        public const string RemoteInstancePrefix = "warden-";

        /// <summary>
        /// Longest wait of a <see cref="FileSmbStateOperationEnum.Wait"/>, in milliseconds.
        /// </summary>
        public const int MaxStateWaitMs = 30000;

        #endregion

        #region Private-Members

        private const int _MinSecretLength = 32;
        private const int _MaxSecretLength = 256;
        private const int _MaxInstanceLength = 128;
        private const int _MaxIdentityLength = 2048;
        private const int _MaxDeleteByLength = 1024;
        private const int _MaxStateRanges = 65536;
        private const int _MaxClientNameLength = 512;
        private const int _TokenBytes = 32;
        private const int _LiveCacheMs = 1000;
        // Reads change nothing, so an instance found live a moment ago may read; every change is checked in its own transaction.
        private readonly ConcurrentDictionary<string, long> _LiveUntil = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Register an instance, or take it over after a restart. What an NFS instance held is kept for its clients to reclaim in a
        /// grace period; what an SMB instance held is released.
        /// </summary>
        /// <param name="instanceId">Instance.</param>
        /// <param name="request">Protocol, secret, and lease.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The instance with its token.</returns>
        /// <exception cref="PepperXException">Conflict when the ID belongs to another server.</exception>
        public async Task<FileStateInstance> RegisterInstanceAsync(string instanceId, FileStateInstanceRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            FileStateService state = RemoteState();
            RequireInstanceId(instanceId);
            if (String.IsNullOrEmpty(request.Secret) || request.Secret.Length < _MinSecretLength || request.Secret.Length > _MaxSecretLength)
                throw new ArgumentException("Secret must be " + _MinSecretLength + " to " + _MaxSecretLength + " characters.");
            int seconds = request.LeaseSeconds ?? _Settings.Files.LockLeaseSeconds;
            if (seconds < FilesSettings.MinLockLeaseSeconds || seconds > FilesSettings.MaxLockLeaseSeconds)
                throw new ArgumentException("LeaseSeconds must be " + FilesSettings.MinLockLeaseSeconds + " to " + FilesSettings.MaxLockLeaseSeconds + ".");

            string issued = Convert.ToHexString(RandomNumberGenerator.GetBytes(_TokenBytes));
            FileStateGuard guard = new FileStateGuard(instanceId, Hash(issued));
            string protocol = request.Protocol.ToString();
            FileStateRegistration taken = await state.Owners!.TakeAsync(protocol, instanceId, Hash(request.Secret), guard.TokenHash, token).ConfigureAwait(false);
            if (!taken.Accepted) throw new PepperXException(ApiErrorEnum.Conflict, 409, "Instance '" + instanceId + "' belongs to another server. Register under another ID.");

            // The earlier token is refused from here on, so what follows sees all the old process ever held.
            bool restarted = false;
            if (request.Protocol == FileStateProtocolEnum.Smb)
            {
                await state.Smb.ReleaseAsync(instanceId, token).ConfigureAwait(false);
            }
            else if (await state.Nfs.HasInstanceStateAsync(instanceId, token).ConfigureAwait(false))
            {
                restarted = true;
                await state.Nfs.BeginGraceAsync(new NfsGraceRequest(NfsGraceReason.InstanceRestarted, new string[] { instanceId }, DateTimeOffset.UtcNow, state.GracePeriod), token).ConfigureAwait(false);
                FileStateTelemetry.RecordGracePeriod();
            }
            if (!await state.Owners.LeaseAsync(protocol, guard, TimeSpan.FromSeconds(seconds), true, token).ConfigureAwait(false)) throw Fenced(instanceId);

            FileStateInstance instance = await InstanceOfAsync(state, instanceId, request.Protocol, seconds, token).ConfigureAwait(false);
            instance.Token = issued;
            instance.Restarted = restarted;
            return instance;
        }

        /// <summary>
        /// Extend an instance's lease.
        /// </summary>
        /// <param name="instanceId">Instance.</param>
        /// <param name="protocol">Its protocol.</param>
        /// <param name="leaseSeconds">Lease; null uses <c>Files.LockLeaseSeconds</c>.</param>
        /// <param name="stateToken">Its token.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The instance.</returns>
        /// <exception cref="PepperXException">PreconditionFailed when the token is not current or the lease ended.</exception>
        public async Task<FileStateInstance> RenewInstanceAsync(string instanceId, FileStateProtocolEnum protocol, int? leaseSeconds, string? stateToken, CancellationToken token = default)
        {
            FileStateService state = RemoteState();
            FileStateGuard guard = GuardOf(instanceId, stateToken);
            int seconds = Math.Clamp(leaseSeconds ?? _Settings.Files.LockLeaseSeconds, FilesSettings.MinLockLeaseSeconds, FilesSettings.MaxLockLeaseSeconds);
            if (!await state.Owners!.LeaseAsync(protocol.ToString(), guard, TimeSpan.FromSeconds(seconds), false, token).ConfigureAwait(false)) throw Fenced(instanceId);
            return await InstanceOfAsync(state, instanceId, protocol, seconds, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Release everything an instance holds and forget it.
        /// </summary>
        /// <param name="instanceId">Instance.</param>
        /// <param name="protocol">Its protocol.</param>
        /// <param name="stateToken">Its token.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="PepperXException">PreconditionFailed when the token is not current.</exception>
        public async Task RemoveInstanceAsync(string instanceId, FileStateProtocolEnum protocol, string? stateToken, CancellationToken token = default)
        {
            FileStateService state = RemoteState();
            FileStateGuard guard = GuardOf(instanceId, stateToken);
            if (!await state.Owners!.ForgetAsync(protocol.ToString(), guard, token).ConfigureAwait(false)) throw Fenced(instanceId);
            _LiveUntil.TryRemove(LiveKey(protocol, guard), out _);
            if (protocol == FileStateProtocolEnum.Smb) await state.Smb.ReleaseAsync(instanceId, token).ConfigureAwait(false);
            else await state.Nfs.UnregisterInstanceAsync(instanceId, token).ConfigureAwait(false);
        }

        /// <summary>
        /// One operation on the NFS state.
        /// </summary>
        /// <param name="instanceId">Instance.</param>
        /// <param name="request">Operation.</param>
        /// <param name="stateToken">The instance's token.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        /// <exception cref="PepperXException">PreconditionFailed when the token is not current or the lease ended.</exception>
        public async Task<FileNfsStateResult> NfsStateAsync(string instanceId, FileNfsStateRequest request, string? stateToken, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            FileStateService state = RemoteState();
            FileStateGuard guard = GuardOf(instanceId, stateToken);
            guard.GraceGeneration = request.GraceGeneration;
            try
            {
                return await RecordNfsAsync(request, () => RunNfsAsync(state, guard, request, token)).ConfigureAwait(false);
            }
            catch (FileStateRefusedException ex) when (ex.Reason == FileStateRefusalEnum.Stale)
            {
                return new FileNfsStateResult { Outcome = FileNfsStateOutcomeEnum.Stale };
            }
            catch (FileStateRefusedException ex) when (ex.Reason == FileStateRefusalEnum.Grace)
            {
                return new FileNfsStateResult { Outcome = FileNfsStateOutcomeEnum.Grace, Grace = await GraceAsync(state, token).ConfigureAwait(false) };
            }
            catch (FileStateRefusedException)
            {
                throw Fenced(instanceId);
            }
        }

        /// <summary>
        /// One operation on the SMB state of a file.
        /// </summary>
        /// <param name="instanceId">Instance.</param>
        /// <param name="request">Operation.</param>
        /// <param name="stateToken">The instance's token.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        /// <exception cref="PepperXException">PreconditionFailed when the token is not current or the lease ended.</exception>
        public async Task<FileSmbStateResult> SmbStateAsync(string instanceId, FileSmbStateRequest request, string? stateToken, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            FileStateService state = RemoteState();
            FileStateGuard guard = GuardOf(instanceId, stateToken);
            ulong fileId = (ulong)Math.Max(0, request.ObjectId);
            if (request.SnapshotFile != null)
            {
                RequireNoObject(request.ObjectId);
                if (!SnapshotTreeNode.TryParseSmbStateName(request.SnapshotFile, out fileId)) throw new ArgumentException("SnapshotFile is not the name of a file in a snapshot.");
                if (request.DeletePending) throw new ArgumentException("A file in a snapshot cannot be marked for deletion.");
            }
            if (fileId == 0) throw new ArgumentException("ObjectId is required.");
            Container container = await ContainerAsync(request.Container, token).ConfigureAwait(false);
            OpenCifsSharedFileKey file = new OpenCifsSharedFileKey(container.Id, fileId);

            if (request.Operation == FileSmbStateOperationEnum.Replace)
            {
                if (request.DeleteBy != null && request.DeleteBy.Length > _MaxDeleteByLength) throw new ArgumentException("DeleteBy must be at most " + _MaxDeleteByLength + " characters.");
                guard.Item = file.ToString();
                guard.Sequence = request.Sequence;
                CifsReplaceOutcomeEnum outcome;
                CifsOwnState own = OwnOf(request, instanceId);
                long started = Stopwatch.GetTimestamp();
                try
                {
                    outcome = await state.Smb.ReplaceOwnAsync(file, own, guard, token).ConfigureAwait(false);
                    // Any other outcome is not an answer to a client: the caller decides the lock again.
                    if (outcome == CifsReplaceOutcomeEnum.Replaced && own.ChangesLocksOnly) FileOperationTelemetry.Record(FileOperationTelemetry.Smb, "LOCK", _Granted, Stopwatch.GetElapsedTime(started));
                }
                catch (FileStateRefusedException ex) when (ex.Reason == FileStateRefusalEnum.Stale)
                {
                    return new FileSmbStateResult { Outcome = FileSmbStateOutcomeEnum.Stale };
                }
                catch (FileStateRefusedException)
                {
                    throw Fenced(instanceId);
                }
                if (outcome == CifsReplaceOutcomeEnum.ShareConflict) return new FileSmbStateResult { Outcome = FileSmbStateOutcomeEnum.ShareConflict };
                FileSmbStateResult replaced = await ReadSmbAsync(state, file, token).ConfigureAwait(false);
                if (outcome == CifsReplaceOutcomeEnum.Changed) replaced.Outcome = FileSmbStateOutcomeEnum.Changed;
                return replaced;
            }

            await RequireLiveAsync(state, FileStateProtocolEnum.Smb, guard, token).ConfigureAwait(false);
            switch (request.Operation)
            {
                case FileSmbStateOperationEnum.Read:
                    return await ReadSmbAsync(state, file, token).ConfigureAwait(false);
                case FileSmbStateOperationEnum.Wait:
                    await state.Smb.WaitForFileStateChangeAsync(file, request.Version, TimeSpan.FromMilliseconds(Math.Clamp(request.WaitMs, 1, MaxStateWaitMs)), token).ConfigureAwait(false);
                    return await ReadSmbAsync(state, file, token).ConfigureAwait(false);
                case FileSmbStateOperationEnum.Break:
                    if (String.IsNullOrEmpty(request.TargetOpenId) || String.IsNullOrEmpty(request.TargetInstanceId)) throw new ArgumentException("TargetOpenId and TargetInstanceId are required.");
                    OpenCifsSharedBreakResult broken = await state.Smb.SendBreakAsync(
                        new OpenCifsSharedBreakRequest(file, request.TargetOpenId, request.TargetInstanceId, (Smb2LeaseState)request.BreakCaching, instanceId), token).ConfigureAwait(false);
                    return new FileSmbStateResult { BreakOutcome = (int)broken.Outcome, RemainingCaching = (uint)broken.RemainingCaching };
                default:
                    throw new ArgumentException("Operation " + request.Operation + " is not known.");
            }
        }

        #endregion

        #region Private-Methods

        private FileStateService RemoteState()
        {
            if (_State?.Owners == null) throw new PepperXException(ApiErrorEnum.NotImplemented, 501, "This controller keeps no file protocol state.");
            return _State;
        }

        private static PepperXException Fenced(string instanceId)
        {
            return new PepperXException(ApiErrorEnum.PreconditionFailed, 412, "The token of instance '" + instanceId + "' is not current, or its lease ended. Register it again.");
        }

        private static byte[] Hash(string value)
        {
            return SHA256.HashData(Encoding.UTF8.GetBytes(value));
        }

        private static void RequireInstanceId(string instanceId)
        {
            if (String.IsNullOrEmpty(instanceId) || instanceId.Length > _MaxInstanceLength) throw new ArgumentException("The instance ID must be 1 to " + _MaxInstanceLength + " characters.");
            // Controllers name their own instances after themselves; an instance of another server says so in its ID.
            if (!instanceId.StartsWith(RemoteInstancePrefix, StringComparison.Ordinal)) throw new ArgumentException("The instance ID must start with '" + RemoteInstancePrefix + "'.");
            foreach (char c in instanceId)
            {
                if (!Char.IsAsciiLetterOrDigit(c) && c != '-') throw new ArgumentException("The instance ID may hold ASCII letters, digits, and '-'.");
            }
        }

        private static FileStateGuard GuardOf(string instanceId, string? stateToken)
        {
            RequireInstanceId(instanceId);
            if (String.IsNullOrEmpty(stateToken)) throw new PepperXException(ApiErrorEnum.PreconditionFailed, 412, "Send the instance's token in " + Constants.FileStateTokenHeader + ".");
            return new FileStateGuard(instanceId, Hash(stateToken));
        }

        private static string LiveKey(FileStateProtocolEnum protocol, FileStateGuard guard)
        {
            return protocol + "|" + guard.InstanceId + "|" + Convert.ToHexString(guard.TokenHash);
        }

        private async Task RequireLiveAsync(FileStateService state, FileStateProtocolEnum protocol, FileStateGuard guard, CancellationToken token)
        {
            string key = LiveKey(protocol, guard);
            long until;
            if (_LiveUntil.TryGetValue(key, out until) && until > Environment.TickCount64) return;
            if (!await state.Owners!.IsLiveAsync(protocol.ToString(), guard, token).ConfigureAwait(false))
            {
                _LiveUntil.TryRemove(key, out _);
                throw Fenced(guard.InstanceId);
            }
            _LiveUntil[key] = Environment.TickCount64 + _LiveCacheMs;
        }

        private static async Task<FileStateGrace?> GraceAsync(FileStateService state, CancellationToken token)
        {
            NfsGracePeriod? grace = await state.Nfs.GetGracePeriodAsync(token).ConfigureAwait(false);
            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (grace == null || !grace.IsActive(now)) return null;
            return new FileStateGrace
            {
                Generation = grace.Generation,
                ElapsedMs = (int)Math.Clamp((now - grace.StartsUtc).TotalMilliseconds, 0, Int32.MaxValue),
                RemainingMs = (int)Math.Clamp((grace.EndsUtc - now).TotalMilliseconds, 1, Int32.MaxValue)
            };
        }

        private static async Task<FileStateInstance> InstanceOfAsync(FileStateService state, string instanceId, FileStateProtocolEnum protocol, int seconds, CancellationToken token)
        {
            return new FileStateInstance
            {
                InstanceId = instanceId,
                Protocol = protocol,
                LeaseSeconds = seconds,
                GraceSeconds = (int)state.GracePeriod.TotalSeconds,
                Grace = protocol == FileStateProtocolEnum.Nfs ? await GraceAsync(state, token).ConfigureAwait(false) : null
            };
        }

        private async Task<FileNfsStateResult> RunNfsAsync(FileStateService state, FileStateGuard guard, FileNfsStateRequest request, CancellationToken token)
        {
            IClusterNfsStateStore nfs = state.Nfs;
            DateTimeOffset now = DateTimeOffset.UtcNow;
            switch (request.Operation)
            {
                case FileNfsStateOperationEnum.SetClient:
                    DateTimeOffset? expires = request.ExpiresInMs.HasValue ? now.AddMilliseconds(Math.Clamp(request.ExpiresInMs.Value, 0, Int32.MaxValue)) : null;
                    await nfs.UpsertClientAsync(new NfsStateClient(OwnKey(request.ClientId, guard, "ClientId"), IdentityOf(request), guard.InstanceId,
                        String.IsNullOrEmpty(request.ClientProtocol) ? "nfs" : request.ClientProtocol, expires), guard, token).ConfigureAwait(false);
                    return new FileNfsStateResult();
                case FileNfsStateOperationEnum.RemoveClient:
                    await nfs.RemoveClientAsync(OwnKey(request.ClientId, guard, "ClientId"), guard, token).ConfigureAwait(false);
                    return new FileNfsStateResult();
                case FileNfsStateOperationEnum.AddOpen:
                    guard.Item = "o|" + OwnKey(request.OpenId, guard, "OpenId");
                    guard.Sequence = request.Sequence;
                    return ResultOf(await nfs.TryAddOpenAsync(await OpenOfAsync(guard, request, token).ConfigureAwait(false), ScopeOf(request), now, guard, token).ConfigureAwait(false));
                case FileNfsStateOperationEnum.SetOpen:
                    guard.Item = "o|" + OwnKey(request.OpenId, guard, "OpenId");
                    guard.Sequence = request.Sequence;
                    await nfs.UpdateOpenAsync(request.OpenId!, (uint)request.Access, (uint)request.Deny, guard, token).ConfigureAwait(false);
                    return new FileNfsStateResult();
                case FileNfsStateOperationEnum.RemoveOpen:
                    guard.Item = "o|" + OwnKey(request.OpenId, guard, "OpenId");
                    guard.Sequence = request.Sequence;
                    await nfs.RemoveOpenAsync(request.OpenId!, guard, token).ConfigureAwait(false);
                    return new FileNfsStateResult();
                case FileNfsStateOperationEnum.AcquireLock:
                {
                    NfsStateLock wanted = await LockOfAsync(guard, request, OneRange(request), token).ConfigureAwait(false);
                    guard.Item = LockItem(wanted);
                    guard.Sequence = request.Sequence;
                    return ResultOf(await nfs.TryAcquireLockAsync(wanted, request.ReclaimKey == null ? IdentityOf(request) : null, request.ReclaimKey, now, guard, token).ConfigureAwait(false));
                }
                case FileNfsStateOperationEnum.SetLocks:
                {
                    List<FileStateRange> held = request.Ranges ?? new List<FileStateRange>();
                    if (held.Count > _MaxStateRanges) throw new ArgumentException("Ranges must hold at most " + _MaxStateRanges + ".");
                    NfsStateLock owner = await LockOfAsync(guard, request, new FileStateRange(), token).ConfigureAwait(false);
                    List<NfsStateLock> ranges = new List<NfsStateLock>();
                    foreach (FileStateRange range in held) ranges.Add(new NfsStateLock(owner.FileKey, owner.ClientKey, owner.InstanceId, owner.Owner, RangeOf(range), range.Exclusive));
                    guard.Item = LockItem(owner);
                    guard.Sequence = request.Sequence;
                    return new FileNfsStateResult
                    {
                        Value = await nfs.SetLocksAsync(owner, request.ReclaimKey == null ? IdentityOf(request) : null, ranges, request.ReclaimKey, now, guard, token).ConfigureAwait(false)
                    };
                }
            }

            await RequireLiveAsync(state, FileStateProtocolEnum.Nfs, guard, token).ConfigureAwait(false);
            switch (request.Operation)
            {
                case FileNfsStateOperationEnum.CheckOpen:
                    request.OpenId = guard.InstanceId + "|check";
                    return ResultOf(await nfs.CheckOpenAsync(await OpenOfAsync(guard, request, token).ConfigureAwait(false), ScopeOf(request), now, token).ConfigureAwait(false));
                case FileNfsStateOperationEnum.TestLock:
                    return ResultOf(await nfs.TestLockAsync(await LockOfAsync(guard, request, OneRange(request), token).ConfigureAwait(false), NfsStateConflictScope.AllInstances, now, token).ConfigureAwait(false));
                case FileNfsStateOperationEnum.ReadGrace:
                    return new FileNfsStateResult { Grace = await GraceAsync(state, token).ConfigureAwait(false) };
                case FileNfsStateOperationEnum.EndGrace:
                    return new FileNfsStateResult { Value = await nfs.EndGraceAsync(request.GraceGeneration ?? throw new ArgumentException("GraceGeneration is required."), token).ConfigureAwait(false) };
                case FileNfsStateOperationEnum.CanReclaimOpen:
                    return new FileNfsStateResult
                    {
                        Value = await nfs.HasReclaimableOpenAsync(IdentityOf(request), Required(request.OpenOwner, "OpenOwner"), await FileKeyAsync(request, token).ConfigureAwait(false), (uint)request.Access, (uint)request.Deny, token).ConfigureAwait(false)
                    };
                case FileNfsStateOperationEnum.CanReclaimLock:
                    return new FileNfsStateResult
                    {
                        Value = await nfs.HasReclaimableLockAsync(IdentityOf(request), Required(request.ReclaimKey, "ReclaimKey"), await FileKeyAsync(request, token).ConfigureAwait(false), token).ConfigureAwait(false)
                    };
                case FileNfsStateOperationEnum.ConflictsWithReclaim:
                    FileStateRange bytes = OneRange(request);
                    return new FileNfsStateResult
                    {
                        Value = await nfs.HasReclaimableConflictAsync(await FileKeyAsync(request, token).ConfigureAwait(false), request.Identity == null ? null : IdentityOf(request),
                            request.Write ? NfsStateIoKind.Write : NfsStateIoKind.Read, bytes.Offset, bytes.Length, now, token).ConfigureAwait(false)
                    };
                case FileNfsStateOperationEnum.CompleteReclaim:
                    return new FileNfsStateResult { Remaining = await nfs.CompleteReclaimAsync(IdentityOf(request), token).ConfigureAwait(false) };
                case FileNfsStateOperationEnum.SetMonitoredClient:
                    await nfs.UpsertMonitoredClientAsync(MonitoredOf(OwnMonitored(request, guard), now), token).ConfigureAwait(false);
                    return new FileNfsStateResult();
                case FileNfsStateOperationEnum.RemoveMonitoredClient:
                    await nfs.RemoveMonitoredClientAsync(MonitoredOf(OwnMonitored(request, guard), now), token).ConfigureAwait(false);
                    return new FileNfsStateResult();
                case FileNfsStateOperationEnum.ListMonitoredClients:
                {
                    FileNfsStateResult known = new FileNfsStateResult { MonitoredClients = new List<FileNfsMonitoredClient>() };
                    foreach (NfsStateMonitoredClient client in await nfs.GetMonitoredClientsAsync(request.MonitoredName, token).ConfigureAwait(false))
                    {
                        if (String.Equals(client.InstanceId, guard.InstanceId, StringComparison.Ordinal)) known.MonitoredClients.Add(MonitoredOf(client));
                    }
                    return known;
                }
                case FileNfsStateOperationEnum.ListNotifications:
                {
                    List<NfsStateClientNotification> pending = new List<NfsStateClientNotification>(await nfs.GetClientNotificationsAsync(token).ConfigureAwait(false));
                    pending.RemoveAll(n => !n.Client.InstanceId.StartsWith(RemoteInstancePrefix, StringComparison.Ordinal));
                    return ResultOf(pending, now);
                }
                case FileNfsStateOperationEnum.ClaimNotifications:
                    return ResultOf(await nfs.ClaimClientNotificationsAsync(guard.InstanceId, request.Sending, true, state.InstanceLease, now, token).ConfigureAwait(false), now);
                case FileNfsStateOperationEnum.CompleteNotification:
                {
                    // Any instance outside the cluster may tell the clients of another, but none those of the nodes.
                    FileNfsClientNotification sent = request.Notification ?? throw new ArgumentException("Notification is required.");
                    RequireInstanceId(sent.Client.InstanceId);
                    await nfs.CompleteClientNotificationAsync(new NfsStateClientNotification(MonitoredOf(sent.Client, now), sent.State, now), token).ConfigureAwait(false);
                    return new FileNfsStateResult();
                }
                default:
                    throw new ArgumentException("Operation " + request.Operation + " is not known.");
            }
        }

        private static FileNfsMonitoredClient OwnMonitored(FileNfsStateRequest request, FileStateGuard guard)
        {
            FileNfsMonitoredClient client = request.MonitoredClient ?? throw new ArgumentException("MonitoredClient is required.");
            if (!String.Equals(client.InstanceId, guard.InstanceId, StringComparison.Ordinal)) throw new ArgumentException("MonitoredClient.InstanceId must be the instance's own ID.");
            return client;
        }

        private static NfsStateMonitoredClient MonitoredOf(FileNfsMonitoredClient client, DateTimeOffset now)
        {
            if (Required(client.Name, "MonitoredClient.Name").Length > _MaxIdentityLength) throw new ArgumentException("MonitoredClient.Name must be at most " + _MaxIdentityLength + " characters.");
            return new NfsStateMonitoredClient(client.InstanceId, client.Name, client.Address, client.ServerAddress, client.State, now);
        }

        private static FileNfsMonitoredClient MonitoredOf(NfsStateMonitoredClient client)
        {
            return new FileNfsMonitoredClient { InstanceId = client.InstanceId, Name = client.ClientName, Address = client.ClientAddress, ServerAddress = client.ServerAddress, State = client.ClientState };
        }

        private static FileNfsStateResult ResultOf(IReadOnlyList<NfsStateClientNotification> notifications, DateTimeOffset now)
        {
            List<FileNfsClientNotification> pending = new List<FileNfsClientNotification>();
            foreach (NfsStateClientNotification notification in notifications)
            {
                pending.Add(new FileNfsClientNotification { Client = MonitoredOf(notification.Client), State = notification.State, AgeMs = (long)Math.Max(0, (now - notification.CapturedUtc).TotalMilliseconds) });
            }
            return new FileNfsStateResult { Notifications = pending };
        }

        private static string Required(string? value, string name)
        {
            return String.IsNullOrWhiteSpace(value) ? throw new ArgumentException(name + " is required.") : value;
        }

        // Keys of an instance's clients and opens start with its ID, so it can name only its own.
        private static string OwnKey(string? key, FileStateGuard guard, string name)
        {
            string prefix = guard.InstanceId + "|";
            if (String.IsNullOrEmpty(key) || key.Length <= prefix.Length || key.Length > _MaxIdentityLength || !key.StartsWith(prefix, StringComparison.Ordinal))
                throw new ArgumentException(name + " must start with the instance ID and '|'.");
            return key;
        }

        private static string IdentityOf(FileNfsStateRequest request)
        {
            if (String.IsNullOrEmpty(request.Identity) || request.Identity.Length > _MaxIdentityLength || !request.Identity.StartsWith(RemoteIdentityPrefix, StringComparison.Ordinal))
                throw new ArgumentException("Identity must start with '" + RemoteIdentityPrefix + "' and be at most " + _MaxIdentityLength + " characters.");
            return request.Identity;
        }

        private static NfsStateConflictScope ScopeOf(FileNfsStateRequest request)
        {
            return request.OtherInstancesOnly ? NfsStateConflictScope.OtherInstances : NfsStateConflictScope.AllInstances;
        }

        private static FileStateRange OneRange(FileNfsStateRequest request)
        {
            if (request.Ranges == null || request.Ranges.Count != 1) throw new ArgumentException("Ranges must hold one range.");
            return request.Ranges[0];
        }

        private static NfsLockRange RangeOf(FileStateRange range)
        {
            return new NfsLockRange(range.Offset, range.Length);
        }

        private static string LockItem(NfsStateLock held)
        {
            return "l|" + held.FileKey + "|" + held.ClientKey + "|" + held.OwnerKey;
        }

        private async Task<string> FileKeyAsync(FileNfsStateRequest request, CancellationToken token)
        {
            if (request.SnapshotFile != null)
            {
                RequireNoObject(request.ObjectId);
                if (!SnapshotTreeNode.IsNfsStateName(request.SnapshotFile)) throw new ArgumentException("SnapshotFile is not the name of a file in a snapshot.");
            }
            else if (request.ObjectId <= 0) throw new ArgumentException("ObjectId is required.");
            Container container = await ContainerAsync(Required(request.Container, "Container"), token).ConfigureAwait(false);
            return request.SnapshotFile == null
                ? StateFileKey(container.Id, request.ObjectId)
                : NfsStateFileKeys.Create(PepperXNfsFileSystem.SnapshotIdentityOf(container.Id, request.SnapshotFile));
        }

        private static void RequireNoObject(long objectId)
        {
            if (objectId != 0) throw new ArgumentException("ObjectId and SnapshotFile exclude each other.");
        }

        private async Task<NfsStateOpen> OpenOfAsync(FileStateGuard guard, FileNfsStateRequest request, CancellationToken token)
        {
            if (request.Access < 1 || request.Access > 3) throw new ArgumentException("Access must be 1, 2, or 3.");
            if (request.Deny < 0 || request.Deny > 3) throw new ArgumentException("Deny must be 0 to 3.");
            return new NfsStateOpen(request.OpenId!, await FileKeyAsync(request, token).ConfigureAwait(false), OwnKey(request.ClientId, guard, "ClientId"),
                Required(request.OpenOwner, "OpenOwner"), guard.InstanceId, (uint)request.Access, (uint)request.Deny);
        }

        private async Task<NfsStateLock> LockOfAsync(FileStateGuard guard, FileNfsStateRequest request, FileStateRange range, CancellationToken token)
        {
            FileNfsLockOwner named = request.LockOwner ?? throw new ArgumentException("LockOwner is required.");
            byte[] handle;
            try
            {
                handle = Convert.FromHexString(named.Handle ?? String.Empty);
            }
            catch (FormatException)
            {
                throw new ArgumentException("LockOwner.Handle must be hexadecimal.");
            }
            NfsLockOwner owner = new NfsLockOwner(Required(named.Caller, "LockOwner.Caller"), handle, named.ProcessId);
            return new NfsStateLock(await FileKeyAsync(request, token).ConfigureAwait(false), OwnKey(request.ClientId, guard, "ClientId"), guard.InstanceId, owner, RangeOf(range), range.Exclusive);
        }

        private static FileNfsStateResult ResultOf(NfsStateOpenResult result)
        {
            return result.Succeeded
                ? new FileNfsStateResult { Value = true }
                : new FileNfsStateResult { Outcome = FileNfsStateOutcomeEnum.Conflict, Delegated = result.ConflictingDelegation != null };
        }

        private static FileNfsStateResult ResultOf(NfsStateLockResult result)
        {
            if (result.LimitExceeded) return new FileNfsStateResult { Outcome = FileNfsStateOutcomeEnum.LimitReached };
            NfsStateLock? holder = NfsLockHolder.Readable(result).Conflict;
            if (holder == null) return new FileNfsStateResult { Value = true };
            return new FileNfsStateResult
            {
                Outcome = FileNfsStateOutcomeEnum.Conflict,
                Holder = new FileNfsLockOwner { Caller = holder.Owner.CallerName, ProcessId = holder.Owner.ProcessId, Handle = Convert.ToHexString(holder.Owner.OwnerHandle.Span) },
                Held = new FileStateRange { Offset = holder.Range.Offset, Length = holder.Range.Length, Exclusive = holder.Exclusive }
            };
        }

        private static CifsOwnState OwnOf(FileSmbStateRequest request, string instanceId)
        {
            List<OpenCifsSharedOpen> opens = new List<OpenCifsSharedOpen>();
            foreach (FileSmbOpen open in request.Opens ?? new List<FileSmbOpen>())
            {
                if (open.OplockLevel != 0 || open.LeaseKey != null || open.LeaseState != 0U) throw new ArgumentException("An instance outside the cluster holds no oplock or lease.");
                if (open.OpenId == null || !open.OpenId.StartsWith(instanceId + "|", StringComparison.Ordinal)) throw new ArgumentException("OpenId must start with the instance ID and '|'.");
                Guid client;
                if (!Guid.TryParseExact(open.ClientGuid, "N", out client)) throw new ArgumentException("ClientGuid must be a GUID of 32 digits.");
                opens.Add(new OpenCifsSharedOpen(open.OpenId, instanceId, open.DesiredAccess, open.ShareAccess, open.IsDirectory, Smb2OplockLevel.None, client, null, Smb2LeaseState.None, false, false));
            }
            List<OpenCifsSharedByteRangeLock> locks = new List<OpenCifsSharedByteRangeLock>();
            if (request.Locks != null && request.Locks.Count > _MaxStateRanges) throw new ArgumentException("Locks must hold at most " + _MaxStateRanges + ".");
            foreach (FileSmbLock held in request.Locks ?? new List<FileSmbLock>()) locks.Add(new OpenCifsSharedByteRangeLock(Required(held.OpenId, "OpenId"), held.Offset, held.Length, held.Exclusive));
            CifsOwnState own = new CifsOwnState(request.Version, opens, locks, request.DeletePending, request.DeleteBy);
            foreach (FileSmbOpen open in request.Opens ?? new List<FileSmbOpen>())
            {
                if (String.IsNullOrEmpty(open.ClientName)) continue;
                own.ClientNames[open.OpenId] = open.ClientName.Length <= _MaxClientNameLength ? open.ClientName : open.ClientName.Substring(0, _MaxClientNameLength);
            }
            return own;
        }

        private static async Task<FileSmbStateResult> ReadSmbAsync(FileStateService state, OpenCifsSharedFileKey file, CancellationToken token)
        {
            CifsFileView view = await state.Smb.ReadAsync(file, token).ConfigureAwait(false);
            FileSmbStateResult result = new FileSmbStateResult { Version = view.State.Version, DeletePending = view.State.IsDeletePending, DeleteBy = view.DeleteBy };
            foreach (OpenCifsSharedOpen open in view.State.Opens)
            {
                result.Opens.Add(new FileSmbOpen
                {
                    OpenId = open.OpenId,
                    InstanceId = open.InstanceId,
                    DesiredAccess = open.DesiredAccess,
                    ShareAccess = open.ShareAccess,
                    IsDirectory = open.IsDirectory,
                    OplockLevel = (int)open.OplockLevel,
                    ClientGuid = open.ClientGuid.ToString("N"),
                    LeaseKey = open.LeaseKey?.ToString("N"),
                    LeaseState = (uint)open.LeaseState,
                    IsBreaking = open.IsBreaking
                });
            }
            foreach (OpenCifsSharedByteRangeLock held in view.State.Locks) result.Locks.Add(new FileSmbLock { OpenId = held.OwnerOpenId, Offset = held.Offset, Length = held.Length, Exclusive = held.IsExclusive });
            return result;
        }

        #endregion
    }
}
