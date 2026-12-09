namespace PepperX.Server.Api
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Net;
    using WatsonWebserver.Core;

    /// <summary>
    /// Resolves the client address of an HTTP request (REST, S3, WebSocket upgrade, MCP over HTTP) behind trusted
    /// reverse proxies. When the request's peer address is in the trusted list, <c>X-Forwarded-For</c> is read from
    /// right to left and the first entry that is not itself a trusted proxy is the client; if every entry is trusted,
    /// the left-most is the client. Reading stops at an entry that is not an IP address, keeping the last good one. A
    /// request from any other peer, or with no usable header, keeps its peer address, so a client cannot claim another
    /// address. With no trusted proxies (the default) the header is never read.
    /// <para>
    /// Address and CIDR matching is RedisRespServer's (<see cref="RedisResp.ProxyProtocolSettings.IsTrusted"/>), the
    /// same matcher the RESP listener applies to PROXY protocol peers; entries are validated at startup by
    /// <see cref="PepperX.Core.Settings.TrustedProxyEntries"/>. Immutable after construction and thread safe.
    /// </para>
    /// </summary>
    public sealed class ForwardedClientResolver
    {
        #region Public-Members

        /// <summary>
        /// A resolver that trusts no one: every request keeps its peer address. Never null.
        /// </summary>
        public static ForwardedClientResolver None
        {
            get
            {
                return _None;
            }
        }

        /// <summary>
        /// True when at least one trusted proxy is configured; false means the header is never read.
        /// </summary>
        public bool Enabled
        {
            get
            {
                return _Enabled;
            }
        }

        #endregion

        #region Private-Members

        private static readonly ForwardedClientResolver _None = new ForwardedClientResolver(null);
        private static readonly char[] _Separators = new char[] { ',' };
        private static readonly string _HeaderName = "X-Forwarded-For";

        private readonly RedisResp.ProxyProtocolSettings _Trusted;
        private readonly bool _Enabled;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a resolver.
        /// </summary>
        /// <param name="trustedProxies">Addresses or CIDR ranges of the trusted proxies; null or empty trusts no one.
        /// The list is copied, so later changes to it have no effect.</param>
        public ForwardedClientResolver(IEnumerable<string>? trustedProxies)
        {
            List<string> entries = new List<string>();
            if (trustedProxies != null)
            {
                foreach (string entry in trustedProxies)
                {
                    if (!String.IsNullOrWhiteSpace(entry)) entries.Add(entry.Trim());
                }
            }

            _Trusted = new RedisResp.ProxyProtocolSettings { TrustedProxies = entries };
            _Enabled = entries.Count > 0;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Test whether an address is one of the trusted proxies.
        /// </summary>
        /// <param name="address">The address; null is never trusted.</param>
        /// <returns>True when trusted.</returns>
        public bool IsTrusted(IPAddress? address)
        {
            if (!_Enabled || address == null) return false;
            return _Trusted.IsTrusted(address);
        }

        /// <summary>
        /// Resolve the client address from a peer address and an <c>X-Forwarded-For</c> value.
        /// </summary>
        /// <param name="peerAddress">The socket peer address (no port), or null.</param>
        /// <param name="forwardedFor">The header value (several header lines joined with commas), or null.</param>
        /// <param name="client">The forwarded client address when the result is true, otherwise null.</param>
        /// <returns>True when the peer is trusted and the header named a client; false to keep the peer address.</returns>
        public bool TryResolve(string? peerAddress, string? forwardedFor, out string? client)
        {
            client = null;
            if (!_Enabled || String.IsNullOrWhiteSpace(forwardedFor) || String.IsNullOrWhiteSpace(peerAddress)) return false;

            IPAddress? peer = ParseAddress(peerAddress);
            if (peer == null || !_Trusted.IsTrusted(peer)) return false;

            string[] hops = forwardedFor.Split(_Separators, StringSplitOptions.TrimEntries);
            IPAddress? found = null;
            for (int i = hops.Length - 1; i >= 0; i--)
            {
                IPAddress? hop = ParseAddress(hops[i]);
                if (hop == null) break;
                found = hop;
                if (!_Trusted.IsTrusted(hop)) break;
            }

            if (found == null) return false;
            client = found.ToString();
            return true;
        }

        /// <summary>
        /// Resolve the client address, falling back to the peer address.
        /// </summary>
        /// <param name="peerAddress">The socket peer address (no port), or null.</param>
        /// <param name="forwardedFor">The header value, or null.</param>
        /// <returns>The forwarded client address from a trusted peer, otherwise <paramref name="peerAddress"/>.</returns>
        public string? Resolve(string? peerAddress, string? forwardedFor)
        {
            string? client;
            return TryResolve(peerAddress, forwardedFor, out client) ? client : peerAddress;
        }

        /// <summary>
        /// Resolve the client address of a Watson request (the REST and S3 listeners).
        /// </summary>
        /// <param name="context">The request context; null yields null.</param>
        /// <returns>The forwarded client address from a trusted peer, otherwise the peer address, or null.</returns>
        public string? Resolve(HttpContextBase? context)
        {
            if (context == null || context.Request == null) return null;
            string? peer = context.Request.Source?.IpAddress;
            if (!_Enabled) return peer;
            return Resolve(peer, HeaderValue(context.Request.Headers));
        }

        /// <summary>
        /// Resolve the client address of an <see cref="HttpListenerRequest"/> (the WebSocket and MCP over HTTP
        /// listeners).
        /// </summary>
        /// <param name="request">The request; null yields null.</param>
        /// <returns>The forwarded client address from a trusted peer, otherwise the peer address, or null.</returns>
        public string? Resolve(HttpListenerRequest? request)
        {
            if (request == null) return null;
            string? peer = request.RemoteEndPoint?.Address?.ToString();
            if (!_Enabled) return peer;
            return Resolve(peer, HeaderValue(request.Headers));
        }

        /// <summary>
        /// Return the <c>X-Forwarded-For</c> value of a request.
        /// </summary>
        /// <param name="headers">Request headers, or null.</param>
        /// <returns>The value, with several header lines joined by commas, or null.</returns>
        public static string? HeaderValue(NameValueCollection? headers)
        {
            if (headers == null) return null;
            return headers.Get(_HeaderName);
        }

        #endregion

        #region Private-Methods

        private static IPAddress? ParseAddress(string? text)
        {
            if (String.IsNullOrWhiteSpace(text)) return null;
            string trimmed = text.Trim();
            IPAddress? address;
            if (!IPAddress.TryParse(trimmed, out address))
            {
                // An entry may carry a port: 203.0.113.7:4567 or [2001:db8::7]:4567.
                IPEndPoint? endPoint;
                if (!IPEndPoint.TryParse(trimmed, out endPoint)) return null;
                address = endPoint.Address;
            }

            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            return address;
        }

        #endregion
    }
}
