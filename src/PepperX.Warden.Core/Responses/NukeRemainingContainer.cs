namespace PepperX.Warden.Core.Responses
{
    using System;

    /// <summary>
    /// A container a tenant nuke could not delete yet, and why. The tenant stays (disabled) until a retry deletes it.
    /// </summary>
    public class NukeRemainingContainer
    {
        /// <summary>
        /// Frontend container ID. Never null.
        /// </summary>
        public string ContainerId { get; set; } = String.Empty;

        /// <summary>
        /// Frontend name. Never null.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Backend name in PepperX. Never null.
        /// </summary>
        public string BackendName { get; set; } = String.Empty;

        /// <summary>
        /// The record's state after the attempt (<c>Deleting</c> while a retry or the reconciler may finish it).
        /// Never null.
        /// </summary>
        public string State { get; set; } = String.Empty;

        /// <summary>
        /// What the node answered. Never null.
        /// </summary>
        public string Reason { get; set; } = String.Empty;
    }
}
