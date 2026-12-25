namespace PepperX.Warden.Core.Requests
{
    /// <summary>
    /// Body of <c>PUT /v1.0/tenants/{tenantGuid}/credentials/{credentialGuid}/certificates</c> (register) and
    /// <c>PUT .../certificates/{certificateGuid}</c> (update). On update a null field keeps its value and the certificate
    /// itself never changes (register a new one instead).
    /// </summary>
    public class ClientCertificateRequest
    {
        /// <summary>
        /// Display name, 1 to 256 characters; the subject's common name when left out on register.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// The client certificate, PEM (<c>-----BEGIN CERTIFICATE-----</c>), without its private key. Required on register.
        /// Only the first certificate of a chain is registered.
        /// </summary>
        public string? CertificatePem { get; set; } = null;

        /// <summary>
        /// Whether the certificate is accepted; null keeps it (true on register).
        /// </summary>
        public bool? Active { get; set; } = null;
    }
}
