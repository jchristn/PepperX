namespace PepperX.Warden.Server.DataPlane.McpTcp
{
    using System;
    using System.Security.Cryptography.X509Certificates;

    /// <summary>
    /// Settings of the MCP over TCP data plane (W13) taken from Warden's settings when the handler factory is built.
    /// </summary>
    public sealed class McpTcpSessionOptions
    {
        /// <summary>
        /// Whether clients reach the listener over TLS (terminated by Warden with <see cref="Certificate"/>, or in front of
        /// Warden). Secret keys in
        /// <c>warden/authenticate</c> are refused on plaintext unless <c>Security.AllowSecretsWithoutTls</c> (W4.11).
        /// Default false.
        /// </summary>
        public bool IsTls { get; set; } = false;

        /// <summary>
        /// Certificate Warden terminates TLS with on each new connection (the listener's <c>Ssl</c> with its
        /// certificate settings), or null for plaintext. Switchboard relays TCP bytes unchanged, so the handler performs
        /// the TLS handshake itself before reading the first command. Default null.
        /// </summary>
        public X509Certificate2? Certificate { get; set; } = null;

        /// <summary>
        /// Longest wait for a client's TLS handshake, in milliseconds, when <see cref="Certificate"/> is set; a client
        /// that does not finish in time is disconnected. Default 10000, minimum 100, maximum 120000.
        /// </summary>
        public int TlsHandshakeTimeoutMs
        {
            get
            {
                return _TlsHandshakeTimeoutMs;
            }
            set
            {
                if (value < 100 || value > 120000) throw new ArgumentOutOfRangeException(nameof(TlsHandshakeTimeoutMs), "TlsHandshakeTimeoutMs must be between 100 and 120000.");
                _TlsHandshakeTimeoutMs = value;
            }
        }

        /// <summary>
        /// Largest message a client may send, in bytes (<c>DataPlane.McpProtocol.DecisionBodyLimitBytes</c>); a larger
        /// one is answered with JSON-RPC error <c>-32043</c> and the connection closes. Default 16 MiB, minimum 1024.
        /// </summary>
        public long MaxMessageBytes
        {
            get
            {
                return _MaxMessageBytes;
            }
            set
            {
                if (value < 1024) throw new ArgumentOutOfRangeException(nameof(MaxMessageBytes), "MaxMessageBytes must be at least 1024.");
                _MaxMessageBytes = value;
            }
        }

        /// <summary>
        /// Largest message Warden reads from the node, in bytes (<c>DataPlane.McpProtocol.ResponseBufferLimitBytes</c>);
        /// a larger one closes the connection with a JSON-RPC error rather than being relayed unrewritten. Default
        /// 32 MiB, minimum 1024.
        /// </summary>
        public long MaxReplyBytes
        {
            get
            {
                return _MaxReplyBytes;
            }
            set
            {
                if (value < 1024) throw new ArgumentOutOfRangeException(nameof(MaxReplyBytes), "MaxReplyBytes must be at least 1024.");
                _MaxReplyBytes = value;
            }
        }

        /// <summary>
        /// How long a connection may stay open without authenticating, in milliseconds; 0 waits for the listener's
        /// idle limit. Default 30000, maximum 3600000.
        /// </summary>
        public int AuthenticateTimeoutMs
        {
            get
            {
                return _AuthenticateTimeoutMs;
            }
            set
            {
                if (value < 0 || value > 3600000) throw new ArgumentOutOfRangeException(nameof(AuthenticateTimeoutMs), "AuthenticateTimeoutMs must be between 0 and 3600000.");
                _AuthenticateTimeoutMs = value;
            }
        }

        private long _MaxMessageBytes = 16L * 1024 * 1024;
        private long _MaxReplyBytes = 32L * 1024 * 1024;
        private int _AuthenticateTimeoutMs = 30000;
        private int _TlsHandshakeTimeoutMs = 10000;
    }
}
