namespace PepperX.Core.Models
{
    using System;

    /// <summary>
    /// What a container asks of its storage.
    /// </summary>
    public class ContainerProtectionRow
    {
        /// <summary>
        /// Container.
        /// </summary>
        public string ContainerId { get; set; } = String.Empty;

        /// <summary>
        /// Its protection policy. Null: the default one.
        /// </summary>
        public string? PolicyId { get; set; } = null;

        /// <summary>
        /// Whether its data may live in RAM alone.
        /// </summary>
        public bool Volatile { get; set; } = false;
    }
}
