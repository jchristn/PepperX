namespace PepperX.Warden.Core.Database.Interfaces
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;

    /// <summary>
    /// Client certificates registered on credentials (<c>clientcertificates</c>, archive/FILE_PROTOCOLS_PLAN.md FP9.2).
    /// Implementations are thread-safe.
    /// </summary>
    public interface IClientCertificateMethods
    {
        /// <summary>
        /// Store a certificate and publish the tenant's authorization version.
        /// </summary>
        /// <param name="obj">Certificate.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stored certificate.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="obj"/> is null.</exception>
        Task<ClientCertificate> CreateAsync(ClientCertificate obj, CancellationToken token = default);

        /// <summary>
        /// Read one certificate of a tenant.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="id">Certificate.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The certificate, or null.</returns>
        Task<ClientCertificate?> ReadAsync(string tenantId, string id, CancellationToken token = default);

        /// <summary>
        /// Find a certificate by thumbprint, in any tenant.
        /// </summary>
        /// <param name="thumbprint">SHA-256 thumbprint, lowercase hex.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The certificate, or null.</returns>
        Task<ClientCertificate?> ReadByThumbprintAsync(string thumbprint, CancellationToken token = default);

        /// <summary>
        /// Change a certificate's name and state, and publish the tenant's authorization version.
        /// </summary>
        /// <param name="obj">Certificate.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The certificate, or null when it does not exist.</returns>
        Task<ClientCertificate?> UpdateAsync(ClientCertificate obj, CancellationToken token = default);

        /// <summary>
        /// Delete a certificate and publish the tenant's authorization version.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="id">Certificate.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when it existed.</returns>
        Task<bool> DeleteAsync(string tenantId, string id, CancellationToken token = default);

        /// <summary>
        /// Record a use, at most once a minute per replica (the caller decides).
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="id">Certificate.</param>
        /// <param name="usedUtc">Time.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task TouchAsync(string tenantId, string id, DateTime usedUtc, CancellationToken token = default);

        /// <summary>
        /// List a credential's certificates, one page.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="credentialId">Credential.</param>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The page.</returns>
        Task<EnumerationResult<ClientCertificate>> EnumerateByCredentialAsync(string tenantId, string credentialId, EnumerationQuery query, CancellationToken token = default);
    }
}
