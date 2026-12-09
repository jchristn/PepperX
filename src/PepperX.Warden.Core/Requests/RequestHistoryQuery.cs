namespace PepperX.Warden.Core.Requests
{
    using System;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// Body of <c>POST /v1.0/api/request-history/enumerate</c>: the paging members of <see cref="EnumerationQuery"/>
    /// plus the request history filter fields, which the <c>GET</c> form takes as query parameters.
    /// </summary>
    public class RequestHistoryQuery : EnumerationQuery
    {
        /// <summary>
        /// Tenant to widen or narrow to; honored only for system administrators. Null for the caller's own scope.
        /// </summary>
        public string? TenantId { get; set; } = null;

        /// <summary>
        /// User ID to match, or null.
        /// </summary>
        public string? UserId { get; set; } = null;

        /// <summary>
        /// HTTP method to match, or null.
        /// </summary>
        public string? Method { get; set; } = null;

        /// <summary>
        /// Status code to match, or null.
        /// </summary>
        public int? StatusCode { get; set; } = null;

        /// <summary>
        /// Case-insensitive substring of the path, or null.
        /// </summary>
        public string? PathContains { get; set; } = null;

        /// <summary>
        /// Protocol to match, or null.
        /// </summary>
        public ProtocolEnum? Protocol { get; set; } = null;

        /// <summary>
        /// Only entries created at or after this UTC time, or null.
        /// </summary>
        public DateTime? FromUtc { get; set; } = null;

        /// <summary>
        /// Only entries created before this UTC time, or null.
        /// </summary>
        public DateTime? ToUtc { get; set; } = null;

        /// <summary>
        /// The filter part of this query.
        /// </summary>
        /// <returns>A new filter. Never null.</returns>
        public RequestHistoryFilter ToFilter()
        {
            RequestHistoryFilter filter = new RequestHistoryFilter();
            filter.TenantId = TenantId;
            filter.UserId = UserId;
            filter.Method = Method;
            filter.StatusCode = StatusCode;
            filter.PathContains = PathContains;
            filter.Protocol = Protocol;
            filter.FromUtc = FromUtc;
            filter.ToUtc = ToUtc;
            return filter;
        }

        /// <summary>
        /// The paging part of this query.
        /// </summary>
        /// <returns>A new query. Never null.</returns>
        public EnumerationQuery ToEnumerationQuery()
        {
            EnumerationQuery query = new EnumerationQuery();
            query.MaxResults = MaxResults;
            query.Skip = Skip;
            query.ContinuationToken = ContinuationToken;
            query.Ordering = Ordering;
            query.CreatedAfterUtc = CreatedAfterUtc;
            query.CreatedBeforeUtc = CreatedBeforeUtc;
            query.Search = Search;
            return query;
        }
    }
}
