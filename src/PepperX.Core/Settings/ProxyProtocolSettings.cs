namespace PepperX.Core.Settings
{
    using System;
    using System.Collections.Generic;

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
        /// Smallest <see cref="HeaderTimeoutMs"/>.
        /// </summary>
        public const int MinHeaderTimeoutMs = 100;

        /// <summary>
        /// Largest <see cref="HeaderTimeoutMs"/>.
        /// </summary>
        public const int MaxHeaderTimeoutMs = 60000;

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
                _HeaderTimeoutMs = Math.Clamp(value, MinHeaderTimeoutMs, MaxHeaderTimeoutMs);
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
            if (!TrustedProxyEntries.Validate(field + ".TrustedProxies", _TrustedProxies, out error)) return false;

            if (Enabled && _TrustedProxies.Count == 0)
            {
                error = field + ".TrustedProxies: list the load balancer addresses when PROXY protocol is enabled.";
                return false;
            }

            error = null;
            return true;
        }

        #endregion
    }
}
