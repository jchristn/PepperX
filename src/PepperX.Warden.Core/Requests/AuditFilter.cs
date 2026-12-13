namespace PepperX.Warden.Core.Requests
{
    using System;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// Typed filter for audit search, bulk delete, and the audit routes. Every set member narrows the match; an empty
    /// filter matches every record in scope. Paging and ordering come from the <see cref="EnumerationQuery"/> passed
    /// next to it.
    /// </summary>
    public class AuditFilter
    {
        /// <summary>
        /// Most event types one filter may name: 64.
        /// </summary>
        public const int MaxEventTypes = 64;

        /// <summary>
        /// Tenant to match. Used only by the system methods (null matches every tenant, including null-tenant
        /// records); tenant-scoped methods ignore it and use their own tenant argument.
        /// </summary>
        public string? TenantId { get; set; } = null;

        /// <summary>
        /// Event types to match, or empty for any. At most <see cref="MaxEventTypes"/>. Never null.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">More than <see cref="MaxEventTypes"/> values.</exception>
        public List<AuditEventTypeEnum> EventTypes
        {
            get
            {
                return _EventTypes;
            }
            set
            {
                List<AuditEventTypeEnum> list = value ?? new List<AuditEventTypeEnum>();
                if (list.Count > MaxEventTypes) throw new ArgumentOutOfRangeException(nameof(EventTypes), "At most " + MaxEventTypes + " event types may be given.");
                _EventTypes = list;
            }
        }

        /// <summary>
        /// Principal ID to match, or null.
        /// </summary>
        public string? PrincipalId { get; set; } = null;

        /// <summary>
        /// User ID to match, or null.
        /// </summary>
        public string? UserId { get; set; } = null;

        /// <summary>
        /// Credential ID to match, or null.
        /// </summary>
        public string? CredentialId { get; set; } = null;

        /// <summary>
        /// Session ID to match, or null.
        /// </summary>
        public string? SessionId { get; set; } = null;

        /// <summary>
        /// Resource ID to match, or null.
        /// </summary>
        public string? ResourceId { get; set; } = null;

        /// <summary>
        /// Request ID to match, or null.
        /// </summary>
        public string? RequestId { get; set; } = null;

        /// <summary>
        /// Correlation ID to match, or null.
        /// </summary>
        public string? CorrelationId { get; set; } = null;

        /// <summary>
        /// Protocol to match, or null.
        /// </summary>
        public ProtocolEnum? Protocol { get; set; } = null;

        /// <summary>
        /// Request type to match exactly, or null: the logical operation an authorization decision named
        /// (<c>ObjectWrite</c>, <c>ContainerAclRead</c>, <c>ObjectVersionDelete</c>), shared by REST, S3, WebSockets, and
        /// MCP (S22.5).
        /// </summary>
        public string? RequestType { get; set; } = null;

        /// <summary>
        /// HTTP status code to match, or null (S22.5).
        /// </summary>
        public int? StatusCode { get; set; } = null;

        /// <summary>
        /// Authentication result to match, or null.
        /// </summary>
        public AuthenticationResultEnum? AuthenticationResult { get; set; } = null;

        /// <summary>
        /// Authorization result to match, or null.
        /// </summary>
        public AuthorizationResultEnum? AuthorizationResult { get; set; } = null;

        /// <summary>
        /// Only records created at or after this UTC time, or null.
        /// </summary>
        public DateTime? FromUtc { get; set; } = null;

        /// <summary>
        /// Only records created before this UTC time, or null.
        /// </summary>
        public DateTime? ToUtc { get; set; } = null;

        private List<AuditEventTypeEnum> _EventTypes = new List<AuditEventTypeEnum>();
    }
}
