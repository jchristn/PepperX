namespace PepperX.Warden.Core.Models
{
    using System;
    using PepperX.Warden.Core.Helpers;

    /// <summary>
    /// A TLS client certificate registered on a credential (archive/FILE_PROTOCOLS_PLAN.md FP9.2). An NFS client that presents it
    /// over RPC-with-TLS acts as the credential. Certificates are pinned by SHA-256 thumbprint, so one certificate names one
    /// credential in the whole system; only public data is stored.
    /// </summary>
    public class ClientCertificate
    {
        /// <summary>
        /// Identifier, a PrettyId with the <c>ccr_</c> prefix.
        /// </summary>
        public string Id { get; set; } = IdGenerator.ClientCertificateId();

        /// <summary>
        /// Tenant.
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
        /// Display name, 1 to 256 characters.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// SHA-256 of the certificate's DER bytes, 64 lowercase hex characters. Unique.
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
        /// Serial number, hex.
        /// </summary>
        public string SerialNumber { get; set; } = String.Empty;

        /// <summary>
        /// Start of validity, UTC.
        /// </summary>
        public DateTime NotBeforeUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// End of validity, UTC. An expired certificate is refused.
        /// </summary>
        public DateTime NotAfterUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// The certificate, PEM.
        /// </summary>
        public string CertificatePem { get; set; } = String.Empty;

        /// <summary>
        /// Whether the certificate is accepted.
        /// </summary>
        public bool Active { get; set; } = true;

        /// <summary>
        /// Last time a client authenticated with it, UTC, kept at most once a minute per replica.
        /// </summary>
        public DateTime? LastUsedUtc { get; set; } = null;

        /// <summary>
        /// Creation time, UTC.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Last change, UTC.
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;
    }
}
