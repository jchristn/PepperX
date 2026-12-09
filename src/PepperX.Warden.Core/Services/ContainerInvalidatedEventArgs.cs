namespace PepperX.Warden.Core.Services
{
    using System;

    /// <summary>
    /// A container mapping changed on some replica (W7.1): cached entries for the frontend name and the backend name
    /// must be dropped.
    /// </summary>
    public sealed class ContainerInvalidatedEventArgs : EventArgs
    {
        /// <summary>
        /// Tenant ID.
        /// </summary>
        public string TenantId { get; }

        /// <summary>
        /// Frontend name.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Backend name.
        /// </summary>
        public string BackendName { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="name">Frontend name.</param>
        /// <param name="backendName">Backend name.</param>
        public ContainerInvalidatedEventArgs(string tenantId, string name, string backendName)
        {
            TenantId = tenantId ?? String.Empty;
            Name = name ?? String.Empty;
            BackendName = backendName ?? String.Empty;
        }
    }
}
