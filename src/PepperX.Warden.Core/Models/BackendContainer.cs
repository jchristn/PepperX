namespace PepperX.Warden.Core.Models
{
    using System;

    /// <summary>
    /// A container as a PepperX node lists it (W7.4): only the fields the reconciler needs.
    /// </summary>
    public class BackendContainer
    {
        /// <summary>
        /// Backend name.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Creation time (UTC) reported by the node.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    }
}
