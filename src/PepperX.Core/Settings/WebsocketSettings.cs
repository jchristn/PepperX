namespace PepperX.Core.Settings
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// WebSockets listener configuration.
    /// </summary>
    public class WebsocketSettings
    {
        #region Public-Members

        /// <summary>
        /// Whether the WebSockets listener is enabled. Default true.
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// Bind host name. Default "*" (all interfaces).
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
        /// Listen port. Clamped to the range 1 to 65535. Default 8002.
        /// </summary>
        public int Port
        {
            get
            {
                return _Port;
            }
            set
            {
                _Port = Math.Clamp(value, 1, 65535);
            }
        }

        /// <summary>
        /// Maximum WebSocket message size in bytes. Clamped to the range 1 KiB to 1 GiB. Default 128 MiB.
        /// </summary>
        public long MaxMessageBytes
        {
            get
            {
                return _MaxMessageBytes;
            }
            set
            {
                _MaxMessageBytes = Math.Clamp(value, 1024L, 1073741824L);
            }
        }

        /// <summary>
        /// Most requests of one connection that the node works on at once, until their responses are sent. After that the node does
        /// not read from the connection until one is finished. Clamped to the range 1 to 10,000. Default 32.
        /// </summary>
        public int MaxConcurrentRequests
        {
            get
            {
                return _MaxConcurrentRequests;
            }
            set
            {
                _MaxConcurrentRequests = Math.Clamp(value, 1, 10000);
            }
        }

        /// <summary>
        /// Keep-alive ping interval in seconds. Clamped to the range 5 to 300. Default 30.
        /// </summary>
        public int KeepAliveSeconds
        {
            get
            {
                return _KeepAliveSeconds;
            }
            set
            {
                _KeepAliveSeconds = Math.Clamp(value, 5, 300);
            }
        }

        /// <summary>
        /// Addresses (<c>10.0.0.5</c>) or CIDR ranges (<c>172.16.0.0/12</c>, <c>fd00::/8</c>) of the reverse proxies
        /// or load balancers in front of the WebSocket listener. A request whose peer address is in this list may
        /// carry the client's address in <c>X-Forwarded-For</c>: the right-most entry that is not itself a trusted
        /// proxy becomes the client address recorded in analytics. The header is ignored on a request from any other peer, so a
        /// client cannot claim another address. Empty (the default) trusts no one: the peer address is used and
        /// <c>X-Forwarded-For</c> is ignored, as before. Never null.
        /// </summary>
        public List<string> TrustedProxies
        {
            get
            {
                return _TrustedProxies;
            }
            set
            {
                _TrustedProxies = value ?? new List<string>();
            }
        }

        #endregion

        #region Private-Members

        private string _Hostname = "*";
        private int _Port = 8002;
        private long _MaxMessageBytes = 134217728L;
        private int _MaxConcurrentRequests = 32;
        private int _KeepAliveSeconds = 30;
        private List<string> _TrustedProxies = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate WebSockets settings.
        /// </summary>
        public WebsocketSettings()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Report invalid values, naming the field: a <c>Websocket.TrustedProxies</c> entry that is not an IP address or CIDR range.
        /// </summary>
        /// <param name="error">Reason when the result is false.</param>
        /// <returns>True when valid.</returns>
        public bool Validate(out string? error)
        {
            return TrustedProxyEntries.Validate("Websocket.TrustedProxies", _TrustedProxies, out error);
        }

        #endregion
    }
}
