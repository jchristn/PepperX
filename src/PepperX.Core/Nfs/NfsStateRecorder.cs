namespace PepperX.Core.Nfs
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Server.State;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// The NFS state store as OpenNFS sees it, recording what never reaches the file system: OPEN, CLOSE, LOCK, LOCKT, and
    /// LOCKU as operations (analytics, metrics, and spans), refused locks and opens, delegation recalls, and reclaims (FP14).
    /// Every call goes to the store unchanged; only the holder named in a refused lock is shortened (<see cref="NfsLockHolder"/>).
    /// </summary>
    public sealed class NfsStateRecorder : INfsStateStore
    {
        #region Private-Members

        private const int _Ok = 200;
        private const int _Conflict = 409;
        private const int _TooMany = 429;
        private const int _Error = 500;
        private readonly INfsStateStore _Inner;
        private readonly PepperXNfsFileSystem _Files;
        private readonly object _RecallLock = new object();
        private HashSet<string> _Recalls = new HashSet<string>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="inner">The store.</param>
        /// <param name="files">The file system, whose recorder takes the operations.</param>
        public NfsStateRecorder(INfsStateStore inner, PepperXNfsFileSystem files)
        {
            _Inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _Files = files ?? throw new ArgumentNullException(nameof(files));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public Task<NfsStateOpenResult> TryAddOpenAsync(NfsStateOpen open, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken cancellationToken)
        {
            return RunAsync("OPEN", open?.FileKey, () => _Inner.TryAddOpenAsync(open!, scope, now, cancellationToken), result =>
            {
                if (result.Succeeded) return _Ok;
                FileStateTelemetry.RecordConflict(FileOperationTelemetry.Nfs, result.ConflictingDelegation != null ? FileStateTelemetry.KindDelegation : FileStateTelemetry.KindShare);
                return _Conflict;
            });
        }

        /// <inheritdoc />
        public Task RemoveOpenAsync(string openKey, CancellationToken cancellationToken)
        {
            return RunAsync("CLOSE", null, async () =>
            {
                await _Inner.RemoveOpenAsync(openKey, cancellationToken).ConfigureAwait(false);
                return true;
            }, _ => _Ok);
        }

        /// <inheritdoc />
        public Task<NfsStateLockResult> TryAcquireLockAsync(NfsStateLock lockRequest, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken cancellationToken)
        {
            return RunAsync("LOCK", lockRequest?.FileKey, async () => NfsLockHolder.Readable(await _Inner.TryAcquireLockAsync(lockRequest!, scope, now, cancellationToken).ConfigureAwait(false)), result =>
            {
                if (result.Granted) return _Ok;
                if (result.LimitExceeded) return _TooMany;
                FileStateTelemetry.RecordConflict(FileOperationTelemetry.Nfs, FileStateTelemetry.KindLock);
                return _Conflict;
            });
        }

        /// <inheritdoc />
        public Task<NfsStateLockResult> TestLockAsync(NfsStateLock lockRequest, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken cancellationToken)
        {
            // A question, not a refusal: a held range is an answer, so it is no conflict.
            return RunAsync("LOCKT", lockRequest?.FileKey, async () => NfsLockHolder.Readable(await _Inner.TestLockAsync(lockRequest!, scope, now, cancellationToken).ConfigureAwait(false)), _ => _Ok);
        }

        /// <inheritdoc />
        public Task ReleaseLockAsync(NfsStateLock lockRequest, CancellationToken cancellationToken)
        {
            return RunAsync("LOCKU", lockRequest?.FileKey, async () =>
            {
                await _Inner.ReleaseLockAsync(lockRequest!, cancellationToken).ConfigureAwait(false);
                return true;
            }, _ => _Ok);
        }

        /// <inheritdoc />
        public async Task<bool> HasReclaimableOpenAsync(string identity, string ownerKey, string fileKey, uint shareAccess, uint shareDeny, CancellationToken cancellationToken)
        {
            bool held = await _Inner.HasReclaimableOpenAsync(identity, ownerKey, fileKey, shareAccess, shareDeny, cancellationToken).ConfigureAwait(false);
            FileStateTelemetry.RecordReclaim(held);
            return held;
        }

        /// <inheritdoc />
        public async Task<bool> HasReclaimableLockAsync(string identity, string ownerKey, string fileKey, CancellationToken cancellationToken)
        {
            bool held = await _Inner.HasReclaimableLockAsync(identity, ownerKey, fileKey, cancellationToken).ConfigureAwait(false);
            FileStateTelemetry.RecordReclaim(held);
            return held;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<NfsStateDelegation>> GetRecallRequestsAsync(string instanceId, CancellationToken cancellationToken)
        {
            // OpenNFS polls this for the delegations it must recall. A request stays listed until the client gives the delegation
            // back, so each is counted when it first appears.
            IReadOnlyList<NfsStateDelegation> requests = await _Inner.GetRecallRequestsAsync(instanceId, cancellationToken).ConfigureAwait(false);
            lock (_RecallLock)
            {
                if (requests.Count == 0 && _Recalls.Count == 0) return requests;
                HashSet<string> current = new HashSet<string>(StringComparer.Ordinal);
                foreach (NfsStateDelegation delegation in requests)
                {
                    if (current.Add(delegation.DelegationKey) && !_Recalls.Contains(delegation.DelegationKey))
                        FileStateTelemetry.RecordRecall(FileOperationTelemetry.Nfs, FileStateTelemetry.KindDelegation);
                }
                _Recalls = current;
            }
            return requests;
        }

        /// <inheritdoc />
        public async Task<NfsGracePeriod> BeginGraceAsync(NfsGraceRequest request, CancellationToken cancellationToken)
        {
            NfsGracePeriod grace = await _Inner.BeginGraceAsync(request, cancellationToken).ConfigureAwait(false);
            FileStateTelemetry.RecordGracePeriod();
            return grace;
        }

        /// <inheritdoc />
        public Task UpsertClientAsync(NfsStateClient client, CancellationToken cancellationToken)
        {
            return _Inner.UpsertClientAsync(client, cancellationToken);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<NfsStateClient>> FindClientsAsync(string identity, CancellationToken cancellationToken)
        {
            return _Inner.FindClientsAsync(identity, cancellationToken);
        }

        /// <inheritdoc />
        public Task RemoveClientAsync(string clientKey, CancellationToken cancellationToken)
        {
            return _Inner.RemoveClientAsync(clientKey, cancellationToken);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<NfsStateClient>> RemoveExpiredClientsAsync(DateTimeOffset now, CancellationToken cancellationToken)
        {
            return _Inner.RemoveExpiredClientsAsync(now, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<NfsStateOpenResult> CheckOpenAsync(NfsStateOpen open, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken cancellationToken)
        {
            // OpenNFS checks an NFS 4.0 open before it adds it. A refusal ends the OPEN; one that may go on is recorded then.
            long start = Stopwatch.GetTimestamp();
            NfsStateOpenResult result = await _Inner.CheckOpenAsync(open, scope, now, cancellationToken).ConfigureAwait(false);
            if (result.Succeeded) return result;
            FileStateTelemetry.RecordConflict(FileOperationTelemetry.Nfs, result.ConflictingDelegation != null ? FileStateTelemetry.KindDelegation : FileStateTelemetry.KindShare);
            _Files.RecordState("OPEN", _Conflict, start, open.FileKey, null, null);
            return result;
        }

        /// <inheritdoc />
        public Task UpdateOpenAsync(string openKey, uint shareAccess, uint shareDeny, CancellationToken cancellationToken)
        {
            return _Inner.UpdateOpenAsync(openKey, shareAccess, shareDeny, cancellationToken);
        }

        /// <inheritdoc />
        public Task UpsertLockOwnerAsync(NfsStateLockOwner lockOwner, CancellationToken cancellationToken)
        {
            return _Inner.UpsertLockOwnerAsync(lockOwner, cancellationToken);
        }

        /// <inheritdoc />
        public Task RemoveLockOwnerAsync(NfsStateLockOwner lockOwner, CancellationToken cancellationToken)
        {
            return _Inner.RemoveLockOwnerAsync(lockOwner, cancellationToken);
        }

        /// <inheritdoc />
        public Task<bool> TryAddDelegationAsync(NfsStateDelegation delegation, DateTimeOffset now, CancellationToken cancellationToken)
        {
            return _Inner.TryAddDelegationAsync(delegation, now, cancellationToken);
        }

        /// <inheritdoc />
        public Task RemoveDelegationAsync(string delegationKey, CancellationToken cancellationToken)
        {
            return _Inner.RemoveDelegationAsync(delegationKey, cancellationToken);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<NfsStateDelegation>> RequestDelegationRecallAsync(string fileKey, string instanceId, NfsStateIoKind kind, DateTimeOffset now, CancellationToken cancellationToken)
        {
            return _Inner.RequestDelegationRecallAsync(fileKey, instanceId, kind, now, cancellationToken);
        }

        /// <inheritdoc />
        public Task<NfsGracePeriod?> GetGracePeriodAsync(CancellationToken cancellationToken)
        {
            return _Inner.GetGracePeriodAsync(cancellationToken);
        }

        /// <inheritdoc />
        public Task<bool> EndGraceAsync(long generation, CancellationToken cancellationToken)
        {
            return _Inner.EndGraceAsync(generation, cancellationToken);
        }

        /// <inheritdoc />
        public Task<int> CompleteReclaimAsync(string identity, CancellationToken cancellationToken)
        {
            return _Inner.CompleteReclaimAsync(identity, cancellationToken);
        }

        /// <inheritdoc />
        public Task<bool> HasReclaimableConflictAsync(string fileKey, string? requesterIdentity, NfsStateIoKind kind, ulong offset, ulong length, DateTimeOffset now, CancellationToken cancellationToken)
        {
            return _Inner.HasReclaimableConflictAsync(fileKey, requesterIdentity, kind, offset, length, now, cancellationToken);
        }

        /// <inheritdoc />
        public Task<bool> HasStateForSourcePathAsync(string sourcePath, CancellationToken cancellationToken)
        {
            return _Inner.HasStateForSourcePathAsync(sourcePath, cancellationToken);
        }

        /// <inheritdoc />
        public Task MoveSourcePathStateAsync(string fromSourcePath, string toSourcePath, string instanceId, CancellationToken cancellationToken)
        {
            return _Inner.MoveSourcePathStateAsync(fromSourcePath, toSourcePath, instanceId, cancellationToken);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<NfsStateSourcePathMove>> GetSourcePathMovesAsync(long afterSequence, CancellationToken cancellationToken)
        {
            return _Inner.GetSourcePathMovesAsync(afterSequence, cancellationToken);
        }

        #endregion

        #region Private-Methods

        private async Task<T> RunAsync<T>(string operation, string? fileKey, Func<Task<T>> body, Func<T, int> statusOf)
        {
            long start = Stopwatch.GetTimestamp();
            Activity? span = FileOperationTelemetry.Start(FileOperationTelemetry.Nfs, operation);
            int status = _Error;
            Exception? error = null;
            try
            {
                T result = await body().ConfigureAwait(false);
                status = statusOf(result);
                return result;
            }
            catch (Exception ex)
            {
                error = ex;
                throw;
            }
            finally
            {
                _Files.RecordState(operation, status, start, fileKey, span, error);
            }
        }

        #endregion
    }
}
