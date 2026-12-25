namespace PepperX.Sdk.Warden
{
    using System;

    /// <summary>
    /// A TLS client certificate registered on a credential; an NFS client presenting it authenticates as the credential.
    /// The certificate is pinned by its SHA-256 thumbprint.
    /// </summary>
    public class WardenClientCertificate
    {
        #region Public-Members

        /// <summary>
        /// Certificate ID (<c>ccr_...</c>).
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// Tenant ID.
        /// </summary>
        public string TenantId { get; set; } = String.Empty;

        /// <summary>
        /// Credential the certificate authenticates as.
        /// </summary>
        public string CredentialId { get; set; } = String.Empty;

        /// <summary>
        /// The credential's owner.
        /// </summary>
        public string UserId { get; set; } = String.Empty;

        /// <summary>
        /// Display name.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// SHA-256 thumbprint, 64 lowercase hexadecimal characters.
        /// </summary>
        public string Thumbprint { get; set; } = String.Empty;

        /// <summary>
        /// Subject distinguished name.
        /// </summary>
        public string Subject { get; set; } = String.Empty;

        /// <summary>
        /// Issuer distinguished name.
        /// </summary>
        public string Issuer { get; set; } = String.Empty;

        /// <summary>
        /// Serial number.
        /// </summary>
        public string SerialNumber { get; set; } = String.Empty;

        /// <summary>
        /// Start of validity, UTC.
        /// </summary>
        public DateTime? NotBeforeUtc { get; set; } = null;

        /// <summary>
        /// End of validity, UTC.
        /// </summary>
        public DateTime? NotAfterUtc { get; set; } = null;

        /// <summary>
        /// The certificate, PEM encoded.
        /// </summary>
        public string CertificatePem { get; set; } = String.Empty;

        /// <summary>
        /// Whether the certificate is accepted.
        /// </summary>
        public bool Active { get; set; } = false;

        /// <summary>
        /// Last use, UTC, or null when never used.
        /// </summary>
        public DateTime? LastUsedUtc { get; set; } = null;

        /// <summary>
        /// Creation time, UTC.
        /// </summary>
        public DateTime? CreatedUtc { get; set; } = null;

        /// <summary>
        /// Last update time, UTC.
        /// </summary>
        public DateTime? LastUpdateUtc { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenClientCertificate()
        {
        }

        #endregion
    }
}
