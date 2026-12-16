namespace PepperX.Core.Settings
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Native REST listener configuration.
    /// </summary>
    public class RestSettings
    {
        #region Public-Members

        /// <summary>
        /// Whether the REST listener is enabled. Default true.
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
        /// Listen port. Clamped to the range 1 to 65535. Default 8000.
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
        /// Not supported: a node has no certificate settings, so true is refused at startup. Terminate TLS at a load
        /// balancer, a reverse proxy, or Warden. Default false.
        /// </summary>
        public bool Ssl { get; set; } = false;

        /// <summary>
        /// Maximum size in bytes of a metadata object echoed as a response header before it is offered via a
        /// separate metadata request instead. Clamped to the range 0 to 1 MiB. Default 16384.
        /// </summary>
        public int MetadataObjectHeaderLimitBytes
        {
            get
            {
                return _MetadataObjectHeaderLimitBytes;
            }
            set
            {
                _MetadataObjectHeaderLimitBytes = Math.Clamp(value, 0, 1048576);
            }
        }

        /// <summary>
        /// Addresses (<c>10.0.0.5</c>) or CIDR ranges (<c>172.16.0.0/12</c>, <c>fd00::/8</c>) of the reverse proxies
        /// or load balancers in front of the REST listener. A request whose peer address is in this list may
        /// carry the client's address in <c>X-Forwarded-For</c>: the right-most entry that is not itself a trusted
        /// proxy becomes the client address recorded in request history and analytics. The header is ignored on a request from any other peer, so a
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
        private int _Port = 8000;
        private int _MetadataObjectHeaderLimitBytes = 16384;
        private List<string> _TrustedProxies = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate REST settings.
        /// </summary>
        public RestSettings()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Report invalid values, naming the field: <c>Rest.Ssl</c> true, which a node does not support, or a <c>Rest.TrustedProxies</c> entry that is not an IP address or CIDR range.
        /// </summary>
        /// <param name="error">Reason when the result is false.</param>
        /// <returns>True when valid.</returns>
        public bool Validate(out string? error)
        {
            if (Enabled && Ssl)
            {
                error = SslUnsupported("Rest.Ssl");
                return false;
            }

            return TrustedProxyEntries.Validate("Rest.TrustedProxies", _TrustedProxies, out error);
        }

        /// <summary>
        /// Why a listener's <c>Ssl</c> setting may not be true.
        /// </summary>
        internal static string SslUnsupported(string setting)
        {
            return setting + " is true, but a PepperX node does not serve TLS and has no certificate setting. Set " + setting
                + " to false and terminate TLS at a load balancer, a reverse proxy, or Warden.";
        }

        #endregion
    }
}
