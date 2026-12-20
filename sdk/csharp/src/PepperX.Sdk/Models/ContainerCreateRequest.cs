namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A container to create, with its protection.
    /// </summary>
    public class ContainerCreateRequest
    {
        /// <summary>
        /// Container name.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Container tags, or null.
        /// </summary>
        public Dictionary<string, string>? Tags { get; set; } = null;

        /// <summary>
        /// Default time-to-live in seconds applied to writes that specify no expiry, or null for none.
        /// </summary>
        public long? DefaultTtlSeconds { get; set; } = null;

        /// <summary>
        /// Protection policy, or null to follow the default policy. Durable mode only.
        /// </summary>
        public string? ProtectionPolicyId { get; set; } = null;

        /// <summary>
        /// Accept policies whose copies may all be in RAM, where a restart loses them. Default false. Durable mode only.
        /// </summary>
        public bool Volatile { get; set; } = false;
    }
}
