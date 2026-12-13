namespace PepperX.Sdk.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Audit records: system-wide (<c>/v1.0/audit</c>, system administrators) or one tenant's
    /// (<c>/v1.0/tenants/{tenantGuid}/audit</c>). Search, read, delete one, delete matching, and prune. Thread-safe.
    /// </summary>
    public sealed class WardenAuditCollection : WardenPagedCollection<WardenAuditRecord, WardenAuditQuery>
    {
        #region Constructors-and-Factories

        internal WardenAuditCollection(WardenTransport transport, string path)
            : base(transport, path)
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read an audit record.
        /// </summary>
        /// <param name="id">Audit record ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null when it does not exist (404).</returns>
        /// <exception cref="ArgumentNullException"><paramref name="id"/> is null or empty.</exception>
        /// <exception cref="WardenException">The server refused the request with a status other than 404.</exception>
        public Task<WardenAuditRecord?> ReadAsync(string id, CancellationToken token = default)
        {
            return Transport.ReadAsync<WardenAuditRecord>(ItemPath(id), token);
        }

        /// <summary>
        /// Delete an audit record.
        /// </summary>
        /// <param name="id">Audit record ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="id"/> is null or empty.</exception>
        /// <exception cref="WardenException">The server refused the request.</exception>
        public Task DeleteAsync(string id, CancellationToken token = default)
        {
            return Transport.SendNoContentAsync(HttpMethod.Delete, ItemPath(id), null, token);
        }

        /// <summary>
        /// Delete every audit record matching the filters (paging fields are ignored).
        /// </summary>
        /// <param name="query">Filters.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of records deleted.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="query"/> is null.</exception>
        /// <exception cref="WardenException">The server refused the request.</exception>
        public async Task<long> DeleteMatchingAsync(WardenAuditQuery query, CancellationToken token = default)
        {
            if (query == null) throw new ArgumentNullException(nameof(query));
            WardenDeleteCount result = await Transport.SendAsync<WardenDeleteCount>(HttpMethod.Post, Path + "/delete", query, token).ConfigureAwait(false);
            return result.DeletedCount;
        }

        /// <summary>
        /// Delete audit records created before a time.
        /// </summary>
        /// <param name="olderThanUtc">Cutoff, UTC.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of records deleted.</returns>
        /// <exception cref="WardenException">The server refused the request.</exception>
        public async Task<long> PruneAsync(DateTime olderThanUtc, CancellationToken token = default)
        {
            WardenAuditPruneRequest body = new WardenAuditPruneRequest { OlderThanUtc = olderThanUtc };
            WardenDeleteCount result = await Transport.SendAsync<WardenDeleteCount>(HttpMethod.Post, Path + "/prune", body, token).ConfigureAwait(false);
            return result.DeletedCount;
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Add the <c>GET</c> query parameters: paging, search, and the filters the list route accepts.
        /// </summary>
        /// <param name="parameters">Parameters to add to.</param>
        /// <param name="query">Query.</param>
        /// <exception cref="ArgumentException">The query sets more than one event type, or creation bounds.</exception>
        protected override void AppendListParameters(List<KeyValuePair<string, string>> parameters, WardenAuditQuery query)
        {
            base.AppendListParameters(parameters, query);
            if (query.EventTypes != null && query.EventTypes.Count > 1) throw new ArgumentException("The GET list accepts one event type; use EnumerateAsync for more.", nameof(query));
            Add(parameters, "tenantId", query.TenantId);
            if (query.EventTypes != null && query.EventTypes.Count == 1) Add(parameters, "eventType", WardenJson.EnumText(query.EventTypes[0]));
            Add(parameters, "principalId", query.PrincipalId);
            Add(parameters, "userId", query.UserId);
            Add(parameters, "credentialId", query.CredentialId);
            Add(parameters, "sessionId", query.SessionId);
            Add(parameters, "resourceId", query.ResourceId);
            Add(parameters, "requestId", query.RequestId);
            Add(parameters, "correlationId", query.CorrelationId);
            if (query.Protocol != null) Add(parameters, "protocol", query.Protocol.Value.ToString());
            Add(parameters, "requestType", query.RequestType);
            if (query.StatusCode != null) Add(parameters, "statusCode", query.StatusCode.Value.ToString(CultureInfo.InvariantCulture));
            Add(parameters, "fromUtc", query.FromUtc);
            Add(parameters, "toUtc", query.ToUtc);
        }

        #endregion
    }
}
