namespace PepperX.Warden.Core.Services
{
    using System;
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
        /// Remove every script and library of a tenant on every node. Safe to repeat. Disable the tenant first. While
        /// <see cref="IsRequired"/> is true, this waits until every Warden replica must have noticed, so that none of them
        /// lets the tenant load anything again.
        /// </summary>
        /// <param name="tenantId">Tenant, disabled.</param>
        /// <param name="disabledFor">How long the tenant has been disabled.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One sentence for each node that failed; empty when every node answered. Never null.</returns>
        Task<List<string>> RemoveAsync(string tenantId, TimeSpan disabledFor, CancellationToken token = default);
    }
}
