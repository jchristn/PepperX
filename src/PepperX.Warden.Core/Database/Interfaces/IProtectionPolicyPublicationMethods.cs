namespace PepperX.Warden.Core.Database.Interfaces
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Which tenants may choose which protection policy. Implementations are thread-safe.
    /// </summary>
    public interface IProtectionPolicyPublicationMethods
    {
        /// <summary>
        /// Every record of a policy, by tenant ID.
        /// </summary>
        /// <param name="policyId">Policy.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The records; empty when the policy is not published. Never null.</returns>
        /// <exception cref="ArgumentException"><paramref name="policyId"/> is null or empty.</exception>
        Task<List<ProtectionPolicyPublication>> ListByPolicyAsync(string policyId, CancellationToken token = default);

        /// <summary>
        /// Every record that applies to a tenant: its own and those for all tenants. A policy may appear twice.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The records. Never null.</returns>
        /// <exception cref="ArgumentException"><paramref name="tenantId"/> is null or empty.</exception>
        Task<List<ProtectionPolicyPublication>> ListByTenantAsync(string tenantId, CancellationToken token = default);

        /// <summary>
        /// Replace the records of a policy in one transaction.
        /// </summary>
        /// <param name="policyId">Policy.</param>
        /// <param name="tenantIds">Distinct tenant IDs, or only <see cref="ProtectionPolicyPublication.AllTenants"/>; empty to publish it to nobody.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="ArgumentException"><paramref name="policyId"/> is null or empty.</exception>
        /// <exception cref="ArgumentNullException"><paramref name="tenantIds"/> is null.</exception>
        Task ReplaceAsync(string policyId, List<string> tenantIds, CancellationToken token = default);
    }
}
