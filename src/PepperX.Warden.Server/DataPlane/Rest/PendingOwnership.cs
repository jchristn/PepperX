namespace PepperX.Warden.Server.DataPlane.Rest
{
    using System;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// A snapshot or backup ownership change that waits for the node's answer (S10 in
    /// <c>archive/SNAPSHOTS_AND_CLONES_PLAN.md</c>): record the ID the answer names under <see cref="Property"/> as the tenant's,
    /// or forget <see cref="ForgetId"/>. Not thread-safe; one per request.
    /// </summary>
    public sealed class PendingOwnership
    {
        /// <summary>
        /// Snapshot or backup.
        /// </summary>
        public OwnershipKindEnum Kind { get; }

        /// <summary>
        /// The container the snapshot or backup is of.
        /// </summary>
        public FrontendContainer Container { get; }

        /// <summary>
        /// Property of the answer that holds the new ID (<c>Id</c>, or <c>SafetySnapshotId</c> for a rollback), or null.
        /// </summary>
        public string? Property { get; }

        /// <summary>
        /// ID to forget once the node has deleted it, or null.
        /// </summary>
        public string? ForgetId { get; }

        private PendingOwnership(OwnershipKindEnum kind, FrontendContainer container, string? property, string? forgetId)
        {
            Kind = kind;
            Container = container ?? throw new ArgumentNullException(nameof(container));
            Property = property;
            ForgetId = forgetId;
        }

        /// <summary>
        /// Record the ID the answer names under a property.
        /// </summary>
        /// <param name="kind">Snapshot or backup.</param>
        /// <param name="container">Container.</param>
        /// <param name="property">Property of the answer.</param>
        /// <returns>The change. Never null.</returns>
        public static PendingOwnership Record(OwnershipKindEnum kind, FrontendContainer container, string property)
        {
            return new PendingOwnership(kind, container, property, null);
        }

        /// <summary>
        /// Forget an ID once the node has deleted it.
        /// </summary>
        /// <param name="kind">Snapshot or backup.</param>
        /// <param name="container">Container.</param>
        /// <param name="id">ID.</param>
        /// <returns>The change. Never null.</returns>
        public static PendingOwnership Forget(OwnershipKindEnum kind, FrontendContainer container, string id)
        {
            return new PendingOwnership(kind, container, null, id);
        }
    }
}
