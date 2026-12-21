namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Backend;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using SyslogLogging;

    /// <summary>
    /// Which tenant owns each node snapshot and backup (S10 in <c>archive/SNAPSHOTS_AND_CLONES_PLAN.md</c>). A node keeps a
    /// container's snapshots and backups after the container is deleted and finds them by its backend name; once Warden
    /// has deleted the container's own record, these records are how it still knows the tenant, the frontend name, and the
    /// container ID. Records are written when Warden sees a snapshot or backup created, and for every snapshot and backup
    /// the node holds of a container just before Warden deletes it (<see cref="RetireAsync"/>). Writes are best effort: a
    /// failure is logged and never fails the request. Thread-safe.
    /// </summary>
    public sealed class OwnershipService
    {
        /// <summary>
        /// Database driver.
        /// </summary>
        public DatabaseDriverBase Database { get; }

        private const string _Header = "[OwnershipService] ";
        private readonly IBackendOwnershipReader? _Reader;
        private readonly LoggingModule? _Logging;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Database driver.</param>
        /// <param name="reader">Reads a container's snapshots and backups from the node, or null to record only what Warden
        /// sees created.</param>
        /// <param name="logging">Logger, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public OwnershipService(DatabaseDriverBase database, IBackendOwnershipReader? reader = null, LoggingModule? logging = null)
        {
            Database = database ?? throw new ArgumentNullException(nameof(database));
            _Reader = reader;
            _Logging = logging;
        }

        /// <summary>
        /// Record that a snapshot or backup of a container belongs to the container's tenant. The first record of a
        /// snapshot or backup stays. Never throws, except for a null argument.
        /// </summary>
        /// <param name="kind">Snapshot or backup.</param>
        /// <param name="container">The container it was taken of.</param>
        /// <param name="resourceId">Snapshot or backup ID; nothing is recorded when null or empty.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="container"/> is null.</exception>
        public async Task RecordAsync(OwnershipKindEnum kind, FrontendContainer container, string? resourceId, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(container);
            if (String.IsNullOrEmpty(resourceId) || String.IsNullOrEmpty(container.TenantId)) return;
            OwnershipRecord record = new OwnershipRecord();
            record.Kind = kind;
            record.ResourceId = resourceId;
            record.TenantId = container.TenantId;
            record.ContainerId = container.Id;
            record.ContainerName = container.Name;
            record.BackendName = container.BackendName;
            try
            {
                await Database.Ownership.RecordAsync(record, token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _Logging?.Warn(_Header + "could not record the owner of " + kind + " " + resourceId + ": " + e.Message);
            }
        }

        /// <summary>
        /// Forget the record of a deleted snapshot or backup. Never throws.
        /// </summary>
        /// <param name="kind">Snapshot or backup.</param>
        /// <param name="resourceId">Snapshot or backup ID; nothing happens when null or empty.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        public async Task ForgetAsync(OwnershipKindEnum kind, string? resourceId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(resourceId)) return;
            try
            {
                await Database.Ownership.DeleteAsync(kind, resourceId, token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _Logging?.Warn(_Header + "could not forget the owner of " + kind + " " + resourceId + ": " + e.Message);
            }
        }

        /// <summary>
        /// Record the owner of every snapshot and backup the node holds of a container, before Warden deletes the
        /// container, so the tenant keeps them. Never throws; returns how many were recorded.
        /// </summary>
        /// <param name="container">The container about to be deleted.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of snapshots and backups recorded (records that existed count too).</returns>
        /// <exception cref="ArgumentNullException"><paramref name="container"/> is null.</exception>
        public async Task<int> RetireAsync(FrontendContainer container, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(container);
            if (_Reader == null || String.IsNullOrEmpty(container.BackendName)) return 0;
            int count = 0;
            count += await RetireKindAsync(OwnershipKindEnum.Snapshot, container, token).ConfigureAwait(false);
            count += await RetireKindAsync(OwnershipKindEnum.Backup, container, token).ConfigureAwait(false);
            return count;
        }

        /// <summary>
        /// The owner record of a snapshot or backup, or null when there is none or it cannot be read.
        /// </summary>
        /// <param name="kind">Snapshot or backup.</param>
        /// <param name="resourceId">Snapshot or backup ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null.</returns>
        public async Task<OwnershipRecord?> ReadAsync(OwnershipKindEnum kind, string? resourceId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(resourceId)) return null;
            try
            {
                return await Database.Ownership.ReadAsync(kind, resourceId, token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _Logging?.Warn(_Header + "could not read the owner of " + kind + " " + resourceId + ": " + e.Message);
                return null;
            }
        }

        /// <summary>
        /// The tenant's containers that its snapshot and backup records name and that the namespace no longer has (deleted
        /// containers), newest first, as frontend container records with their old frontend and backend names.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="live">The tenant's containers now; a record naming one of their backend names is not retired.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The retired containers. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="live"/> is null.</exception>
        public async Task<List<FrontendContainer>> ListRetiredAsync(string tenantId, IEnumerable<FrontendContainer> live, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(live);
            List<FrontendContainer> retired = new List<FrontendContainer>();
            if (String.IsNullOrEmpty(tenantId)) return retired;
            HashSet<string> liveBackends = new HashSet<string>(StringComparer.Ordinal);
            foreach (FrontendContainer container in live) liveBackends.Add(container.BackendName);
            Dictionary<string, OwnershipRecord> byBackend = new Dictionary<string, OwnershipRecord>(StringComparer.Ordinal);
            foreach (OwnershipKindEnum kind in new OwnershipKindEnum[] { OwnershipKindEnum.Snapshot, OwnershipKindEnum.Backup })
            {
                List<OwnershipRecord> rows;
                try
                {
                    rows = await Database.Ownership.ListContainersAsync(kind, tenantId, token).ConfigureAwait(false);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    _Logging?.Warn(_Header + "could not list the containers of tenant " + tenantId + "'s " + kind + " records: " + e.Message);
                    continue;
                }

                foreach (OwnershipRecord row in rows)
                {
                    if (row.BackendName == null || liveBackends.Contains(row.BackendName)) continue;
                    OwnershipRecord? seen;
                    if (!byBackend.TryGetValue(row.BackendName, out seen) || seen.CreatedUtc < row.CreatedUtc) byBackend[row.BackendName] = row;
                }
            }

            foreach (OwnershipRecord row in byBackend.Values)
            {
                FrontendContainer? container = row.ToContainer();
                if (container != null) retired.Add(container);
            }

            retired.Sort((a, b) => b.CreatedUtc.CompareTo(a.CreatedUtc));
            return retired;
        }

        /// <summary>
        /// The newest retired container of the tenant with a frontend name, or null.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="name">Frontend name the container had.</param>
        /// <param name="live">The tenant's containers now.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The container, or null.</returns>
        public async Task<FrontendContainer?> FindRetiredAsync(string tenantId, string name, IEnumerable<FrontendContainer> live, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(name)) return null;
            foreach (FrontendContainer container in await ListRetiredAsync(tenantId, live, token).ConfigureAwait(false))
            {
                if (String.Equals(container.Name, name, StringComparison.Ordinal)) return container;
            }

            return null;
        }

        /// <summary>
        /// The tenant's retired containers that had a frontend name, newest first.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="name">Frontend name.</param>
        /// <param name="live">The tenant's containers now.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The containers. Never null.</returns>
        public async Task<List<FrontendContainer>> FindAllRetiredAsync(string tenantId, string name, IEnumerable<FrontendContainer> live, CancellationToken token = default)
        {
            List<FrontendContainer> found = new List<FrontendContainer>();
            if (String.IsNullOrEmpty(name)) return found;
            foreach (FrontendContainer container in await ListRetiredAsync(tenantId, live, token).ConfigureAwait(false))
            {
                if (String.Equals(container.Name, name, StringComparison.Ordinal)) found.Add(container);
            }

            return found;
        }

        /// <summary>
        /// The retired container of the tenant with a backend name, or null.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="backendName">Backend name.</param>
        /// <param name="live">The tenant's containers now.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The container, or null.</returns>
        public async Task<FrontendContainer?> FindRetiredByBackendAsync(string tenantId, string backendName, IEnumerable<FrontendContainer> live, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(backendName)) return null;
            foreach (FrontendContainer container in await ListRetiredAsync(tenantId, live, token).ConfigureAwait(false))
            {
                if (String.Equals(container.BackendName, backendName, StringComparison.Ordinal)) return container;
            }

            return null;
        }

        private async Task<int> RetireKindAsync(OwnershipKindEnum kind, FrontendContainer container, CancellationToken token)
        {
            List<string> ids;
            try
            {
                ids = kind == OwnershipKindEnum.Snapshot
                    ? await _Reader!.ListSnapshotIdsAsync(container.BackendName, token).ConfigureAwait(false)
                    : await _Reader!.ListBackupIdsAsync(container.BackendName, token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _Logging?.Warn(_Header + "could not list the " + kind + "s of container " + container.Id + " before its deletion: " + e.Message);
                return 0;
            }

            foreach (string id in ids) await RecordAsync(kind, container, id, token).ConfigureAwait(false);
            if (ids.Count > 0) _Logging?.Debug(_Header + "recorded " + ids.Count + " " + kind + "(s) of container " + container.Id + " for tenant " + container.TenantId);
            return ids.Count;
        }
    }
}
