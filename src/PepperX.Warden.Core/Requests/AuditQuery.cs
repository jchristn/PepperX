namespace PepperX.Warden.Core.Requests
{
    using System;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// Body of <c>POST .../audit/enumerate</c>: the <see cref="EnumerationQuery"/> fields plus the
    /// <see cref="AuditFilter"/> fields, so the GET list's query parameters and the POST body carry the same names.
    /// </summary>
    public class AuditQuery : EnumerationQuery
    {
        /// <summary>
        /// Tenant (system routes only; a tenant route always uses its own tenant).
        /// </summary>
        public string? TenantId { get; set; } = null;

        /// <summary>
        /// Event types; empty for any.
        /// </summary>
        public List<AuditEventTypeEnum>? EventTypes { get; set; } = null;

        /// <summary>
        /// Principal ID.
        /// </summary>
        public string? PrincipalId { get; set; } = null;

        /// <summary>
        /// User ID.
        /// </summary>
        public string? UserId { get; set; } = null;

        /// <summary>
        /// Credential ID.
        /// </summary>
        public string? CredentialId { get; set; } = null;

        /// <summary>
        /// Session ID.
        /// </summary>
        public string? SessionId { get; set; } = null;

        /// <summary>
        /// Resource ID.
        /// </summary>
        public string? ResourceId { get; set; } = null;

        /// <summary>
        /// Request ID.
        /// </summary>
        public string? RequestId { get; set; } = null;

        /// <summary>
        /// Correlation ID.
        /// </summary>
        public string? CorrelationId { get; set; } = null;

        /// <summary>
        /// Protocol.
        /// </summary>
        public ProtocolEnum? Protocol { get; set; } = null;

        /// <summary>
        /// Request type (the logical operation, such as <c>ObjectWrite</c> or <c>ContainerAclRead</c>), matched exactly.
        /// </summary>
        public string? RequestType { get; set; } = null;

        /// <summary>
        /// HTTP status code.
        /// </summary>
        public int? StatusCode { get; set; } = null;

        /// <summary>
        /// Range start, inclusive (UTC).
        /// </summary>
        public DateTime? FromUtc { get; set; } = null;

        /// <summary>
        /// Range end, exclusive (UTC).
        /// </summary>
        public DateTime? ToUtc { get; set; } = null;

        /// <summary>
        /// The filter part.
        /// </summary>
        /// <returns>A new filter. Never null.</returns>
        public AuditFilter ToFilter()
        {
            AuditFilter filter = new AuditFilter();
            filter.TenantId = TenantId;
            if (EventTypes != null) filter.EventTypes = new List<AuditEventTypeEnum>(EventTypes);
            filter.PrincipalId = PrincipalId;
            filter.UserId = UserId;
            filter.CredentialId = CredentialId;
            filter.SessionId = SessionId;
            filter.ResourceId = ResourceId;
            filter.RequestId = RequestId;
            filter.CorrelationId = CorrelationId;
            filter.Protocol = Protocol;
            filter.RequestType = String.IsNullOrWhiteSpace(RequestType) ? null : RequestType.Trim();
            filter.StatusCode = StatusCode;
            filter.FromUtc = FromUtc;
            filter.ToUtc = ToUtc;
            return filter;
        }

        /// <summary>
        /// The enumeration part.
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
