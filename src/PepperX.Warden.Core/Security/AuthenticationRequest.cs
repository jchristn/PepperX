namespace PepperX.Warden.Core.Security
{
    using System;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// The parts of a request that authentication reads, independent of the protocol that carried it. Each surface's
    /// builder fills one from its own request type.
    /// </summary>
    public class AuthenticationRequest
    {
        /// <summary>
        /// Headers, case-insensitive. Never null.
        /// </summary>
        public Dictionary<string, string> Headers
        {
            get
            {
                return _Headers;
            }
            set
            {
                _Headers = value == null ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) : new Dictionary<string, string>(value, StringComparer.OrdinalIgnoreCase);
            }
        }

        /// <summary>
        /// Surface. Administrator API keys are accepted only on <see cref="ProtocolEnum.Management"/>.
        /// </summary>
        public ProtocolEnum Protocol { get; set; } = ProtocolEnum.Management;

        /// <summary>
        /// HTTP method, uppercase.
        /// </summary>
        public string Method { get; set; } = "GET";

        /// <summary>
        /// Path without the query string, as sent (not decoded).
        /// </summary>
        public string Path { get; set; } = "/";

        /// <summary>
        /// Query parameters, decoded. Never null.
        /// </summary>
        public Dictionary<string, string> Query
        {
            get
            {
                return _Query;
            }
            set
            {
                _Query = value ?? new Dictionary<string, string>(StringComparer.Ordinal);
            }
        }

        /// <summary>
        /// Host without port, as the client sent it.
        /// </summary>
        public string? Host { get; set; } = null;

        /// <summary>
        /// Whether the client connection used TLS, directly or at a trusted edge (W4.11).
        /// </summary>
        public bool IsTls { get; set; } = false;

        /// <summary>
        /// Client address.
        /// </summary>
        public string? SourceIp { get; set; } = null;

        /// <summary>
        /// User agent.
        /// </summary>
        public string? UserAgent { get; set; } = null;

        /// <summary>
        /// Tenant named by the route (<c>/v1.0/tenants/{tenantGuid}/...</c>), or null.
        /// </summary>
        public string? RouteTenantId { get; set; } = null;

        /// <summary>
        /// Whether this is <c>POST /v1.0/token</c>, the only route that accepts <c>x-email</c> and <c>x-password</c>.
        /// </summary>
        public bool IsTokenIssue { get; set; } = false;

        /// <summary>
        /// The request type when the surface knows it before authentication, for the record of a throttled caller, or null.
        /// </summary>
        public string? RequestType { get; set; } = null;

        /// <summary>
        /// Lowercase hex SHA-256 of the body when Warden buffered it, or null when the body streams (signed requests then
        /// must use <c>UNSIGNED-PAYLOAD</c> or have their hash trusted as declared).
        /// </summary>
        public string? BodySha256 { get; set; } = null;

        /// <summary>
        /// Read a header, or null.
        /// </summary>
        /// <param name="name">Header name.</param>
        /// <returns>Trimmed value, or null when absent or empty.</returns>
        public string? Header(string name)
        {
            string? value;
            if (!_Headers.TryGetValue(name, out value) || value == null) return null;
            value = value.Trim();
            return value.Length == 0 ? null : value;
        }

        private Dictionary<string, string> _Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, string> _Query = new Dictionary<string, string>(StringComparer.Ordinal);
    }
}
