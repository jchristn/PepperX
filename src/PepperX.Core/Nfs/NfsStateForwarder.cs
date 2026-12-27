namespace PepperX.Core.Nfs
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Server.State;

    /// <summary>
    /// An NFS state store that passes every call on to another one. Stores that add something to a few calls derive from it: a member
    /// of <see cref="INfsStateStore"/> with a default does nothing where it is not passed on, and the compiler does not say so.
    /// </summary>
    public abstract class NfsStateForwarder : INfsStateStore
    {
        #region Protected-Members

        /// <summary>
        /// The store that gets the calls.
        /// </summary>
        protected INfsStateStore Inner { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="inner">The store that gets the calls.</param>
        /// <exception cref="ArgumentNullException">inner is null.</exception>
        protected NfsStateForwarder(INfsStateStore inner)
        {
            Inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public virtual Task<NfsStateOpenResult> TryAddOpenAsync(NfsStateOpen open, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken cancellationToken)
        {
            return Inner.TryAddOpenAsync(open, scope, now, cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task RemoveOpenAsync(string openKey, CancellationToken cancellationToken)
        {
            return Inner.RemoveOpenAsync(openKey, cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task<NfsStateLockResult> TryAcquireLockAsync(NfsStateLock lockRequest, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken cancellationToken)
        {
            return Inner.TryAcquireLockAsync(lockRequest, scope, now, cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task<NfsStateLockResult> TestLockAsync(NfsStateLock lockRequest, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken cancellationToken)
        {
            return Inner.TestLockAsync(lockRequest, scope, now, cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task ReleaseLockAsync(NfsStateLock lockRequest, CancellationToken cancellationToken)
        {
            return Inner.ReleaseLockAsync(lockRequest, cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task<bool> HasReclaimableOpenAsync(string identity, string ownerKey, string fileKey, uint shareAccess, uint shareDeny, CancellationToken cancellationToken)
        {
            return Inner.HasReclaimableOpenAsync(identity, ownerKey, fileKey, shareAccess, shareDeny, cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task<bool> HasReclaimableLockAsync(string identity, string ownerKey, string fileKey, CancellationToken cancellationToken)
        {
            return Inner.HasReclaimableLockAsync(identity, ownerKey, fileKey, cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task<IReadOnlyList<NfsStateDelegation>> GetRecallRequestsAsync(string instanceId, CancellationToken cancellationToken)
        {
            return Inner.GetRecallRequestsAsync(instanceId, cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task<NfsGracePeriod> BeginGraceAsync(NfsGraceRequest request, CancellationToken cancellationToken)
        {
            return Inner.BeginGraceAsync(request, cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task<NfsStateOpenResult> CheckOpenAsync(NfsStateOpen open, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken cancellationToken)
        {
            return Inner.CheckOpenAsync(open, scope, now, cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task UpsertClientAsync(NfsStateClient client, CancellationToken cancellationToken)
        {
            return Inner.UpsertClientAsync(client, cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task<IReadOnlyList<NfsStateClient>> FindClientsAsync(string identity, CancellationToken cancellationToken)
        {
            return Inner.FindClientsAsync(identity, cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task RemoveClientAsync(string clientKey, CancellationToken cancellationToken)
        {
            return Inner.RemoveClientAsync(clientKey, cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task<IReadOnlyList<NfsStateClient>> RemoveExpiredClientsAsync(DateTimeOffset now, CancellationToken cancellationToken)
        {
            return Inner.RemoveExpiredClientsAsync(now, cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task UpdateOpenAsync(string openKey, uint shareAccess, uint shareDeny, CancellationToken cancellationToken)
        {
            return Inner.UpdateOpenAsync(openKey, shareAccess, shareDeny, cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task UpsertLockOwnerAsync(NfsStateLockOwner lockOwner, CancellationToken cancellationToken)
        {
            return Inner.UpsertLockOwnerAsync(lockOwner, cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task RemoveLockOwnerAsync(NfsStateLockOwner lockOwner, CancellationToken cancellationToken)
        {
            return Inner.RemoveLockOwnerAsync(lockOwner, cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task<bool> TryAddDelegationAsync(NfsStateDelegation delegation, DateTimeOffset now, CancellationToken cancellationToken)
        {
            return Inner.TryAddDelegationAsync(delegation, now, cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task RemoveDelegationAsync(string delegationKey, CancellationToken cancellationToken)
        {
            return Inner.RemoveDelegationAsync(delegationKey, cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task<IReadOnlyList<NfsStateDelegation>> RequestDelegationRecallAsync(string fileKey, string instanceId, NfsStateIoKind kind, DateTimeOffset now, CancellationToken cancellationToken)
        {
            return Inner.RequestDelegationRecallAsync(fileKey, instanceId, kind, now, cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task<NfsGracePeriod?> GetGracePeriodAsync(CancellationToken cancellationToken)
        {
            return Inner.GetGracePeriodAsync(cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task<bool> EndGraceAsync(long generation, CancellationToken cancellationToken)
        {
            return Inner.EndGraceAsync(generation, cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task<int> CompleteReclaimAsync(string identity, CancellationToken cancellationToken)
        {
            return Inner.CompleteReclaimAsync(identity, cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task<bool> HasReclaimableConflictAsync(string fileKey, string? requesterIdentity, NfsStateIoKind kind, ulong offset, ulong length, DateTimeOffset now, CancellationToken cancellationToken)
        {
            return Inner.HasReclaimableConflictAsync(fileKey, requesterIdentity, kind, offset, length, now, cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task<bool> HasStateForSourcePathAsync(string sourcePath, CancellationToken cancellationToken)
        {
            return Inner.HasStateForSourcePathAsync(sourcePath, cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task MoveSourcePathStateAsync(string fromSourcePath, string toSourcePath, string instanceId, CancellationToken cancellationToken)
        {
            return Inner.MoveSourcePathStateAsync(fromSourcePath, toSourcePath, instanceId, cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task<IReadOnlyList<NfsStateSourcePathMove>> GetSourcePathMovesAsync(long afterSequence, CancellationToken cancellationToken)
        {
            return Inner.GetSourcePathMovesAsync(afterSequence, cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task UpsertMonitoredClientAsync(NfsStateMonitoredClient client, CancellationToken cancellationToken)
        {
            return Inner.UpsertMonitoredClientAsync(client, cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task<IReadOnlyList<NfsStateMonitoredClient>> GetMonitoredClientsAsync(string? clientName, CancellationToken cancellationToken)
        {
            return Inner.GetMonitoredClientsAsync(clientName, cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task RemoveMonitoredClientAsync(NfsStateMonitoredClient client, CancellationToken cancellationToken)
        {
            return Inner.RemoveMonitoredClientAsync(client, cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task<IReadOnlyList<NfsStateClientNotification>> CaptureMonitoredClientsAsync(IReadOnlyList<string> instanceIds, DateTimeOffset now, CancellationToken cancellationToken)
        {
            return Inner.CaptureMonitoredClientsAsync(instanceIds, now, cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task<IReadOnlyList<NfsStateClientNotification>> GetClientNotificationsAsync(CancellationToken cancellationToken)
        {
            return Inner.GetClientNotificationsAsync(cancellationToken);
        }

        /// <inheritdoc />
        public virtual Task CompleteClientNotificationAsync(NfsStateClientNotification notification, CancellationToken cancellationToken)
        {
            return Inner.CompleteClientNotificationAsync(notification, cancellationToken);
        }

        #endregion
    }
}
