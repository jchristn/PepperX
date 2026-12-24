namespace PepperX.Sdk
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Key renames: the keys the 0.7.0 migration renamed because they could not be file paths, ordered by container then
    /// old key. A Memory-mode node has nothing to migrate and lists none. See the Key renames section of
    /// docs/REST_API.md.
    /// </summary>
    public sealed partial class PepperXRestClient
    {
        #region Private-Members

        private const string _KeyRenamesPath = "/v1.0/admin/key-renames";
        private const string _CsvMediaType = "text/csv";

        #endregion

        #region Public-Methods-Key-Renames

        /// <summary>
        /// List the keys the 0.7.0 migration renamed (<c>POST /v1.0/admin/key-renames/enumerate</c>). A record whose old
        /// key was not text has <see cref="KeyRename.OldKey"/> null and <see cref="KeyRename.OldKeyBase64"/> set.
        /// </summary>
        /// <param name="query">Filters and page. Null uses defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page.</returns>
        /// <exception cref="PepperXException">A filter is malformed (400).</exception>
        public async Task<EnumerationResult<KeyRename>> EnumerateKeyRenamesAsync(KeyRenameQuery? query = null, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Post, Path(_KeyRenamesPath + "/enumerate")) { Content = JsonBody(query ?? new KeyRenameQuery()) })
            {
                return await SendAsync<EnumerationResult<KeyRename>>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Enumerate every key rename that matches the query, across pages.
        /// </summary>
        /// <param name="query">Filters and page size. Null uses defaults. Not modified.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The records, ordered by container then old key.</returns>
        public IAsyncEnumerable<KeyRename> AllKeyRenamesAsync(KeyRenameQuery? query = null, CancellationToken token = default)
        {
            return StorageHelper.AllAsync<KeyRenameQuery, KeyRename>(EnumerateKeyRenamesAsync, query, token);
        }

        /// <summary>
        /// Read every key rename that matches the filters as CSV (<c>GET /v1.0/admin/key-renames</c> with
        /// <c>Accept: text/csv</c>), unpaged. The header row is
        /// <c>container,old_key,old_key_base64,new_key,rule,renamed_utc</c>; fields with a comma, quote, or line break
        /// are quoted. Only <see cref="KeyRenameQuery.Container"/>, <see cref="KeyRenameQuery.Rule"/>,
        /// <see cref="EnumerationQuery.CreatedAfterUtc"/>, and <see cref="EnumerationQuery.CreatedBeforeUtc"/> apply;
        /// paging is ignored.
        /// </summary>
        /// <param name="query">Filters. Null matches every rename.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The CSV text, header row first.</returns>
        /// <exception cref="PepperXException">A filter is malformed (400).</exception>
        public async Task<string> ExportKeyRenamesCsvAsync(KeyRenameQuery? query = null, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Get, Path(_KeyRenamesPath) + KeyRenameFilterQuery(query)))
            {
                message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(_CsvMediaType));
                using (HttpResponseMessage response = await SendRawAsync(message, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false))
                {
                    await EnsureSuccessAsync(response, token).ConfigureAwait(false);
                    return await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                }
            }
        }

        #endregion

        #region Private-Methods-Key-Renames

        private static string KeyRenameFilterQuery(KeyRenameQuery? query)
        {
            if (query == null) return String.Empty;
            List<string> parameters = new List<string>();
            if (!String.IsNullOrEmpty(query.Container)) parameters.Add("container=" + Escape(query.Container));
            if (query.Rule.HasValue) parameters.Add("rule=" + query.Rule.Value.ToString());
            if (query.CreatedAfterUtc.HasValue) parameters.Add("createdAfterUtc=" + Escape(TimestampHelper.Format(query.CreatedAfterUtc.Value)));
            if (query.CreatedBeforeUtc.HasValue) parameters.Add("createdBeforeUtc=" + Escape(TimestampHelper.Format(query.CreatedBeforeUtc.Value)));
            return parameters.Count == 0 ? String.Empty : "?" + String.Join("&", parameters);
        }

        #endregion
    }
}
