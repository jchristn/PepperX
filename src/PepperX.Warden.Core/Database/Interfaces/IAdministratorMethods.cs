namespace PepperX.Warden.Core.Database.Interfaces
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;

    /// <summary>
    /// Data access for <see cref="Administrator"/> (<c>admins</c>). These records have no tenant; every method is a system method.
    /// </summary>
    public interface IAdministratorMethods
    {
        /// <summary>
        /// Create a record in one transaction that also increments the authorization version.
        /// </summary>
        /// <param name="obj">Record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stored record. Never null.</returns>
        Task<Administrator> CreateAsync(Administrator obj, CancellationToken token = default);

        /// <summary>
        /// Read a record by ID.
        /// </summary>
        /// <param name="id">ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null.</returns>
        Task<Administrator?> ReadAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Update every column except the ID, tenant, and creation time; sets the last update time. The record is matched by ID .
        /// </summary>
        /// <param name="obj">Record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stored record, or null when it does not exist.</returns>
        Task<Administrator?> UpdateAsync(Administrator obj, CancellationToken token = default);

        /// <summary>
        /// Delete a record and everything beneath it, in one transaction.
        /// </summary>
        /// <param name="id">ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the record existed.</returns>
        Task<bool> DeleteAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Enumerate every record. A system method.
        /// </summary>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page. Never null.</returns>
        /// <exception cref="EnumerationQueryException">The continuation token or ordering is not valid here.</exception>
        Task<EnumerationResult<Administrator>> EnumerateAsync(EnumerationQuery query, CancellationToken token = default);

        /// <summary>
        /// Read an administrator by email (lowercase).
        /// </summary>
        /// <param name="email">Email.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null.</returns>
        Task<Administrator?> ReadByEmailAsync(string email, CancellationToken token = default);
    }
}
