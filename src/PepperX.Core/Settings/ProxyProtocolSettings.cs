namespace PepperX.Core.Settings
{
    using System;
    using System.Collections.Generic;
    using System.Net;

    /// <summary>
    /// PROXY protocol v2 on a TCP listener (RESP, MCP over TCP). Behind a TCP load balancer such as Switchboard, every
    /// connection comes from the load balancer; with this on, a connection from a trusted load balancer may start with
    /// a PROXY protocol v2 header carrying the client's real address, which <c>CLIENT LIST</c>, analytics, logs, and
    /// per-client limits then use. Off by default. Connections from other addresses are never inspected, so a client
    /// cannot claim another address.
    /// </summary>
    public class ProxyProtocolSettings
    {
        #region Public-Members

        /// <summary>
        /// Whether a PROXY protocol v2 header is accepted from <see cref="TrustedProxies"/>. Default false.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Addresses (<c>10.0.0.5</c>) or CIDR ranges (<c>172.16.0.0/12</c>, <c>fd00::/8</c>) of the load balancers
        /// whose header is honoured. Empty (the default) trusts no one. A trusted peer may still connect without a
        /// header; its own address is used.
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

        /// <summary>
        /// Milliseconds allowed for a header to finish once its first bytes arrive; a connection that does not finish
        /// in time is closed. Clamped to the range 100 to 60,000. Default 5000.
        /// </summary>
        public int HeaderTimeoutMs
        {
            get
            {
                return _HeaderTimeoutMs;
            }
            set
            {
                _HeaderTimeoutMs = Math.Clamp(value, 100, 60000);
            }
        }

        #endregion

        #region Private-Members

        private List<string> _TrustedProxies = new List<string>();
        private int _HeaderTimeoutMs = 5000;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate PROXY protocol settings.
        /// </summary>
        public ProxyProtocolSettings()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Report a trusted proxy entry that is not an address or CIDR range, and an enabled block that trusts no one.
        /// </summary>
        /// <param name="field">Field name for the message, for example <c>Resp.ProxyProtocol</c>.</param>
        /// <param name="error">Reason when the result is false.</param>
        /// <returns>True when valid.</returns>
        public bool Validate(string field, out string? error)
        {
            foreach (string entry in _TrustedProxies)
            {
                if (!IsValidEntry(entry))
                {
                    error = field + ".TrustedProxies: '" + entry + "' is not an IP address or CIDR range.";
                    return false;
                }
            }

            if (Enabled && _TrustedProxies.Count == 0)
            {
                error = field + ".TrustedProxies: list the load balancer addresses when PROXY protocol is enabled.";
                return false;
            }

            error = null;
            return true;
        }

        #endregion

        #region Private-Methods

        private static bool IsValidEntry(string? entry)
        {
            if (String.IsNullOrWhiteSpace(entry)) return false;
            string text = entry.Trim();
            int slash = text.IndexOf('/');
            string address = slash >= 0 ? text.Substring(0, slash) : text;
            IPAddress? parsed;
            if (!IPAddress.TryParse(address, out parsed)) return false;
            if (slash < 0) return true;
            int prefix;
            if (!Int32.TryParse(text.Substring(slash + 1), out prefix)) return false;
            int bits = parsed.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && !parsed.IsIPv4MappedToIPv6 ? 128 : 32;
            return prefix >= 0 && prefix <= bits;
        }

        #endregion
    }
}
