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
        /// Whether the listener uses TLS. Default false. When true, a certificate must be set: <c>PfxCertificateFile</c>, or
        /// <c>PemCertificateFile</c> and <c>PemPrivateKeyFile</c>; startup stops otherwise.
        /// </summary>
        public bool Ssl { get; set; } = false;

        /// <summary>
        /// Path to a PKCS#12 (PFX) file holding the TLS certificate and its private key, used when <c>Ssl</c> is true.
        /// Set this or <c>PemCertificateFile</c> and <c>PemPrivateKeyFile</c>, not both. Default null. Read at start.
        /// </summary>
        public string? PfxCertificateFile
        {
            get
            {
                return _PfxCertificateFile;
            }
            set
            {
                _PfxCertificateFile = String.IsNullOrWhiteSpace(value) ? null : value.Trim();
            }
        }

        /// <summary>
        /// Password of <c>PfxCertificateFile</c>, or null when the file has none. Redacted when settings are logged or
        /// returned. Default null.
        /// </summary>
        public string? PfxCertificatePassword { get; set; } = null;

        /// <summary>
        /// Path to a PEM file holding the TLS certificate (optionally followed by its intermediates), used when
        /// <c>Ssl</c> is true together with <c>PemPrivateKeyFile</c>. Default null. Read at start.
        /// </summary>
        public string? PemCertificateFile
        {
            get
            {
                return _PemCertificateFile;
            }
            set
            {
                _PemCertificateFile = String.IsNullOrWhiteSpace(value) ? null : value.Trim();
            }
        }

        /// <summary>
        /// Path to the PEM file holding the unencrypted private key (PKCS#8, PKCS#1, or SEC1) of
        /// <c>PemCertificateFile</c>. Default null. Read at start.
        /// </summary>
        public string? PemPrivateKeyFile
        {
            get
            {
                return _PemPrivateKeyFile;
            }
            set
            {
                _PemPrivateKeyFile = String.IsNullOrWhiteSpace(value) ? null : value.Trim();
            }
        }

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
        private string? _PfxCertificateFile = null;
        private string? _PemCertificateFile = null;
        private string? _PemPrivateKeyFile = null;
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
