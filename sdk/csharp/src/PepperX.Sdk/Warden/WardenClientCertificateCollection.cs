namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// The TLS client certificates registered on one credential
    /// (<c>/v1.0/tenants/{tenantGuid}/credentials/{credentialGuid}/certificates</c>). An NFS client presenting one
    /// authenticates as the credential. At most 16 per credential; a thumbprint registered anywhere is refused with 409;
    /// an expired certificate, a private key, or text that is not PEM is refused with 400. Only the name and the active
    /// flag may change on update. Obtain one from <see cref="WardenCredentialCollection.Certificates(string)"/>.
    /// Thread-safe.
    /// </summary>
    public sealed class WardenClientCertificateCollection : WardenCollection<WardenClientCertificate, WardenClientCertificateRequest>
    {
        #region Public-Members

        /// <summary>
        /// Credential ID.
        /// </summary>
        public string CredentialId { get; }

        #endregion

        #region Constructors-and-Factories

        internal WardenClientCertificateCollection(WardenTransport transport, string credentialPath, string credentialId)
            : base(transport, credentialPath + "/certificates")
        {
            CredentialId = credentialId;
        }

        #endregion
    }
}
