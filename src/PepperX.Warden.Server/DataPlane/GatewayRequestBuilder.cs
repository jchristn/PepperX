namespace PepperX.Warden.Server.DataPlane
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Security.Cryptography;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Security;
    using Switchboard.Core;

    /// <summary>
    /// Builds the authentication request and the request context from a Switchboard decision context (the data plane's
    /// W4.1 builder). Switchboard has already resolved the client address, scheme, and host through trusted proxies.
    /// </summary>
    public static class GatewayRequestBuilder
    {
        /// <summary>
        /// Build the request context.
        /// </summary>
        /// <param name="gateway">Decision context.</param>
        /// <param name="protocol">Surface.</param>
        /// <returns>The context.</returns>
        public static RequestContext Context(GatewayDecisionContext gateway, ProtocolEnum protocol)
        {
            ArgumentNullException.ThrowIfNull(gateway);
            RequestContext context = new RequestContext();
            if (!String.IsNullOrEmpty(gateway.RequestId)) context.RequestId = gateway.RequestId;
            context.TraceId = gateway.TraceId;
            context.Protocol = protocol;
            context.Method = gateway.Method.ToUpperInvariant();
            context.RawUrl = String.IsNullOrEmpty(gateway.QueryString) ? gateway.Path : gateway.Path + "?" + gateway.QueryString.TrimStart('?');
            context.SourceIp = gateway.ClientIp;
            context.UserAgent = gateway.Headers.Get("User-Agent");
            string? correlation = gateway.Headers.Get("x-correlation-id");
            context.CorrelationId = !String.IsNullOrWhiteSpace(correlation) && correlation.Length <= 128 ? correlation.Trim() : context.RequestId;
            return context;
        }

        /// <summary>
        /// Build the authentication request.
        /// </summary>
        /// <param name="gateway">Decision context.</param>
        /// <param name="protocol">Surface.</param>
        /// <returns>The request.</returns>
        public static AuthenticationRequest Authentication(GatewayDecisionContext gateway, ProtocolEnum protocol)
        {
            ArgumentNullException.ThrowIfNull(gateway);
            AuthenticationRequest request = new AuthenticationRequest();
            request.Protocol = protocol;
            request.Method = gateway.Method.ToUpperInvariant();
            request.Path = gateway.Path;
            request.Host = HostWithoutPort(gateway.Host);
            request.IsTls = String.Equals(gateway.Scheme, "https", StringComparison.OrdinalIgnoreCase);
            request.SourceIp = gateway.ClientIp;
            request.UserAgent = gateway.Headers.Get("User-Agent");
            request.Headers = ToDictionary(gateway.Headers, StringComparer.OrdinalIgnoreCase);
            request.Query = ToDictionary(gateway.Query, StringComparer.Ordinal);
            if (gateway.BodyState == GatewayBodyStateEnum.Buffered) request.BodySha256 = Convert.ToHexString(SHA256.HashData(gateway.Body.Span)).ToLowerInvariant();
            return request;
        }

        private static Dictionary<string, string> ToDictionary(NameValueCollection values, StringComparer comparer)
        {
            Dictionary<string, string> result = new Dictionary<string, string>(comparer);
            foreach (string? key in values.AllKeys)
            {
                if (key == null) continue;
                string? value = values[key];
                if (value != null) result[key] = value;
            }

            return result;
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
