namespace PepperX.Warden.Server.Settings
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One listener: the management API or a data-plane surface.
    /// </summary>
    public class ListenerSettings
    {
        /// <summary>
        /// Whether the listener is started. Default true.
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// Address to bind. Default <c>127.0.0.1</c>; containers set <c>0.0.0.0</c>. Never null or empty.
        /// </summary>
        /// <exception cref="ArgumentNullException">The value is null or empty.</exception>
        public string Hostname
        {
            get
            {
                return _Hostname;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(Hostname));
                _Hostname = value.Trim();
            }
        }

        /// <summary>
        /// Port to bind. Minimum 1, maximum 65535.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 65535.</exception>
        public int Port
        {
            get
            {
                return _Port;
            }
            set
            {
                if (value < 1 || value > 65535) throw new ArgumentOutOfRangeException(nameof(Port), "Port must be between 1 and 65535.");
                _Port = value;
            }
        }

        /// <summary>
        /// Whether the listener uses TLS. Default false.
        /// </summary>
        public bool Ssl { get; set; } = false;

        /// <summary>
        /// Whether a client-facing TCP listener requires a PROXY protocol v2 header from a trusted peer (the edge).
        /// Applies to the RESP and MCP over TCP listeners only. Default false.
        /// </summary>
        public bool AcceptProxyProtocol { get; set; } = false;

        /// <summary>
        /// Addresses and CIDR ranges trusted to send <c>X-Forwarded-For</c> (HTTP listeners) or a PROXY v2 header
        /// (TCP listeners). Default empty: no peer is trusted. Never null.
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

        private string _Hostname = "127.0.0.1";
        private int _Port = 8000;
        private List<string> _TrustedProxies = new List<string>();

        /// <summary>
        /// Instantiate with defaults (127.0.0.1:8000).
        /// </summary>
        public ListenerSettings()
        {
        }

        /// <summary>
        /// Instantiate for a port.
        /// </summary>
        /// <param name="port">Port. Minimum 1, maximum 65535.</param>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="port"/> is out of range.</exception>
        public ListenerSettings(int port)
        {
            Port = port;
        }
    }
}
