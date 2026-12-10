namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Backend;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// A PepperX container client that forwards to a real one and can be told to fail deletes, so tests can drive the
    /// tenant nuke's incomplete and resumed paths.
    /// </summary>
    public sealed class FlakyBackendClient : IBackendContainerClient, IDisposable
    {
        /// <summary>
        /// While true, every delete answers <see cref="BackendOutcomeEnum.Unavailable"/> without reaching the node.
        /// </summary>
        public bool FailDeletes { get; set; } = false;

        /// <summary>
        /// The real client.
        /// </summary>
        public RestBackendContainerClient Inner { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="baseUrl">The node's REST base URL.</param>
        public FlakyBackendClient(string baseUrl)
        {
            Inner = new RestBackendContainerClient(baseUrl);
        }

        /// <inheritdoc/>
        public Task<BackendResult> CreateAsync(string backendName, string? body, CancellationToken token = default)
        {
            return Inner.CreateAsync(backendName, body, token);
        }

        /// <inheritdoc/>
        public Task<BackendResult> DeleteAsync(string backendName, bool force, CancellationToken token = default)
        {
            if (FailDeletes) return Task.FromResult(BackendResult.Unreachable("test: deletes are failing"));
            return Inner.DeleteAsync(backendName, force, token);
        }

        /// <inheritdoc/>
        public Task<BackendResult> ExistsAsync(string backendName, CancellationToken token = default)
        {
            if (FailDeletes) return Task.FromResult(BackendResult.Unreachable("test: the node is unreachable"));
            return Inner.ExistsAsync(backendName, token);
        }

        /// <inheritdoc/>
        public Task<List<BackendContainer>> ListAsync(string prefix, CancellationToken token = default)
        {
            return Inner.ListAsync(prefix, token);
        }

        /// <inheritdoc/>
        public Task<BackendResult> PutObjectAsync(string backendName, string key, string contentType, byte[] data, CancellationToken token = default)
        {
            return Inner.PutObjectAsync(backendName, key, contentType, data, token);
        }

        /// <summary>
        /// Dispose the real client.
        /// </summary>
        public void Dispose()
        {
            Inner.Dispose();
        }
    }
}
