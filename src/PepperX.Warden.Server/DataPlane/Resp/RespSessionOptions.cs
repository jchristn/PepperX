namespace PepperX.Warden.Server.DataPlane.Resp
{
    using System;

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
        /// Whether clients reach the listener over TLS (terminated in front of Warden). Secret keys in <c>AUTH</c> are
        /// refused on plaintext unless <c>Security.AllowSecretsWithoutTls</c> (W4.11). Default false.
        /// </summary>
        public bool IsTls { get; set; } = false;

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

        private int _DatabasesPerTenant = 16;
        private long _MaxRequestBytes = 512L * 1024 * 1024 + 65536;
    }
}
