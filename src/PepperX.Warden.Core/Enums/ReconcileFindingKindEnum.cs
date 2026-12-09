namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// What the container reconciler found or did (W7.4). Used as the <c>kind</c> label of
    /// <c>warden_reconcile_findings_total</c>.
    /// </summary>
    public enum ReconcileFindingKindEnum
    {
        /// <summary>
        /// A backend container with Warden's prefix and no mapping. Reported only; never deleted.
        /// </summary>
        Orphaned,

        /// <summary>
        /// An active mapping whose backend container no longer exists. Reported only.
        /// </summary>
        MissingBackend,

        /// <summary>
        /// An interrupted create whose backend container exists: the record was marked active.
        /// </summary>
        ProvisionCompleted,

        /// <summary>
        /// An interrupted create whose backend container does not exist: the record was deleted.
        /// </summary>
        ProvisionRolledBack,

        /// <summary>
        /// An interrupted delete whose backend container is gone: the record was deleted.
        /// </summary>
        DeleteCompleted,

        /// <summary>
        /// An interrupted delete whose backend container still exists: the record went back to active (backend data
        /// is never deleted automatically).
        /// </summary>
        DeleteRolledBack
    }
}
