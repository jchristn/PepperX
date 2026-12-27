namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Server.State;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// The NFSv3 clients to tell when a Warden loses their locks (NSM). The nodes keep them, so that another Warden can tell them.
    /// </summary>
    internal sealed partial class WardenNfsStateStore
    {
        /// <inheritdoc />
        public Task<IReadOnlyList<NfsStateDelegation>> RequestDelegationRecallAsync(string fileKey, string instanceId, NfsStateIoKind kind, DateTimeOffset now, CancellationToken cancellationToken)
        {
            // Warden's clients get no delegations, and the nodes recall those of their own when Warden changes a file there.
            return Task.FromResult<IReadOnlyList<NfsStateDelegation>>(Array.Empty<NfsStateDelegation>());
        }

        /// <inheritdoc />
        public async Task UpsertMonitoredClientAsync(NfsStateMonitoredClient client, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(client);
            FileNfsStateResult? result = await SendAsync(new FileNfsStateRequest { Operation = FileNfsStateOperationEnum.SetMonitoredClient, MonitoredClient = MonitoredOf(client) }, false, cancellationToken).ConfigureAwait(false);
            // OpenNFS refuses the lock then: a client that cannot be told of a failure must not hold one. A node of an earlier version,
            // during an upgrade, refuses the operation itself; its clients are not told, as before.
            if (result == null) throw new IOException("No node answers.");
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<NfsStateMonitoredClient>> GetMonitoredClientsAsync(string? clientName, CancellationToken cancellationToken)
        {
            // Those of this Warden alone: it can release nothing that another one holds.
            FileNfsStateResult? result = await SendAsync(new FileNfsStateRequest { Operation = FileNfsStateOperationEnum.ListMonitoredClients, MonitoredName = clientName }, false, cancellationToken).ConfigureAwait(false);
            if (result == null) throw new IOException("No node answers.");
            List<NfsStateMonitoredClient> found = new List<NfsStateMonitoredClient>();
            if (result.MonitoredClients == null) return found;
            foreach (FileNfsMonitoredClient client in result.MonitoredClients)
            {
                found.Add(new NfsStateMonitoredClient(LibraryInstanceId, client.Name, client.Address, client.ServerAddress, client.State, DateTimeOffset.UtcNow));
            }

            return found;
        }

        /// <inheritdoc />
        public async Task RemoveMonitoredClientAsync(NfsStateMonitoredClient client, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(client);
            // Without an answer the record stays, and the client is told of a failure that does not concern it.
            await SendAsync(new FileNfsStateRequest { Operation = FileNfsStateOperationEnum.RemoveMonitoredClient, MonitoredClient = MonitoredOf(client) }, false, cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<NfsStateClientNotification>> CaptureMonitoredClientsAsync(IReadOnlyList<string> instanceIds, DateTimeOffset now, CancellationToken cancellationToken)
        {
            throw new NotSupportedException("The nodes do this when they begin a grace period.");
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<NfsStateClientNotification>> GetClientNotificationsAsync(CancellationToken cancellationToken)
        {
            return ReadNotificationsAsync(new FileNfsStateRequest { Operation = FileNfsStateOperationEnum.ListNotifications }, cancellationToken);
        }

        /// <inheritdoc />
        public async Task CompleteClientNotificationAsync(NfsStateClientNotification notification, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(notification);
            FileNfsClientNotification sent = new FileNfsClientNotification { Client = MonitoredOf(notification.Client), State = notification.State };
            FileNfsStateResult? result = await SendAsync(new FileNfsStateRequest { Operation = FileNfsStateOperationEnum.CompleteNotification, Notification = sent }, false, cancellationToken).ConfigureAwait(false);
            if (result == null) throw new IOException("No node answers.");
        }

        /// <summary>
        /// Take what clients of this Warden and of others are still to be told, to send it.
        /// </summary>
        /// <param name="sending">Whether what was taken before is still being sent; else it is given again.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What to send; nothing while no node answers.</returns>
        public Task<IReadOnlyList<NfsStateClientNotification>> ClaimNotificationsAsync(bool sending, CancellationToken token)
        {
            return ReadNotificationsAsync(new FileNfsStateRequest { Operation = FileNfsStateOperationEnum.ClaimNotifications, Sending = sending }, token);
        }

        private async Task<IReadOnlyList<NfsStateClientNotification>> ReadNotificationsAsync(FileNfsStateRequest request, CancellationToken token)
        {
            List<NfsStateClientNotification> found = new List<NfsStateClientNotification>();
            FileNfsStateResult? result = await SendAsync(request, false, token).ConfigureAwait(false);
            if (result?.Notifications == null) return found;
            DateTimeOffset now = DateTimeOffset.UtcNow;
            foreach (FileNfsClientNotification pending in result.Notifications)
            {
                NfsStateMonitoredClient client = new NfsStateMonitoredClient(pending.Client.InstanceId, pending.Client.Name, pending.Client.Address, pending.Client.ServerAddress, pending.Client.State, now);
                found.Add(new NfsStateClientNotification(client, pending.State, now.AddMilliseconds(-pending.AgeMs)));
            }

            return found;
        }

        // A notification may be about a client of another Warden.
        private FileNfsMonitoredClient MonitoredOf(NfsStateMonitoredClient client)
        {
            string instance = String.Equals(client.InstanceId, LibraryInstanceId, StringComparison.Ordinal) ? _Instance.InstanceId ?? LibraryInstanceId : client.InstanceId;
            return new FileNfsMonitoredClient { InstanceId = instance, Name = client.ClientName, Address = client.ClientAddress, ServerAddress = client.ServerAddress, State = client.ClientState };
        }
    }
}
