namespace PepperX.Sdk.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Warden's request history (<c>/v1.0/api/request-history</c>). Tenant callers see their own tenant; system
    /// administrators see everything and may filter by tenant. Thread-safe.
    /// </summary>
    public sealed class WardenRequestHistoryCollection : WardenPagedCollection<WardenRequestHistoryEntry, WardenRequestHistoryQuery>
    {
        #region Constructors-and-Factories

        internal WardenRequestHistoryCollection(WardenTransport transport)
            : base(transport, "/v1.0/api/request-history")
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read an entry, with headers and any captured bodies.
        /// </summary>
        /// <param name="id">Entry ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The entry, or null when it does not exist (404).</returns>
        /// <exception cref="ArgumentNullException"><paramref name="id"/> is null or empty.</exception>
        /// <exception cref="WardenException">The server refused the request with a status other than 404.</exception>
        public Task<WardenRequestHistoryEntry?> ReadAsync(string id, CancellationToken token = default)
        {
            return Transport.ReadAsync<WardenRequestHistoryEntry>(ItemPath(id), token);
        }

        /// <summary>
        /// Delete an entry.
        /// </summary>
        /// <param name="id">Entry ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="id"/> is null or empty.</exception>
        /// <exception cref="WardenException">The server refused the request.</exception>
        public Task DeleteAsync(string id, CancellationToken token = default)
        {
            return Transport.SendNoContentAsync(HttpMethod.Delete, ItemPath(id), null, token);
        }

        /// <summary>
        /// Delete every entry matching the filters (paging fields are ignored).
        /// </summary>
        /// <param name="query">Filters, or null for every entry the caller may see.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of entries deleted.</returns>
        /// <exception cref="WardenException">The server refused the request.</exception>
        public async Task<long> DeleteMatchingAsync(WardenRequestHistoryQuery? query = null, CancellationToken token = default)
        {
            List<KeyValuePair<string, string>> parameters = new List<KeyValuePair<string, string>>();
            AppendFilters(parameters, query ?? new WardenRequestHistoryQuery());
            WardenDeleteCount result = await Transport.SendAsync<WardenDeleteCount>(HttpMethod.Delete, Path + WardenTransport.Query(parameters), null, token).ConfigureAwait(false);
            return result.DeletedCount;
        }

        /// <summary>
        /// Time-bucketed counts for charts. Every bucket in the range is returned.
        /// </summary>
        /// <param name="fromUtc">Range start, UTC, inclusive.</param>
        /// <param name="toUtc">Range end, UTC, exclusive.</param>
        /// <param name="bucketMinutes">Bucket width in minutes. Minimum 1. A range needing more than 1000 buckets is refused.</param>
        /// <param name="filters">Further filters (their time range and paging fields are ignored), or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The summary.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="bucketMinutes"/> is below 1.</exception>
        /// <exception cref="WardenException">The server refused the request.</exception>
        public Task<WardenRequestHistorySummary> SummaryAsync(DateTime fromUtc, DateTime toUtc, int bucketMinutes, WardenRequestHistoryQuery? filters = null, CancellationToken token = default)
        {
            if (bucketMinutes < 1) throw new ArgumentOutOfRangeException(nameof(bucketMinutes));
            WardenRequestHistoryQuery source = filters ?? new WardenRequestHistoryQuery();
            WardenRequestHistoryQuery query = new WardenRequestHistoryQuery
            {
                TenantId = source.TenantId,
                UserId = source.UserId,
                Method = source.Method,
                StatusCode = source.StatusCode,
                PathContains = source.PathContains,
                Protocol = source.Protocol,
                FromUtc = fromUtc,
                ToUtc = toUtc
            };
            List<KeyValuePair<string, string>> parameters = new List<KeyValuePair<string, string>>();
            AppendFilters(parameters, query);
            Add(parameters, "bucketMinutes", bucketMinutes.ToString(CultureInfo.InvariantCulture));
            return Transport.SendAsync<WardenRequestHistorySummary>(HttpMethod.Get, Path + "/summary" + WardenTransport.Query(parameters), null, token);
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Add the <c>GET</c> query parameters: paging and the filters.
        /// </summary>
        /// <param name="parameters">Parameters to add to.</param>
        /// <param name="query">Query.</param>
        /// <exception cref="ArgumentException">The query sets <see cref="WardenEnumerationQuery.Search"/> or creation bounds.</exception>
        protected override void AppendListParameters(List<KeyValuePair<string, string>> parameters, WardenRequestHistoryQuery query)
        {
            if (query.CreatedAfterUtc != null || query.CreatedBeforeUtc != null || query.Search != null) throw new ArgumentException("The GET list does not accept Search, CreatedAfterUtc, or CreatedBeforeUtc; use EnumerateAsync.", nameof(query));
            AppendPaging(parameters, query, false);
            AppendFilters(parameters, query);
        }

        #endregion

        #region Private-Methods

        private static void AppendFilters(List<KeyValuePair<string, string>> parameters, WardenRequestHistoryQuery query)
        {
            Add(parameters, "tenantId", query.TenantId);
            Add(parameters, "userId", query.UserId);
            Add(parameters, "method", query.Method);
            if (query.StatusCode != null) Add(parameters, "statusCode", query.StatusCode.Value.ToString(CultureInfo.InvariantCulture));
            Add(parameters, "pathContains", query.PathContains);
            if (query.Protocol != null) Add(parameters, "protocol", WardenJson.EnumText(query.Protocol.Value));
            Add(parameters, "fromUtc", query.FromUtc);
            Add(parameters, "toUtc", query.ToUtc);
        }

        #endregion
    }
}
