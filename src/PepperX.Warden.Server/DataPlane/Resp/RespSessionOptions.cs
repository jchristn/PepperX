namespace PepperX.Warden.Server.DataPlane.Resp
{
    using System;
    using System.Security.Cryptography.X509Certificates;
    using PepperX.Warden.Server.Settings;

    /// <summary>
    /// Settings of the RESP data plane (W12) taken from Warden's settings when the handler factory is built.
    /// </summary>
    public sealed class RespSessionOptions
    {
        /// <summary>
        /// Database indexes per tenant (<c>Namespace.RespDatabasesPerTenant</c>); <c>SELECT n</c> outside 0 to this
        /// minus 1 is <c>-ERR DB index is out of range</c>. Default 16, minimum 1, maximum 256.
        /// </summary>
        public int DatabasesPerTenant
        {
            get
            {
                return _DatabasesPerTenant;
            }
            set
            {
                if (value < 1 || value > 256) throw new ArgumentOutOfRangeException(nameof(DatabasesPerTenant), "DatabasesPerTenant must be between 1 and 256.");
                _DatabasesPerTenant = value;
            }
        }

        /// <summary>
        /// Whether clients reach the listener over TLS (terminated by Warden with <see cref="Certificate"/>, or in front of
        /// Warden). Secret keys in <c>AUTH</c> are
        /// refused on plaintext unless <c>Security.AllowSecretsWithoutTls</c> (W4.11). Default false.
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
        /// Longest wait for the first answer of a node to a new connection, in milliseconds. A node that takes the connection
        /// and stays silent for longer has the client answered with an error and disconnected. Default 15000, minimum 100,
        /// maximum 600000.
        /// </summary>
        public int NodeAnswerTimeoutMs
        {
            get
            {
                return _NodeAnswerTimeoutMs;
            }
            set
            {
                if (value < 100 || value > 600000) throw new ArgumentOutOfRangeException(nameof(NodeAnswerTimeoutMs), "NodeAnswerTimeoutMs must be between 100 and 600000.");
                _NodeAnswerTimeoutMs = value;
            }
        }

        /// <summary>
        /// Warden's RESP listener port, reported as <c>tcp_port</c> in tenant <c>INFO</c>. Default 6379.
        /// </summary>
        public int ListenerPort { get; set; } = 6379;

        /// <summary>
        /// Largest request (one command and its arguments) Warden buffers, in bytes; a larger request is a protocol
        /// error and closes the connection. Default 512 MiB plus 64 KiB (Redis's largest bulk string and headers),
        /// minimum 64 KiB.
        /// </summary>
        public long MaxRequestBytes
        {
            get
            {
                return _MaxRequestBytes;
            }
            set
            {
                if (value < 65536) throw new ArgumentOutOfRangeException(nameof(MaxRequestBytes), "MaxRequestBytes must be at least 65536.");
                _MaxRequestBytes = value;
            }
        }

        /// <summary>
        /// Reads the scripting settings, which can change while connections are open. The default answers settings with
        /// scripting off. Never null.
        /// </summary>
        /// <exception cref="ArgumentNullException">The value is null.</exception>
        public Func<ScriptingSettings> Scripting
        {
            get
            {
                return _Scripting;
            }
            set
            {
                _Scripting = value ?? throw new ArgumentNullException(nameof(Scripting));
            }
        }

        private static readonly ScriptingSettings _ScriptingOff = new ScriptingSettings();
        private Func<ScriptingSettings> _Scripting = () => _ScriptingOff;
        private int _DatabasesPerTenant = 16;
        private long _MaxRequestBytes = 512L * 1024 * 1024 + 65536;
        private int _TlsHandshakeTimeoutMs = 10000;
        private int _NodeAnswerTimeoutMs = 15000;
    }
}
