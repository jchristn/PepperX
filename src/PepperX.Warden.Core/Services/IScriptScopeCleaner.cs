namespace PepperX.Warden.Core.Services
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Removes a tenant's Lua scripts and function libraries from the PepperX nodes. Implementations must be thread-safe.
    /// </summary>
    public interface IScriptScopeCleaner
    {
        /// <summary>
        /// Whether a failure must keep the tenant, so that the removal can be run again.
        /// </summary>
        bool IsRequired { get; }

        /// <summary>
        /// Remove every script and library of a tenant on every node. Safe to repeat.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One sentence for each node that failed; empty when every node answered. Never null.</returns>
        Task<List<string>> RemoveAsync(string tenantId, CancellationToken token = default);
    }
}
