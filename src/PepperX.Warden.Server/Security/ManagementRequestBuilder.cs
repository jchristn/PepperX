namespace PepperX.Warden.Server.Security
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Security;
    using WatsonWebserver.Core;

    /// <summary>
    /// Builds the authentication request and the request context for the management port (W4.1 builder). The
    /// management listener has no trusted proxies, so the peer address and the listener's own TLS setting count.
    /// </summary>
    public static class ManagementRequestBuilder
    {
        private const string _TenantRoutePrefix = "/v1.0/tenants/";

        /// <summary>
        /// Build the context.
        /// </summary>
        /// <param name="http">HTTP context.</param>
        /// <returns>The request context.</returns>
        public static RequestContext Context(HttpContextBase http)
        {
            ArgumentNullException.ThrowIfNull(http);
            RequestContext context = new RequestContext();
            context.Protocol = ProtocolEnum.Management;
            context.Method = http.Request.Method.ToString().ToUpperInvariant();
            context.RawUrl = http.Request.Url.RawWithQuery;
            context.SourceIp = http.Request.Source?.IpAddress;
            context.UserAgent = http.Request.Useragent;
            string? correlation = http.Request.RetrieveHeaderValue("x-correlation-id");
            context.CorrelationId = !String.IsNullOrWhiteSpace(correlation) && correlation.Length <= 128 ? correlation.Trim() : context.RequestId;
            return context;
        }

        /// <summary>
        /// Build the authentication request.
        /// </summary>
        /// <param name="http">HTTP context.</param>
        /// <param name="isTls">Whether the listener uses TLS.</param>
        /// <returns>The request.</returns>
        public static AuthenticationRequest Authentication(HttpContextBase http, bool isTls)
        {
            ArgumentNullException.ThrowIfNull(http);
            AuthenticationRequest request = new AuthenticationRequest();
            request.Protocol = ProtocolEnum.Management;
            request.Method = http.Request.Method.ToString().ToUpperInvariant();
            request.Path = http.Request.Url.RawWithoutQuery;
            request.Host = HostWithoutPort(http.Request.RetrieveHeaderValue("Host"));
            request.IsTls = isTls;
            request.SourceIp = http.Request.Source?.IpAddress;
            request.UserAgent = http.Request.Useragent;
            request.RouteTenantId = RouteTenant(request.Path);

            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            NameValueCollection h = http.Request.Headers;
            foreach (string? key in h.AllKeys)
            {
                if (key == null) continue;
                string? value = h[key];
                if (value != null) headers[key] = value;
            }

            request.Headers = headers;
            Dictionary<string, string> query = new Dictionary<string, string>(StringComparer.Ordinal);
            NameValueCollection? q = http.Request.Query?.Elements;
            if (q != null)
            {
                foreach (string? key in q.AllKeys)
                {
                    if (key == null) continue;
                    query[key] = q[key] ?? String.Empty;
                }
            }

            request.Query = query;
            return request;
        }

        /// <summary>
        /// The tenant named by a <c>/v1.0/tenants/{tenantGuid}/...</c> path, or null.
        /// </summary>
        /// <param name="path">Path.</param>
        /// <returns>Tenant ID, or null.</returns>
        public static string? RouteTenant(string? path)
        {
            if (path == null || !path.StartsWith(_TenantRoutePrefix, StringComparison.OrdinalIgnoreCase)) return null;
            string rest = path.Substring(_TenantRoutePrefix.Length);
            int slash = rest.IndexOf('/');
            string id = slash < 0 ? rest : rest.Substring(0, slash);
            id = Uri.UnescapeDataString(id);
            return id.Length == 0 ? null : id;
        }

        private static string? HostWithoutPort(string? host)
        {
            if (String.IsNullOrWhiteSpace(host)) return null;
            host = host.Trim();
            if (host.StartsWith("[", StringComparison.Ordinal))
            {
                int end = host.IndexOf(']');
                return end > 0 ? host.Substring(1, end - 1) : host;
            }

            int colon = host.IndexOf(':');
            return colon < 0 ? host : host.Substring(0, colon);
        }
    }
}
