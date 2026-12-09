namespace PepperX.Sdk.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Net.Http;
    using System.Runtime.CompilerServices;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A Warden collection that pages: <see cref="ListAsync"/> (<c>GET</c> with query parameters),
    /// <see cref="EnumerateAsync"/> (<c>POST .../enumerate</c> with the query in the body), and <see cref="AllAsync"/>
    /// (every record, following continuation tokens). Thread-safe.
    /// </summary>
    /// <typeparam name="TRecord">Record type.</typeparam>
    /// <typeparam name="TQuery">Query type.</typeparam>
    public abstract class WardenPagedCollection<TRecord, TQuery>
        where TRecord : class
        where TQuery : WardenEnumerationQuery, new()
    {
        #region Public-Members

        /// <summary>
        /// The collection's path below the management base URL, for example <c>/v1.0/tenants</c>.
        /// </summary>
        public string Path { get; }

        #endregion

        #region Internal-Members

        internal WardenTransport Transport { get; }

        #endregion

        #region Constructors-and-Factories

        internal WardenPagedCollection(WardenTransport transport, string path)
        {
            Transport = transport ?? throw new ArgumentNullException(nameof(transport));
            Path = path ?? throw new ArgumentNullException(nameof(path));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read one page with <c>GET</c> and query parameters.
        /// </summary>
        /// <param name="query">Paging, ordering, and filters, or null for the first page with the server's defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The page.</returns>
        /// <exception cref="ArgumentException">The query sets a field the <c>GET</c> route does not accept; use <see cref="EnumerateAsync"/>.</exception>
        /// <exception cref="WardenException">The server refused the request.</exception>
        public Task<WardenEnumerationResult<TRecord>> ListAsync(TQuery? query = null, CancellationToken token = default)
        {
            List<KeyValuePair<string, string>> parameters = new List<KeyValuePair<string, string>>();
            AppendListParameters(parameters, query ?? new TQuery());
            return Transport.SendAsync<WardenEnumerationResult<TRecord>>(HttpMethod.Get, Path + WardenTransport.Query(parameters), null, token);
        }

        /// <summary>
        /// Read one page with <c>POST .../enumerate</c> and the query in the body.
        /// </summary>
        /// <param name="query">Paging, ordering, and filters, or null for the first page with the server's defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The page.</returns>
        /// <exception cref="WardenException">The server refused the request.</exception>
        public Task<WardenEnumerationResult<TRecord>> EnumerateAsync(TQuery? query = null, CancellationToken token = default)
        {
            return Transport.SendAsync<WardenEnumerationResult<TRecord>>(HttpMethod.Post, Path + "/enumerate", query ?? new TQuery(), token);
        }

        /// <summary>
        /// Every record matching the query, read page by page with <c>POST .../enumerate</c> and continuation tokens. The
        /// query is not modified. Stops at the last page, at a page without a continuation token, or at an empty page.
        /// </summary>
        /// <param name="query">Page size, ordering, and filters, or null for the server's defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The records, in server order.</returns>
        /// <exception cref="WardenException">The server refused a request.</exception>
        public async IAsyncEnumerable<TRecord> AllAsync(TQuery? query = null, [EnumeratorCancellation] CancellationToken token = default)
        {
            JsonObject body = JsonSerializer.SerializeToNode(query ?? new TQuery(), typeof(TQuery), WardenJson.Options) as JsonObject ?? new JsonObject();
            HashSet<string> seenTokens = new HashSet<string>(StringComparer.Ordinal);
            while (true)
            {
                WardenEnumerationResult<TRecord> page = await Transport.SendAsync<WardenEnumerationResult<TRecord>>(HttpMethod.Post, Path + "/enumerate", body, token).ConfigureAwait(false);
                foreach (TRecord record in page.Objects) yield return record;
                if (page.EndOfResults || page.Objects.Count == 0 || String.IsNullOrEmpty(page.ContinuationToken)) yield break;
                if (!seenTokens.Add(page.ContinuationToken)) yield break;
                body = (JsonObject)body.DeepClone();
                body["continuationToken"] = page.ContinuationToken;
                body.Remove("skip");
            }
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Add the <c>GET</c> query parameters for a query. The base adds <c>maxResults</c>, <c>skip</c>,
        /// <c>continuationToken</c>, <c>ordering</c>, and <c>search</c>.
        /// </summary>
        /// <param name="parameters">Parameters to add to.</param>
        /// <param name="query">Query.</param>
        /// <exception cref="ArgumentException">The query sets a field the <c>GET</c> route does not accept.</exception>
        protected virtual void AppendListParameters(List<KeyValuePair<string, string>> parameters, TQuery query)
        {
            if (query.CreatedAfterUtc != null || query.CreatedBeforeUtc != null) throw new ArgumentException("The GET list does not accept CreatedAfterUtc or CreatedBeforeUtc; use EnumerateAsync.", nameof(query));
            AppendPaging(parameters, query, true);
        }

        /// <summary>
        /// Add <c>maxResults</c>, <c>skip</c>, <c>continuationToken</c>, <c>ordering</c>, and optionally <c>search</c>.
        /// </summary>
        /// <param name="parameters">Parameters to add to.</param>
        /// <param name="query">Query.</param>
        /// <param name="includeSearch">Whether to add <c>search</c>.</param>
        protected static void AppendPaging(List<KeyValuePair<string, string>> parameters, WardenEnumerationQuery query, bool includeSearch)
        {
            if (query.MaxResults != null) Add(parameters, "maxResults", query.MaxResults.Value.ToString(CultureInfo.InvariantCulture));
            if (query.Skip != null) Add(parameters, "skip", query.Skip.Value.ToString(CultureInfo.InvariantCulture));
            Add(parameters, "continuationToken", query.ContinuationToken);
            if (query.Ordering != null) Add(parameters, "ordering", WardenJson.EnumText(query.Ordering.Value));
            if (includeSearch) Add(parameters, "search", query.Search);
        }

        /// <summary>
        /// Add a parameter when the value is not null or empty.
        /// </summary>
        /// <param name="parameters">Parameters to add to.</param>
        /// <param name="name">Name.</param>
        /// <param name="value">Value.</param>
        protected static void Add(List<KeyValuePair<string, string>> parameters, string name, string? value)
        {
            if (!String.IsNullOrEmpty(value)) parameters.Add(new KeyValuePair<string, string>(name, value));
        }

        /// <summary>
        /// Add a UTC time parameter when the value is not null.
        /// </summary>
        /// <param name="parameters">Parameters to add to.</param>
        /// <param name="name">Name.</param>
        /// <param name="value">Value.</param>
        protected static void Add(List<KeyValuePair<string, string>> parameters, string name, DateTime? value)
        {
            if (value != null) parameters.Add(new KeyValuePair<string, string>(name, WardenJson.DateText(value.Value)));
        }

        /// <summary>
        /// The path of one record.
        /// </summary>
        /// <param name="id">Record ID.</param>
        /// <returns>The path.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="id"/> is null or empty.</exception>
        protected string ItemPath(string id)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            return Path + "/" + WardenTransport.Escape(id);
        }

        #endregion
    }
}
