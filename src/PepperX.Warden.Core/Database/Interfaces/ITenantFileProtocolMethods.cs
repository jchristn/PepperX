namespace PepperX.Warden.Core.Database.Interfaces
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Tenant file-protocol settings (<c>tenantfileprotocols</c>, archive/FILE_PROTOCOLS_PLAN.md FP9.2b). Implementations are
    /// thread-safe.
    /// </summary>
    public interface ITenantFileProtocolMethods
    {
        /// <summary>
        /// Read a tenant's settings.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The settings, or null when the tenant has saved none (everything off).</returns>
        /// <exception cref="ArgumentException"><paramref name="tenantId"/> is null or empty.</exception>
        Task<TenantFileProtocols?> ReadAsync(string tenantId, CancellationToken token = default);

        /// <summary>
        /// Store a tenant's settings, creating or replacing its record, and publish the tenant's authorization version so
        /// every replica rereads them.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stored settings.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        /// <exception cref="ArgumentException">The settings have no tenant.</exception>
        Task<TenantFileProtocols> WriteAsync(TenantFileProtocols settings, CancellationToken token = default);
    }
}
