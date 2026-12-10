namespace PepperX.Warden.Core.Backend
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// The container calls Warden makes to PepperX nodes itself (W7): create, delete, existence, and listing by backend
    /// name, plus the one object write Warden makes on its own (the first-run example object). The namespace flows (create, delete, adoption, reconciliation) use it; the protocol data planes (W8 to W13)
    /// call those flows instead of forwarding container creation and deletion through Switchboard. Every name here is
    /// a backend name. Implementations are thread-safe and never throw for a node that cannot be reached, except
    /// <see cref="ListAsync"/>.
    /// </summary>
    public interface IBackendContainerClient
    {
        /// <summary>
        /// Create a container.
        /// </summary>
        /// <param name="backendName">Backend name.</param>
        /// <param name="body">The client's create body (JSON object: tags, cache, expiry settings), or null. Its
        /// <c>Name</c> is replaced with <paramref name="backendName"/> and its <c>RespDatabaseIndex</c> is dropped:
        /// Warden maps RESP indexes per tenant (W7.5) and never claims PepperX's global ones.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns><see cref="Enums.BackendOutcomeEnum.Success"/> when created; <see cref="Enums.BackendOutcomeEnum.Conflict"/>
        /// when the name exists. Never null.</returns>
        Task<BackendResult> CreateAsync(string backendName, string? body, CancellationToken token = default);

        /// <summary>
        /// Delete a container.
        /// </summary>
        /// <param name="backendName">Backend name.</param>
        /// <param name="force">Delete its objects too; without it a container that is not empty is a conflict.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns><see cref="Enums.BackendOutcomeEnum.Success"/> when deleted; <see cref="Enums.BackendOutcomeEnum.NotFound"/>
        /// when it did not exist. Never null.</returns>
        Task<BackendResult> DeleteAsync(string backendName, bool force, CancellationToken token = default);

        /// <summary>
        /// Check whether a container exists.
        /// </summary>
        /// <param name="backendName">Backend name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns><see cref="Enums.BackendOutcomeEnum.Success"/> when it exists, <see cref="Enums.BackendOutcomeEnum.NotFound"/>
        /// when it does not, <see cref="Enums.BackendOutcomeEnum.Unavailable"/> when unknown. Never null.</returns>
        Task<BackendResult> ExistsAsync(string backendName, CancellationToken token = default);

        /// <summary>
        /// List every container whose name starts with a prefix, following pages to the end.
        /// </summary>
        /// <param name="prefix">Name prefix, for example <c>wx-</c>; empty for every container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The containers. Never null.</returns>
        /// <exception cref="BackendUnavailableException">A page could not be read.</exception>
        Task<List<BackendContainer>> ListAsync(string prefix, CancellationToken token = default);

        /// <summary>
        /// Write one object, replacing any object with the same key. Used by Warden itself (the first-run example
        /// object); tenants write objects through the data planes.
        /// </summary>
        /// <param name="backendName">Backend container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="contentType">Content type, for example <c>text/plain</c>.</param>
        /// <param name="data">Object bytes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns><see cref="Enums.BackendOutcomeEnum.Success"/> when written. Never null.</returns>
        Task<BackendResult> PutObjectAsync(string backendName, string key, string contentType, byte[] data, CancellationToken token = default);
    }
}
