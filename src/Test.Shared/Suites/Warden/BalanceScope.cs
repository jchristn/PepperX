namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Services;

    /// <summary>
    /// One <see cref="WardenBalanceSuite"/> case's tenant, credential, and container.
    /// </summary>
    public sealed class BalanceScope
    {
        /// <summary>
        /// The container's frontend name (also the tenant's name).
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// The container's backend name on the nodes.
        /// </summary>
        public string BackendName { get; set; } = String.Empty;

        /// <summary>
        /// The node-side object path of the container, <c>/v1.0/containers/{backend}/object</c>.
        /// </summary>
        public string ObjectPath { get; set; } = String.Empty;

        /// <summary>
        /// The object key the case writes and reads.
        /// </summary>
        public string Key { get; set; } = "balanced.txt";

        /// <summary>
        /// A tenant administrator's credential.
        /// </summary>
        public CredentialSecret Secret { get; set; } = null!;

        /// <summary>
        /// The credential's access key headers.
        /// </summary>
        public Dictionary<string, string> Headers { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }
}
