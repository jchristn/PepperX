namespace PepperX.Warden.Core.Database.Interfaces
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Which tenant owns each node snapshot (<c>snapshotownership</c>) and backup (<c>backupownership</c>), S10 in
    /// <c>archive/SNAPSHOTS_AND_CLONES_PLAN.md</c>. Implementations are thread-safe.
    /// </summary>
    public interface IOwnershipMethods
    {
        /// <summary>
        /// Store a record unless one for the same snapshot or backup exists (the first owner stays).
        /// </summary>
        /// <param name="record">Record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="record"/> is null.</exception>
        /// <exception cref="ArgumentException">The record has no resource ID or tenant.</exception>
        Task RecordAsync(OwnershipRecord record, CancellationToken token = default);

        /// <summary>
        /// Read the record of a snapshot or backup.
        /// </summary>
        /// <param name="kind">Snapshot or backup.</param>
        /// <param name="resourceId">Snapshot or backup ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null.</returns>
        /// <exception cref="ArgumentException"><paramref name="resourceId"/> is null or empty.</exception>
        Task<OwnershipRecord?> ReadAsync(OwnershipKindEnum kind, string resourceId, CancellationToken token = default);

        /// <summary>
        /// Delete the record of a snapshot or backup. Nothing happens when there is none.
        /// </summary>
        /// <param name="kind">Snapshot or backup.</param>
        /// <param name="resourceId">Snapshot or backup ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="ArgumentException"><paramref name="resourceId"/> is null or empty.</exception>
        Task DeleteAsync(OwnershipKindEnum kind, string resourceId, CancellationToken token = default);

        /// <summary>
        /// The containers a tenant's records name, one entry per container and backend name, with the newest
        /// <see cref="OwnershipRecord.CreatedUtc"/> of its records; <see cref="OwnershipRecord.ResourceId"/> is empty.
        /// </summary>
        /// <param name="kind">Snapshot or backup.</param>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The containers. Never null.</returns>
        /// <exception cref="ArgumentException"><paramref name="tenantId"/> is null or empty.</exception>
        Task<List<OwnershipRecord>> ListContainersAsync(OwnershipKindEnum kind, string tenantId, CancellationToken token = default);
    }
}
