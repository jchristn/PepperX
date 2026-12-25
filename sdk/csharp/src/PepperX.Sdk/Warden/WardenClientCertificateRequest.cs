namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// Register or change a client certificate. On update only <see cref="Name"/> and <see cref="Active"/> may change;
    /// properties left null keep their values.
    /// </summary>
    public class WardenClientCertificateRequest
    {
        #region Public-Members

        /// <summary>
        /// Display name, 1 to 256 characters; defaults to the subject's common name on create.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// The certificate, PEM encoded (required on create; a certificate only, never a private key). It cannot be
        /// changed on update.
        /// </summary>
        public string? CertificatePem { get; set; } = null;

        /// <summary>
        /// Whether the certificate is accepted, or null.
        /// </summary>
        public bool? Active { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenClientCertificateRequest()
        {
        }

        #endregion
    }
}
