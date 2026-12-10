namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Backend;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// The container client of a balanced <see cref="WardenHarness"/>: creates and deletes go to every Memory node that
    /// answers, and reads go to the first that answers. In a Durable cluster a container exists on every node because
    /// the nodes share PostgreSQL and the extent store; Memory nodes share nothing, so this stands in for that sharing
    /// at the container level only. Objects written through Warden still land on the one node that served the write.
    /// Thread-safe.
    /// </summary>
    public sealed class MirroredBackendClient : IBackendContainerClient, IDisposable
    {
        private readonly List<RestBackendContainerClient> _Nodes = new List<RestBackendContainerClient>();

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="baseUrls">Every node's REST base URL.</param>
        /// <exception cref="ArgumentNullException"><paramref name="baseUrls"/> is null.</exception>
        public MirroredBackendClient(IEnumerable<string> baseUrls)
        {
            ArgumentNullException.ThrowIfNull(baseUrls);
            foreach (string url in baseUrls) _Nodes.Add(new RestBackendContainerClient(url, TimeSpan.FromSeconds(10)));
            if (_Nodes.Count == 0) throw new ArgumentException("At least one node is required.", nameof(baseUrls));
        }

        /// <inheritdoc />
        public async Task<BackendResult> CreateAsync(string backendName, string? body, CancellationToken token = default)
        {
            BackendResult? first = null;
            foreach (RestBackendContainerClient node in _Nodes)
            {
                BackendResult result = await node.CreateAsync(backendName, body, token).ConfigureAwait(false);
                if (result.Outcome == BackendOutcomeEnum.Unavailable) continue;
                if (first == null) first = result;
            }

            return first ?? BackendResult.Unreachable("no node answered");
        }

        /// <inheritdoc />
        public async Task<BackendResult> DeleteAsync(string backendName, bool force, CancellationToken token = default)
        {
            BackendResult? first = null;
            foreach (RestBackendContainerClient node in _Nodes)
            {
                BackendResult result = await node.DeleteAsync(backendName, force, token).ConfigureAwait(false);
                if (result.Outcome == BackendOutcomeEnum.Unavailable) continue;
                if (first == null) first = result;
            }

            return first ?? BackendResult.Unreachable("no node answered");
        }

        /// <inheritdoc />
        public async Task<BackendResult> PutObjectAsync(string backendName, string key, string contentType, byte[] data, CancellationToken token = default)
        {
            BackendResult? first = null;
            foreach (RestBackendContainerClient node in _Nodes)
            {
                BackendResult result = await node.PutObjectAsync(backendName, key, contentType, data, token).ConfigureAwait(false);
                if (result.Outcome == BackendOutcomeEnum.Unavailable) continue;
                if (first == null) first = result;
            }

            return first ?? BackendResult.Unreachable("no node answered");
        }

        /// <inheritdoc />
        public async Task<BackendResult> ExistsAsync(string backendName, CancellationToken token = default)
        {
            BackendResult last = BackendResult.Unreachable("no node answered");
            foreach (RestBackendContainerClient node in _Nodes)
            {
                last = await node.ExistsAsync(backendName, token).ConfigureAwait(false);
                if (last.Outcome != BackendOutcomeEnum.Unavailable) return last;
            }

            return last;
        }

        /// <inheritdoc />
        public async Task<List<BackendContainer>> ListAsync(string prefix, CancellationToken token = default)
        {
            BackendUnavailableException? failure = null;
            foreach (RestBackendContainerClient node in _Nodes)
            {
                try
                {
                    return await node.ListAsync(prefix, token).ConfigureAwait(false);
                }
                catch (BackendUnavailableException e)
                {
                    failure = e;
                }
            }

            throw failure ?? new BackendUnavailableException("no node answered");
        }

        /// <inheritdoc />
        public void Dispose()
        {
            foreach (RestBackendContainerClient node in _Nodes) node.Dispose();
        }
    }
}
