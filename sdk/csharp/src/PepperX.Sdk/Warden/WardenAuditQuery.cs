namespace PepperX.Sdk.Warden
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Filters, paging, and ordering for audit records. Properties left null are not sent. The <c>GET</c> list accepts at
    /// most one event type and no <see cref="SessionId"/>, <see cref="Protocol"/>, or creation bounds; enumerate accepts
    /// all of them.
    /// </summary>
    public class WardenAuditQuery : WardenEnumerationQuery
    {
        #region Public-Members

        /// <summary>
        /// Tenant ID (system-wide audit only), or null.
        /// </summary>
        public string? TenantId { get; set; } = null;

        /// <summary>
        /// Event types, or null for all.
        /// </summary>
        public List<WardenAuditEventTypeEnum>? EventTypes { get; set; } = null;

        /// <summary>
        /// Principal ID, or null.
        /// </summary>
        public string? PrincipalId { get; set; } = null;

        /// <summary>
        /// User ID, or null.
        /// </summary>
        public string? UserId { get; set; } = null;

        /// <summary>
        /// Credential ID, or null.
        /// </summary>
        public string? CredentialId { get; set; } = null;

        /// <summary>
        /// Session ID, or null. Enumerate only.
        /// </summary>
        public string? SessionId { get; set; } = null;

        /// <summary>
        /// Resource ID, or null.
        /// </summary>
        public string? ResourceId { get; set; } = null;

        /// <summary>
        /// Request ID, or null.
        /// </summary>
        public string? RequestId { get; set; } = null;

        /// <summary>
        /// Correlation ID, or null.
        /// </summary>
        public string? CorrelationId { get; set; } = null;

        /// <summary>
        /// Protocol, or null. Enumerate only.
        /// </summary>
        public WardenProtocolEnum? Protocol { get; set; } = null;

        /// <summary>
        /// Range start (UTC, inclusive), or null.
        /// </summary>
        public DateTime? FromUtc { get; set; } = null;

        /// <summary>
        /// Range end (UTC, exclusive), or null.
        /// </summary>
        public DateTime? ToUtc { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenAuditQuery()
        {
        }

        #endregion
    }
}
