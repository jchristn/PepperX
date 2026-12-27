namespace PepperX.Warden.Core.Database.Interfaces
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// POSIX id allocation for users and credentials (<c>posixidcounters</c>, archive/FILE_PROTOCOLS_PLAN.md FP9.3). Ids are unique
    /// within a tenant, not across tenants: a tenant's NFS clients see only their own tenant's owners. Implementations are
    /// thread-safe and safe across replicas.
    /// </summary>
    public interface IPosixIdMethods
    {
        /// <summary>
        /// Take the tenant's next counter value, atomically. The first value is 1.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The value taken.</returns>
        /// <exception cref="ArgumentException"><paramref name="tenantId"/> is null or empty.</exception>
        Task<long> NextAsync(string tenantId, CancellationToken token = default);

        /// <summary>
        /// The user or credential of a tenant that has a uid, other than <paramref name="exceptId"/>.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="uid">Uid.</param>
        /// <param name="exceptId">A user or credential ID to ignore, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The holder's ID, or null when the uid is free.</returns>
        /// <exception cref="ArgumentException"><paramref name="tenantId"/> is null or empty.</exception>
        Task<string?> UidHolderAsync(string tenantId, long uid, string? exceptId, CancellationToken token = default);

        /// <summary>
        /// Set a user's ids, leaving everything else as it is.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="userId">User.</param>
        /// <param name="uid">Uid.</param>
        /// <param name="gid">Gid.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the user exists.</returns>
        Task<bool> SetUserAsync(string tenantId, string userId, long uid, long gid, CancellationToken token = default);

        /// <summary>
        /// Set a credential's ids, leaving everything else as it is.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="credentialId">Credential.</param>
        /// <param name="uid">Uid.</param>
        /// <param name="gid">Gid.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the credential exists.</returns>
        Task<bool> SetCredentialAsync(string tenantId, string credentialId, long uid, long gid, CancellationToken token = default);

        /// <summary>
        /// Give a user ids only when it has none yet, so two replicas allocating at once keep the first. Read the user
        /// afterwards to learn which ids it has.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="userId">User.</param>
        /// <param name="uid">Uid.</param>
        /// <param name="gid">Gid.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task ClaimUserAsync(string tenantId, string userId, long uid, long gid, CancellationToken token = default);

        /// <summary>
        /// Give a credential ids only when it has none yet.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="credentialId">Credential.</param>
        /// <param name="uid">Uid.</param>
        /// <param name="gid">Gid.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task ClaimCredentialAsync(string tenantId, string credentialId, long uid, long gid, CancellationToken token = default);
    }
}
