namespace PepperX.StorageNode.Core.Settings
{
    using System;

    /// <summary>
    /// Listener of a storage node.
    /// </summary>
    public class StorageNodeRestSettings
    {
        /// <summary>
        /// Host name or address to listen on.
        /// </summary>
        public string Hostname { get; set; } = "*";

        /// <summary>
        /// TCP port. 1 to 65535; default 8010.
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
        /// Whether to serve HTTPS. Needs a certificate file.
        /// </summary>
        public bool Ssl { get; set; } = false;

        /// <summary>
        /// PFX file with the certificate and its key.
        /// </summary>
        public string? PfxCertificateFile { get; set; } = null;

        /// <summary>
        /// Password of the PFX file.
        /// </summary>
        public string? PfxCertificatePassword { get; set; } = null;

        /// <summary>
        /// Requests in progress at which further ones are answered with 429. 1 to 65536; default 256.
        /// </summary>
        public int MaxConcurrentRequests
        {
            get
            {
                return _MaxConcurrentRequests;
            }
            set
            {
                _MaxConcurrentRequests = Math.Clamp(value, 1, 65536);
            }
        }

        private int _Port = 8010;
        private int _MaxConcurrentRequests = 256;
    }
}
