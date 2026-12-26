namespace PepperX.Sdk.Models
{
    /// <summary>
    /// RPC-with-TLS (RFC 9289) for NFS: the <c>Nfs.Tls</c> block of the settings response.
    /// </summary>
    public class NfsTlsSettings
    {
        #region Public-Members

        /// <summary>
        /// PEM file with the server certificate and its chain, or null for no TLS (<c>Nfs.Tls.PemCertificateFile</c>).
        /// </summary>
        public string? PemCertificateFile { get; set; } = null;

        /// <summary>
        /// PEM file with the private key, or null when the certificate file holds it (<c>Nfs.Tls.PemPrivateKeyFile</c>).
        /// </summary>
        public string? PemPrivateKeyFile { get; set; } = null;

        /// <summary>
        /// Whether connections without TLS are refused (<c>Nfs.Tls.Required</c>).
        /// </summary>
        public bool Required { get; set; } = false;

        /// <summary>
        /// Whether a certificate is configured. Read-only.
        /// </summary>
        public bool Configured { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public NfsTlsSettings()
        {
        }

        #endregion
    }
}
