namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// How a request authenticated.
    /// </summary>
    public enum AuthSchemeEnum
    {
        /// <summary>
        /// <c>Authorization: Bearer</c> session token.
        /// </summary>
        BearerToken,

        /// <summary>
        /// <c>x-token</c> session token.
        /// </summary>
        XToken,

        /// <summary>
        /// <c>x-email</c> and <c>x-password</c>.
        /// </summary>
        PasswordHeaders,

        /// <summary>
        /// <c>x-access-key</c> and <c>x-secret-key</c>.
        /// </summary>
        AccessKeySecret,

        /// <summary>
        /// <c>x-access-key</c> and a signed request.
        /// </summary>
        AccessKeySignature,

        /// <summary>
        /// <c>x-api-key</c> administrator key.
        /// </summary>
        AdminApiKey,

        /// <summary>
        /// A TLS client certificate registered on a credential (NFS over RPC-with-TLS, FP9.2).
        /// </summary>
        ClientCertificate,

        /// <summary>
        /// A Kerberos principal of a tenant's realm, mapped to a user (NFS RPCSEC_GSS, FP9.2a).
        /// </summary>
        Kerberos,

        /// <summary>
        /// SMB: NTLMv2 with an access key and its secret.
        /// </summary>
        NtlmAccessKey,

        /// <summary>
        /// SMB: NTLMv2 with a user ID and the user's SMB password.
        /// </summary>
        NtlmSmbPassword
    }
}
