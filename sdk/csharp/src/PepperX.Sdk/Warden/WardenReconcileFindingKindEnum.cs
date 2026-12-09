namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// What the container reconciler found. Values travel as camelCase strings.
    /// </summary>
    public enum WardenReconcileFindingKindEnum
    {
        /// <summary>
        /// Orphaned.
        /// </summary>
        Orphaned,

        /// <summary>
        /// Missing backend.
        /// </summary>
        MissingBackend,

        /// <summary>
        /// Provision completed.
        /// </summary>
        ProvisionCompleted,

        /// <summary>
        /// Provision rolled back.
        /// </summary>
        ProvisionRolledBack,

        /// <summary>
        /// Delete completed.
        /// </summary>
        DeleteCompleted,

        /// <summary>
        /// Delete rolled back.
        /// </summary>
        DeleteRolledBack
    }
}
