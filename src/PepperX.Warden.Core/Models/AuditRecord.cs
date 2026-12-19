namespace PepperX.Warden.Core.Models
{
    using System;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Helpers;

    /// <summary>
    /// One security event (<c>auditrecords</c>; <c>AUTHENTICATION.md</c>, Audit Record Fields). Records are append-only:
    /// there is no update method. Text fields longer than their column are cut to fit when stored (lengths below).
    /// </summary>
    public class AuditRecord
    {
        /// <summary>
        /// Longest <see cref="Details"/> stored, in characters.
        /// </summary>
        public const int MaxDetailsLength = 65536;

        /// <summary>
        /// Identifier, a 24-character PrettyId with the <c>aud_</c> prefix. Generated on construction.
        /// </summary>
        public string Id { get; set; } = IdGenerator.AuditId();

        /// <summary>
        /// Event type.
        /// </summary>
        public AuditEventTypeEnum EventType { get; set; } = AuditEventTypeEnum.AuthFailure;

        /// <summary>
        /// Request ID, or null for events without a request (for example a reconcile finding). Up to 64 characters.
        /// </summary>
        public string? RequestId { get; set; } = null;

        /// <summary>
        /// Correlation ID, or null. Up to 128 characters.
        /// </summary>
        public string? CorrelationId { get; set; } = null;

        /// <summary>
        /// W3C trace ID, or null. Up to 64 characters.
        /// </summary>
        public string? TraceId { get; set; } = null;

        /// <summary>
        /// Surface the request arrived on, or null.
        /// </summary>
        public ProtocolEnum? Protocol { get; set; } = null;

        /// <summary>
        /// Authentication scheme, or null when none was detected.
        /// </summary>
        public AuthSchemeEnum? AuthScheme { get; set; } = null;

        /// <summary>
        /// Whether the request's signature came in a presigned URL or an upload form, so that anyone may have sent it. Not stored.
        /// </summary>
        internal bool IsDelegated { get; set; } = false;

        /// <summary>
        /// Principal type, or null when unresolved.
        /// </summary>
        public PrincipalTypeEnum? PrincipalType { get; set; } = null;

        /// <summary>
        /// Principal ID (administrator, user, or credential), or null when unresolved.
        /// </summary>
        public string? PrincipalId { get; set; } = null;

        /// <summary>
        /// Session ID, or null.
        /// </summary>
        public string? SessionId { get; set; } = null;

        /// <summary>
        /// Tenant ID, or null for platform events and failures before tenant resolution. Null-tenant records are
        /// visible only through the system methods.
        /// </summary>
        public string? TenantId { get; set; } = null;

        /// <summary>
        /// Resource ID (for example a frontend container), or null.
        /// </summary>
        public string? ResourceId { get; set; } = null;

        /// <summary>
        /// User ID, or null.
        /// </summary>
        public string? UserId { get; set; } = null;

        /// <summary>
        /// Credential ID, or null.
        /// </summary>
        public string? CredentialId { get; set; } = null;

        /// <summary>
        /// Request type from the operation scope map, or null. Up to 64 characters.
        /// </summary>
        public string? RequestType { get; set; } = null;

        /// <summary>
        /// HTTP method, or the RESP or MCP command name, or null. Up to 16 characters.
        /// </summary>
        public string? HttpMethod { get; set; } = null;

        /// <summary>
        /// URL path without the query string, or null. Up to 2048 characters.
        /// </summary>
        public string? UrlPath { get; set; } = null;

        /// <summary>
        /// Client address, or null. Up to 64 characters.
        /// </summary>
        public string? SourceIp { get; set; } = null;

        /// <summary>
        /// Authentication result, or null when authentication did not run.
        /// </summary>
        public AuthenticationResultEnum? AuthenticationResult { get; set; } = null;

        /// <summary>
        /// Authorization result, or null when authorization did not run.
        /// </summary>
        public AuthorizationResultEnum? AuthorizationResult { get; set; } = null;

        /// <summary>
        /// Free-text denial or failure reason, or null. Never contains secrets. Up to 1024 characters.
        /// </summary>
        public string? DenialReason { get; set; } = null;

        /// <summary>
        /// Why RBAC was skipped (administrator, IsAdmin, IsTenantAdmin), or null. Up to 1024 characters.
        /// </summary>
        public string? BypassReason { get; set; } = null;

        /// <summary>
        /// The permission the request needed as <c>resourceType:operationType</c> (for example <c>object:read</c>), or null. Up to 64 characters.
        /// </summary>
        public string? RequiredPermission { get; set; } = null;

        /// <summary>
        /// The resource type the request touched (for example <c>object</c>), or null. Up to 64 characters.
        /// </summary>
        public string? ResourceType { get; set; } = null;

        /// <summary>
        /// Response status code, or null.
        /// </summary>
        public int? StatusCode { get; set; } = null;

        /// <summary>
        /// Short description of the event or response, or null. Up to 256 characters.
        /// </summary>
        public string? StatusDescription { get; set; } = null;

        /// <summary>
        /// The source of the library a <c>FUNCTION LOAD</c> stored, when <c>scripting.auditFunctionSource</c> is on;
        /// otherwise null. Cut to <see cref="MaxDetailsLength"/> characters when stored.
        /// </summary>
        public string? Details { get; set; } = null;

        /// <summary>
        /// Always true for stored records; kept for the common record shape.
        /// </summary>
        public bool Active { get; set; } = true;

        /// <summary>
        /// When the event happened (UTC).
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Equal to <see cref="CreatedUtc"/>: records are never updated.
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;
    }
}
