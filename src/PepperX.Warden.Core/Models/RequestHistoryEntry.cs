namespace PepperX.Warden.Core.Models
{
    using System;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Helpers;

    /// <summary>
    /// One captured request (<c>requesthistory</c>, headers in <c>requesthistoryheaders</c>;
    /// <c>BACKEND_ARCHITECTURE.md</c>, RequestHistoryEntry Model). For a RESP or MCP over TCP connection, one entry
    /// covers the whole connection: <see cref="Method"/> is <c>SESSION</c>, the byte counts are client-side, and
    /// <see cref="SessionCommands"/> and <see cref="SessionDenials"/> are set.
    /// </summary>
    public class RequestHistoryEntry
    {
        /// <summary>
        /// Method value used for a TCP connection's entry.
        /// </summary>
        public const string SessionMethod = "SESSION";

        /// <summary>
        /// Status of an accepted WebSocket upgrade (101 Switching Protocols). Such an entry is written when the
        /// connection closes, so its duration is the connection's lifetime.
        /// </summary>
        public const int SwitchingProtocolsStatus = 101;

        /// <summary>
        /// Identifier, a 24-character PrettyId with the <c>req_</c> prefix. Generated on construction.
        /// </summary>
        /// <exception cref="ArgumentNullException">The value is null or empty.</exception>
        public string Id
        {
            get
            {
                return _Id;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(Id));
                _Id = value;
            }
        }

        /// <summary>
        /// Tenant ID, or null for unauthenticated requests and platform administrators.
        /// </summary>
        public string? TenantId { get; set; } = null;

        /// <summary>
        /// User ID (the user, or a credential's owner), or null.
        /// </summary>
        public string? UserId { get; set; } = null;

        /// <summary>
        /// Principal display name (email or access key), or null. Up to 256 characters.
        /// </summary>
        public string? PrincipalName { get; set; } = null;

        /// <summary>
        /// Surface the request arrived on.
        /// </summary>
        public ProtocolEnum Protocol { get; set; } = ProtocolEnum.Management;

        /// <summary>
        /// HTTP method, or <see cref="SessionMethod"/> for a TCP connection. Up to 16 characters.
        /// </summary>
        public string Method { get; set; } = String.Empty;

        /// <summary>
        /// Path as the client sent it (the frontend path), without the query string. Up to 2048 characters.
        /// </summary>
        public string Path { get; set; } = String.Empty;

        /// <summary>
        /// Path and query string, with sensitive query values redacted.
        /// </summary>
        public string Url { get; set; } = String.Empty;

        /// <summary>
        /// Response status code; 499 when the client went away first.
        /// </summary>
        public int StatusCode { get; set; } = 0;

        /// <summary>
        /// Duration in milliseconds: the request's latency, or, for a connection entry (see <see cref="IsConnection"/>),
        /// how long the connection was open.
        /// </summary>
        public double DurationMs { get; set; } = 0;

        /// <summary>
        /// Client address, or null. Up to 64 characters.
        /// </summary>
        public string? SourceIp { get; set; } = null;

        /// <summary>
        /// Request headers, with secrets redacted. Never null. Empty in enumeration results.
        /// </summary>
        public Dictionary<string, string> RequestHeaders
        {
            get
            {
                return _RequestHeaders;
            }
            set
            {
                _RequestHeaders = value ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
        }

        /// <summary>
        /// Request body, possibly truncated, or null when not captured. Null in enumeration results.
        /// </summary>
        public string? RequestBody { get; set; } = null;

        /// <summary>
        /// Original request body length in bytes (for a TCP connection, bytes from the client).
        /// </summary>
        public long RequestBodyBytes { get; set; } = 0;

        /// <summary>
        /// Whether the captured request body was truncated.
        /// </summary>
        public bool RequestBodyTruncated { get; set; } = false;

        /// <summary>
        /// Response headers, with secrets redacted. Never null. Empty in enumeration results.
        /// </summary>
        public Dictionary<string, string> ResponseHeaders
        {
            get
            {
                return _ResponseHeaders;
            }
            set
            {
                _ResponseHeaders = value ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
        }

        /// <summary>
        /// Response body, possibly truncated, or null when not captured. Null in enumeration results.
        /// </summary>
        public string? ResponseBody { get; set; } = null;

        /// <summary>
        /// Original response body length in bytes (for a TCP connection, bytes to the client).
        /// </summary>
        public long ResponseBodyBytes { get; set; } = 0;

        /// <summary>
        /// Whether the captured response body was truncated.
        /// </summary>
        public bool ResponseBodyTruncated { get; set; } = false;

        /// <summary>
        /// Commands a TCP connection carried, or null for HTTP requests. Null in enumeration results.
        /// </summary>
        public long? SessionCommands { get; set; } = null;

        /// <summary>
        /// Commands a TCP connection had denied, or null for HTTP requests. Null in enumeration results.
        /// </summary>
        public long? SessionDenials { get; set; } = null;

        /// <summary>
        /// When the request arrived (UTC).
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// When the response completed (UTC), or null.
        /// </summary>
        public DateTime? CompletedUtc { get; set; } = null;

        /// <summary>
        /// Whether an entry records a whole connection rather than one request: a RESP or MCP over TCP connection
        /// (<see cref="SessionMethod"/>) or an accepted WebSocket upgrade (<see cref="SwitchingProtocolsStatus"/>). Its
        /// duration is how long the connection was open, so latency aggregates leave it out.
        /// </summary>
        /// <param name="method">Method.</param>
        /// <param name="statusCode">Status code.</param>
        /// <returns>True for a connection entry.</returns>
        public static bool IsConnection(string? method, int statusCode)
        {
            return String.Equals(method, SessionMethod, StringComparison.Ordinal) || statusCode == SwitchingProtocolsStatus;
        }

        private string _Id = IdGenerator.RequestHistoryId();
        private Dictionary<string, string> _RequestHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, string> _ResponseHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }
}
