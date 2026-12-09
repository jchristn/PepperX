namespace PepperX.Core.Settings
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// MCP listener configuration. MCP is served over Streamable HTTP and TCP JSON-RPC.
    /// </summary>
    public class McpSettings
    {
        #region Public-Members

        /// <summary>
        /// Whether the MCP listeners are enabled. Default true.
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// Host name the Streamable HTTP listener binds. Clients must address the server by this name, so it
        /// must match how callers reach the node. Default "localhost".
        /// </summary>
        public string Hostname
        {
            get
            {
                return _Hostname;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(Hostname));
                _Hostname = value;
            }
        }

        /// <summary>
        /// Streamable HTTP listen port. Clamped to the range 1 to 65535. Default 8003.
        /// </summary>
        public int HttpPort
        {
            get
            {
                return _HttpPort;
            }
            set
            {
                _HttpPort = Math.Clamp(value, 1, 65535);
            }
        }

        /// <summary>
        /// TCP JSON-RPC listen port. Clamped to the range 1 to 65535. Default 8004.
        /// </summary>
        public int TcpPort
        {
            get
            {
                return _TcpPort;
            }
            set
            {
                _TcpPort = Math.Clamp(value, 1, 65535);
            }
        }

        /// <summary>
        /// Maximum inline payload size in bytes returned by object-read tools before the caller is directed to
        /// the REST surface. Clamped to the range 1 KiB to 64 MiB. Default 8 MiB.
        /// </summary>
        public int MaxInlineBytes
        {
            get
            {
                return _MaxInlineBytes;
            }
            set
            {
                _MaxInlineBytes = Math.Clamp(value, 1024, 67108864);
            }
        }

        /// <summary>
        /// PROXY protocol v2 on the MCP over TCP (TcpPort) listener, for clients behind a TCP load balancer. Off by default.
        /// </summary>
        public ProxyProtocolSettings ProxyProtocol
        {
            get
            {
                return _ProxyProtocol;
            }
            set
            {
                _ProxyProtocol = value ?? new ProxyProtocolSettings();
            }
        }

        /// <summary>
        /// Addresses (<c>10.0.0.5</c>) or CIDR ranges (<c>172.16.0.0/12</c>, <c>fd00::/8</c>) of the reverse proxies
        /// or load balancers in front of the MCP over HTTP (HttpPort) listener; the MCP over TCP listener uses
        /// <see cref="ProxyProtocol"/> instead. A request whose peer address is in this list may
        /// carry the client's address in <c>X-Forwarded-For</c>: the right-most entry that is not itself a trusted
        /// proxy becomes the client address recorded in analytics. The header is ignored on a request from any other peer, so a
        /// client cannot claim another address. Empty (the default) trusts no one: the peer address is used and
        /// <c>X-Forwarded-For</c> is ignored, as before. Never null.
        /// </summary>
        public List<string> HttpTrustedProxies
        {
            get
            {
                return _HttpTrustedProxies;
            }
            set
            {
                _HttpTrustedProxies = value ?? new List<string>();
            }
        }

        /// <summary>
        /// Report invalid values, naming the field.
        /// </summary>
        /// <param name="error">Reason when the result is false.</param>
        /// <returns>True when valid.</returns>
        public bool Validate(out string? error)
        {
            if (!_ProxyProtocol.Validate("Mcp.ProxyProtocol", out error)) return false;
            return TrustedProxyEntries.Validate("Mcp.HttpTrustedProxies", _HttpTrustedProxies, out error);
        }

        #endregion

        #region Private-Members

        private string _Hostname = "localhost";
        private int _HttpPort = 8003;
        private int _TcpPort = 8004;
        private int _MaxInlineBytes = 8388608;
        private ProxyProtocolSettings _ProxyProtocol = new ProxyProtocolSettings();
        private List<string> _HttpTrustedProxies = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate MCP settings.
        /// </summary>
        public McpSettings()
        {
        }

        #endregion
    }
}
