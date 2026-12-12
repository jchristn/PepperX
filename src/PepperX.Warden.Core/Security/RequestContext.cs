namespace PepperX.Warden.Core.Security
{
    using System;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// Everything Warden knows about one request (<c>AUTHENTICATION.md</c>, Request Context; W4.1). Created when the
    /// request arrives, filled by authentication then authorization, read by handlers, auditing, and request history.
    /// Every protocol's builder produces this same shape; a long-lived connection (RESP, WebSocket, MCP over TCP)
    /// builds one per command from the connection's authenticated state.
    /// </summary>
    public class RequestContext
    {
        /// <summary>
        /// Unique request ID.
        /// </summary>
        public string RequestId { get; set; } = Guid.NewGuid().ToString();

        /// <summary>
        /// Correlation ID from <c>x-correlation-id</c>, or the request ID when absent.
        /// </summary>
        public string CorrelationId { get; set; } = String.Empty;

        /// <summary>
        /// W3C trace ID, or null.
        /// </summary>
        public string? TraceId { get; set; } = null;

        /// <summary>
        /// Surface the request arrived on.
        /// </summary>
        public ProtocolEnum Protocol { get; set; } = ProtocolEnum.Rest;

        /// <summary>
        /// HTTP method, or the RESP or MCP command name.
        /// </summary>
        public string Method { get; set; } = String.Empty;

        /// <summary>
        /// Raw URL as received, or null for protocols without URLs.
        /// </summary>
        public string? RawUrl { get; set; } = null;

        /// <summary>
        /// Parsed URL. Never null.
        /// </summary>
        public UrlContext Url
        {
            get
            {
                return _Url;
            }
            set
            {
                _Url = value ?? new UrlContext();
            }
        }

        /// <summary>
        /// Client address (after trusted forwarding), or null.
        /// </summary>
        public string? SourceIp { get; set; } = null;

        /// <summary>
        /// User agent, or null.
        /// </summary>
        public string? UserAgent { get; set; } = null;

        /// <summary>
        /// Request type from the operation scope map (W5.6), such as <c>ObjectRead</c>, or null before classification.
        /// </summary>
        public string? RequestType { get; set; } = null;

        /// <summary>
        /// The resolved tenant (W4.9), or null before resolution or for platform-wide administrator routes.
        /// </summary>
        public string? TenantId { get; set; } = null;

        /// <summary>
        /// When the request arrived (UTC).
        /// </summary>
        public DateTime ReceivedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// When the response completed (UTC), or null.
        /// </summary>
        public DateTime? CompletedUtc { get; set; } = null;

        /// <summary>
        /// Authentication. Never null.
        /// </summary>
        public AuthenticationContext Authentication
        {
            get
            {
                return _Authentication;
            }
            set
            {
                _Authentication = value ?? new AuthenticationContext();
            }
        }

        /// <summary>
        /// Authorization. Never null.
        /// </summary>
        public AuthorizationContext Authorization
        {
            get
            {
                return _Authorization;
            }
            set
            {
                _Authorization = value ?? new AuthorizationContext();
            }
        }

        /// <summary>
        /// Whether authentication succeeded.
        /// </summary>
        public bool IsAuthenticated
        {
            get
            {
                return _Authentication.Result == AuthenticationResultEnum.Success;
            }
        }

        /// <summary>
        /// The user ID: the authenticated user, or the credential's owner. Null otherwise.
        /// </summary>
        public string? UserId
        {
            get
            {
                return _Authentication.User?.Id ?? _Authentication.Credential?.UserId;
            }
        }

        /// <summary>
        /// Whether the caller is a system administrator: an administrator principal, an administrator API key, or a user
        /// with <c>IsAdmin</c> (not through a credential, whose grants stay least-privilege).
        /// </summary>
        public bool IsAdmin
        {
            get
            {
                if (!IsAuthenticated) return false;
                if (_Authentication.PrincipalType == PrincipalTypeEnum.Administrator) return true;
                return _Authentication.PrincipalType == PrincipalTypeEnum.User && _Authentication.User != null && _Authentication.User.IsAdmin;
            }
        }

        /// <summary>
        /// Whether the caller is a user with <c>IsTenantAdmin</c> acting in its own tenant.
        /// </summary>
        public bool IsTenantAdmin
        {
            get
            {
                if (!IsAuthenticated || _Authentication.PrincipalType != PrincipalTypeEnum.User || _Authentication.User == null) return false;
                return _Authentication.User.IsTenantAdmin && String.Equals(_Authentication.User.TenantId, TenantId, StringComparison.Ordinal);
            }
        }

        /// <summary>
        /// The version IDs a permanent delete names (<c>ObjectVersion:Delete</c>: a delete with a version ID, or the
        /// versioned entries of an S3 <c>DeleteObjects</c> body), in request order. Audit records built from this context
        /// name them in their status description (<c>VersionDeleteAudit</c>). Empty for every other
        /// request. Never null. Not thread-safe.
        /// </summary>
        public List<string> VersionIds { get; } = new List<string>();

        private UrlContext _Url = new UrlContext();
        private AuthenticationContext _Authentication = new AuthenticationContext();
        private AuthorizationContext _Authorization = new AuthorizationContext();
    }
}
