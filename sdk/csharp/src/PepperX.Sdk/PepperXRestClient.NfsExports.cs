namespace PepperX.Sdk
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Http;
    using System.Runtime.CompilerServices;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk.Models;

    /// <summary>
    /// NFS exports: the folders of containers that NFS clients mount, kept on the controller
    /// (<c>/v1.0/admin/nfs/exports</c>). An export is saved even while NFS is off; the answer to create and update
    /// carries <see cref="NfsExport.Warnings"/> that say so. See "NFS exports" in docs/REST_API.md.
    /// </summary>
    public sealed partial class PepperXRestClient
    {
        #region Private-Members

        private const string _NfsExportsPath = "/v1.0/admin/nfs/exports";

        #endregion

        #region Public-Methods-Nfs-Exports

        /// <summary>
        /// Create an NFS export (<c>POST /v1.0/admin/nfs/exports</c>).
        /// </summary>
        /// <param name="request">The export. <see cref="NfsExportRequest.Name"/>, <see cref="NfsExportRequest.ContainerName"/>,
        /// and <see cref="NfsExportRequest.ClientNetworks"/> are required.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The export, with <see cref="NfsExport.Warnings"/>.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
        /// <exception cref="NotADirectoryException"><see cref="NfsExportRequest.Path"/> names a file (409).</exception>
        /// <exception cref="PepperXException">A field is missing or invalid (400, with <c>Context.Field</c> in
        /// <see cref="PepperXException.Body"/>), the container or folder does not exist (404), or the name is taken or
        /// TLS is required without a certificate (409).</exception>
        public async Task<NfsExport> CreateNfsExportAsync(NfsExportRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Post, Path(_NfsExportsPath)) { Content = JsonBody(request) })
            {
                return await SendAsync<NfsExport>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// List NFS exports, ordered by name (<c>POST /v1.0/admin/nfs/exports/enumerate</c>, the body form of
        /// <c>GET /v1.0/admin/nfs/exports?container=&amp;prefix=</c>).
        /// </summary>
        /// <param name="query">Filters and page. Null uses defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page.</returns>
        /// <exception cref="PepperXException">A filter is malformed (400).</exception>
        public async Task<EnumerationResult<NfsExport>> EnumerateNfsExportsAsync(NfsExportQuery? query = null, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Post, Path(_NfsExportsPath + "/enumerate")) { Content = JsonBody(query ?? new NfsExportQuery()) })
            {
                return await SendAsync<EnumerationResult<NfsExport>>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Enumerate every NFS export that matches the query, across pages.
        /// </summary>
        /// <param name="query">Filters and page size. Null uses defaults. Not modified.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The exports, ordered by name.</returns>
        public async IAsyncEnumerable<NfsExport> AllNfsExportsAsync(NfsExportQuery? query = null, [EnumeratorCancellation] CancellationToken token = default)
        {
            NfsExportQuery page = query == null ? new NfsExportQuery() : query.Copy();
            while (true)
            {
                token.ThrowIfCancellationRequested();
                EnumerationResult<NfsExport> result = await EnumerateNfsExportsAsync(page, token).ConfigureAwait(false);
                foreach (NfsExport export in result.Objects) yield return export;
                if (result.EndOfResults || result.Objects.Count == 0) yield break;
                page.Skip = String.IsNullOrEmpty(result.ContinuationToken) ? page.Skip + result.Objects.Count : 0;
                page.ContinuationToken = result.ContinuationToken;
            }
        }

        /// <summary>
        /// Read an NFS export (<c>GET /v1.0/admin/nfs/exports/{id}</c>).
        /// </summary>
        /// <param name="id">Identifier of the export.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The export, or null when it does not exist.</returns>
        /// <exception cref="ArgumentException"><paramref name="id"/> is null or empty.</exception>
        public async Task<NfsExport?> ReadNfsExportAsync(string id, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Get, Path(_NfsExportsPath + "/" + Id(id))))
            {
                return await SendOrNullAsync<NfsExport>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Replace an NFS export (<c>PUT /v1.0/admin/nfs/exports/{id}</c>). Every field of the request is saved, so
        /// start from <see cref="NfsExportRequest.FromExport"/> to change only some.
        /// </summary>
        /// <param name="id">Identifier of the export.</param>
        /// <param name="request">The whole new state of the export.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The export after the change, with <see cref="NfsExport.Warnings"/>.</returns>
        /// <exception cref="ArgumentException"><paramref name="id"/> is null or empty.</exception>
        /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
        /// <exception cref="NotADirectoryException"><see cref="NfsExportRequest.Path"/> names a file (409).</exception>
        /// <exception cref="PepperXException">A field is missing or invalid (400), the export, container, or folder does
        /// not exist (404), or the name is taken or TLS is required without a certificate (409).</exception>
        public async Task<NfsExport> UpdateNfsExportAsync(string id, NfsExportRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Put, Path(_NfsExportsPath + "/" + Id(id))) { Content = JsonBody(request) })
            {
                return await SendAsync<NfsExport>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Delete an NFS export (<c>DELETE /v1.0/admin/nfs/exports/{id}</c>). Clients that have it mounted lose access;
        /// the container and its data are not touched.
        /// </summary>
        /// <param name="id">Identifier of the export.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when deleted; false when it did not exist.</returns>
        /// <exception cref="ArgumentException"><paramref name="id"/> is null or empty.</exception>
        public async Task<bool> DeleteNfsExportAsync(string id, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Delete, Path(_NfsExportsPath + "/" + Id(id))))
            using (HttpResponseMessage response = await SendRawAsync(message, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false))
            {
                if (response.StatusCode == HttpStatusCode.NotFound) return false;
                await EnsureSuccessAsync(response, token).ConfigureAwait(false);
                return true;
            }
        }

        #endregion
    }
}
