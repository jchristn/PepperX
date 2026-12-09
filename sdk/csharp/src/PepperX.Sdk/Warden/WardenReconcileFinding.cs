namespace PepperX.Sdk.Warden
{
    using System;

    /// <summary>
    /// A finding from the container reconciler.
    /// </summary>
    public class WardenReconcileFinding
    {
        #region Public-Members

        /// <summary>
        /// Finding kind.
        /// </summary>
        public WardenReconcileFindingKindEnum? Kind { get; set; } = null;

        /// <summary>
        /// Backend container name in PepperX.
        /// </summary>
        public string? BackendName { get; set; } = null;

        /// <summary>
        /// Tenant ID.
        /// </summary>
        public string? TenantId { get; set; } = null;

        /// <summary>
        /// Container ID.
        /// </summary>
        public string? ContainerId { get; set; } = null;

        /// <summary>
        /// Name.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Detection time, UTC.
        /// </summary>
        public DateTime? DetectedUtc { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenReconcileFinding()
        {
        }

        #endregion
    }
}
