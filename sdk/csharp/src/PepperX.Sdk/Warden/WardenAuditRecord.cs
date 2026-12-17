namespace PepperX.Sdk.Warden
{
    using System;

    /// <summary>
    /// An audit record.
    /// </summary>
    public class WardenAuditRecord
    {
        #region Public-Members

        /// <summary>
        /// Record ID.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// Event type.
        /// </summary>
        public WardenAuditEventTypeEnum? EventType { get; set; } = null;

        /// <summary>
        /// Request ID.
        /// </summary>
        public string? RequestId { get; set; } = null;

        /// <summary>
        /// Correlation ID.
        /// </summary>
        public string? CorrelationId { get; set; } = null;

        /// <summary>
        /// Trace ID.
        /// </summary>
        public string? TraceId { get; set; } = null;

        /// <summary>
        /// Protocol.
        /// </summary>
        public WardenProtocolEnum? Protocol { get; set; } = null;

        /// <summary>
        /// Authentication scheme.
        /// </summary>
        public WardenAuthSchemeEnum? AuthScheme { get; set; } = null;

        /// <summary>
        /// Principal type.
        /// </summary>
        public WardenPrincipalTypeEnum? PrincipalType { get; set; } = null;

        /// <summary>
        /// Principal ID.
        /// </summary>
        public string? PrincipalId { get; set; } = null;

        /// <summary>
        /// Session ID.
        /// </summary>
        public string? SessionId { get; set; } = null;

        /// <summary>
        /// Tenant ID.
        /// </summary>
        public string? TenantId { get; set; } = null;

        /// <summary>
        /// Resource ID for a resource-scoped grant.
        /// </summary>
        public string? ResourceId { get; set; } = null;

        /// <summary>
        /// User ID.
        /// </summary>
        public string? UserId { get; set; } = null;

        /// <summary>
        /// Credential ID.
        /// </summary>
        public string? CredentialId { get; set; } = null;

        /// <summary>
        /// Classified request type.
        /// </summary>
        public string? RequestType { get; set; } = null;

        /// <summary>
        /// HTTP method.
        /// </summary>
        public string? HttpMethod { get; set; } = null;

        /// <summary>
        /// URL path.
        /// </summary>
        public string? UrlPath { get; set; } = null;

        /// <summary>
        /// Source address.
        /// </summary>
        public string? SourceIp { get; set; } = null;

        /// <summary>
        /// Authentication outcome.
        /// </summary>
        public WardenAuthenticationResultEnum? AuthenticationResult { get; set; } = null;

        /// <summary>
        /// Authorization outcome.
        /// </summary>
        public WardenAuthorizationResultEnum? AuthorizationResult { get; set; } = null;

        /// <summary>
        /// Why the request was denied.
        /// </summary>
        public string? DenialReason { get; set; } = null;

        /// <summary>
        /// Why authorization was bypassed.
        /// </summary>
        public string? BypassReason { get; set; } = null;

        /// <summary>
        /// The permission the request needed.
        /// </summary>
        public string? RequiredPermission { get; set; } = null;

        /// <summary>
        /// Resource type (camelCase on the wire, read in any case), or null when absent or unknown.
        /// </summary>
        public WardenResourceTypeEnum? ResourceType { get; set; } = null;

        /// <summary>
        /// HTTP status code.
        /// </summary>
        public int StatusCode { get; set; } = 0;

        /// <summary>
        /// Status description.
        /// </summary>
        public string? StatusDescription { get; set; } = null;

        /// <summary>
        /// More about the event, or null. Holds the source of a loaded function library when Warden is set to keep it.
        /// </summary>
        public string? Details { get; set; } = null;

        /// <summary>
        /// Whether the record is active.
        /// </summary>
        public bool Active { get; set; } = false;

        /// <summary>
        /// Creation time, UTC.
        /// </summary>
        public DateTime? CreatedUtc { get; set; } = null;

        /// <summary>
        /// Last update time, UTC.
        /// </summary>
        public DateTime? LastUpdateUtc { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenAuditRecord()
        {
        }

        #endregion
    }
}
