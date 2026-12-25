namespace PepperX.Core.Settings
{
    using System;
    using System.IO;

    /// <summary>
    /// RPC-with-TLS (RFC 9289) for NFS on a controller: encryption in transit, offered to every client that asks for it
    /// (<c>xprtsec=tls</c>) and required of every client when <see cref="Required"/> is set. On a node TLS carries no identity;
    /// AUTH_SYS ids are still what mode bits are checked against. Restart.
    /// </summary>
    public class NfsTlsSettings
    {
        #region Public-Members

        /// <summary>
        /// PEM file with the server certificate (and its chain), or null for no TLS. Default null.
        /// </summary>
        public string? PemCertificateFile { get; set; } = null;

        /// <summary>
        /// PEM file with the certificate's private key, or null when the certificate file holds it. Default null.
        /// </summary>
        public string? PemPrivateKeyFile { get; set; } = null;

        /// <summary>
        /// Refuse every NFS, MOUNT, and NLM connection that does not upgrade to TLS. Needs a certificate. Default false.
        /// </summary>
        public bool Required { get; set; } = false;

        /// <summary>
        /// True when a certificate is configured.
        /// </summary>
        public bool Configured
        {
            get
            {
                return !String.IsNullOrWhiteSpace(PemCertificateFile);
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with defaults.
        /// </summary>
        public NfsTlsSettings()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Validate: required needs a certificate, and the configured files must be readable.
        /// </summary>
        /// <param name="error">One-line reason naming the field, when the result is false.</param>
        /// <returns>True when valid.</returns>
        public bool Validate(out string? error)
        {
            error = null;
            if (Required && !Configured)
            {
                error = "Nfs.Tls.Required is true, but Nfs.Tls.PemCertificateFile is not set. Set the certificate and key files, or set Nfs.Tls.Required to false.";
                return false;
            }
            if (Configured && !Readable(PemCertificateFile!, "Nfs.Tls.PemCertificateFile", out error)) return false;
            if (!String.IsNullOrWhiteSpace(PemPrivateKeyFile) && !Readable(PemPrivateKeyFile, "Nfs.Tls.PemPrivateKeyFile", out error)) return false;
            return true;
        }

        /// <summary>
        /// Copy the section.
        /// </summary>
        /// <returns>A copy.</returns>
        public NfsTlsSettings Clone()
        {
            return new NfsTlsSettings
            {
                PemCertificateFile = PemCertificateFile,
                PemPrivateKeyFile = PemPrivateKeyFile,
                Required = Required
            };
        }

        #endregion

        #region Private-Methods

        private static bool Readable(string path, string field, out string? error)
        {
            error = null;
            try
            {
                using (FileStream stream = File.OpenRead(path))
                {
                }
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                error = "Cannot read " + field + " '" + path + "': " + ex.Message;
                return false;
            }
        }

        #endregion
    }
}
