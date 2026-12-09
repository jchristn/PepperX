namespace PepperX.Sdk.Warden
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One request history entry.
    /// </summary>
    public class WardenRequestHistoryEntry
    {
        #region Public-Members

        /// <summary>
        /// Entry ID.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// Tenant ID.
        /// </summary>
        public string? TenantId { get; set; } = null;

        /// <summary>
        /// User ID.
        /// </summary>
        public string? UserId { get; set; } = null;

        /// <summary>
        /// Credential ID.
        /// </summary>
        public string? CredentialId { get; set; } = null;

        /// <summary>
        /// Principal name, for example an email address.
        /// </summary>
        public string? PrincipalName { get; set; } = null;

        /// <summary>
        /// Protocol.
        /// </summary>
        public WardenProtocolEnum? Protocol { get; set; } = null;

        /// <summary>
        /// HTTP method or operation.
        /// </summary>
        public string? Method { get; set; } = null;

        /// <summary>
        /// Path.
        /// </summary>
        public string? Path { get; set; } = null;

        /// <summary>
        /// Path and query.
        /// </summary>
        public string? Url { get; set; } = null;

        /// <summary>
        /// Status code.
        /// </summary>
        public int StatusCode { get; set; } = 0;

        /// <summary>
        /// Duration in milliseconds.
        /// </summary>
        public double DurationMs { get; set; } = 0;

        /// <summary>
        /// Source address.
        /// </summary>
        public string? SourceIp { get; set; } = null;

        /// <summary>
        /// Request headers (secrets redacted); present on single reads.
        /// </summary>
        public Dictionary<string, string>? RequestHeaders { get; set; } = null;

        /// <summary>
        /// Request body, when captured.
        /// </summary>
        public string? RequestBody { get; set; } = null;

        /// <summary>
        /// Request body length.
        /// </summary>
        public long RequestBodyBytes { get; set; } = 0;

        /// <summary>
        /// Whether the captured request body was truncated.
        /// </summary>
        public bool RequestBodyTruncated { get; set; } = false;

        /// <summary>
        /// Response headers; present on single reads.
        /// </summary>
        public Dictionary<string, string>? ResponseHeaders { get; set; } = null;

        /// <summary>
        /// Response body, when captured.
        /// </summary>
        public string? ResponseBody { get; set; } = null;

        /// <summary>
        /// Response body length.
        /// </summary>
        public long ResponseBodyBytes { get; set; } = 0;

        /// <summary>
        /// Whether the captured response body was truncated.
        /// </summary>
        public bool ResponseBodyTruncated { get; set; } = false;

        /// <summary>
        /// Request start, UTC.
        /// </summary>
        public DateTime? CreatedUtc { get; set; } = null;

        /// <summary>
        /// Request completion, UTC.
        /// </summary>
        public DateTime? CompletedUtc { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenRequestHistoryEntry()
        {
        }

        #endregion
    }
}
