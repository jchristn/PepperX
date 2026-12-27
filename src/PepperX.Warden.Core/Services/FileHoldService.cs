namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;
    using PepperX.Warden.Core.Backend;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// The open files and locks of NFS and SMB clients in one tenant's containers (archive/FILE_PROTOCOLS_PLAN.md FP16.6). The nodes know no
    /// tenants, so every request to them names the tenant's containers from the registry, and the nodes leave out all else. Safe for
    /// concurrent use.
    /// </summary>
    public sealed class FileHoldService
    {
        #region Private-Members

        private const int _PageSize = 1000;
        private readonly DatabaseDriverBase _Database;
        private readonly IBackendFileHoldClient _Backend;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Warden's database.</param>
        /// <param name="backend">The nodes.</param>
        /// <exception cref="ArgumentNullException">A dependency is null.</exception>
        public FileHoldService(DatabaseDriverBase database, IBackendFileHoldClient backend)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
            _Backend = backend ?? throw new ArgumentNullException(nameof(backend));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// List open files and locks in a tenant's containers.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="query">Query. Containers names the tenant's containers as the tenant does; null for all of them.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The page, with the containers' names in the tenant.</returns>
        /// <exception cref="BackendUnavailableException">No node answered.</exception>
        public async Task<PepperX.Core.Enumeration.EnumerationResult<FileHold>> ListAsync(string tenantId, FileHoldQuery query, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(query);
            Dictionary<string, string> names = await NamesAsync(tenantId, query.Containers, token).ConfigureAwait(false);
            query.Containers = new List<string>(names.Keys);
            PepperX.Core.Enumeration.EnumerationResult<FileHold> page = await _Backend.ListHoldsAsync(query, token).ConfigureAwait(false);
            foreach (FileHold hold in page.Objects) Rename(hold, names);
            return page;
        }

        /// <summary>
        /// Release an open file or lock in a tenant's containers, or everything a client holds in them.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="request">Request. Containers names the tenant's containers as the tenant does; null for all of them.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The outcome with the containers' names in the tenant, or null when nothing in them matches.</returns>
        /// <exception cref="BackendUnavailableException">No node answered.</exception>
        public async Task<FileHoldReleaseResult?> ReleaseAsync(string tenantId, FileHoldReleaseRequest request, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            Dictionary<string, string> names = await NamesAsync(tenantId, request.Containers, token).ConfigureAwait(false);
            FileHoldReleaseRequest scoped = new FileHoldReleaseRequest { Id = request.Id, ClientId = request.ClientId, Reason = request.Reason, Containers = new List<string>(names.Keys) };
            FileHoldReleaseResult? result = await _Backend.ReleaseHoldsAsync(scoped, token).ConfigureAwait(false);
            if (result == null) return null;
            foreach (FileHoldReleaseItem item in result.Items) Rename(item.Hold, names);
            return result;
        }

        #endregion

        #region Private-Methods

        // The tenant's names by the names on the nodes.
        private async Task<Dictionary<string, string>> NamesAsync(string tenantId, List<string>? wanted, CancellationToken token)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            Dictionary<string, string> names = new Dictionary<string, string>(StringComparer.Ordinal);
            if (wanted != null)
            {
                foreach (string name in wanted)
                {
                    FrontendContainer? container = await _Database.Containers.ReadByNameAsync(tenantId, name, token).ConfigureAwait(false);
                    if (container != null) names[container.BackendName] = container.Name;
                }

                return names;
            }

            PepperX.Warden.Core.Requests.EnumerationQuery query = new PepperX.Warden.Core.Requests.EnumerationQuery { MaxResults = _PageSize };
            while (true)
            {
                PepperX.Warden.Core.Responses.EnumerationResult<FrontendContainer> page = await _Database.Containers.EnumerateAsync(tenantId, query, token).ConfigureAwait(false);
                foreach (FrontendContainer container in page.Objects) names[container.BackendName] = container.Name;
                if (page.EndOfResults || String.IsNullOrEmpty(page.ContinuationToken)) return names;
                query.ContinuationToken = page.ContinuationToken;
            }
        }

        private static void Rename(FileHold hold, Dictionary<string, string> names)
        {
            hold.Container = hold.Container != null && names.TryGetValue(hold.Container, out string? name) ? name : null;
        }

        #endregion
    }
}
