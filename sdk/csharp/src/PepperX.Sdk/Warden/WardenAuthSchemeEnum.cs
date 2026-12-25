namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// The authentication scheme a request used. Values travel as camelCase strings.
    /// </summary>
    public enum WardenAuthSchemeEnum
    {
        /// <summary>
        /// Bearer token.
        /// </summary>
        BearerToken,

        /// <summary>
        /// X token.
        /// </summary>
        XToken,

        /// <summary>
        /// Password headers.
        /// </summary>
        PasswordHeaders,

        /// <summary>
        /// Access key secret.
        /// </summary>
        AccessKeySecret,

        /// <summary>
        /// Access key signature.
        /// </summary>
        AccessKeySignature,

        /// <summary>
        /// Admin api key.
        /// </summary>
        AdminApiKey,

        /// <summary>
        /// A TLS client certificate registered on a credential (NFS over RPC-with-TLS).
        /// </summary>
        ClientCertificate,

        /// <summary>
        /// A Kerberos principal of a tenant's realm, mapped to a user (NFS RPCSEC_GSS).
        /// </summary>
        Kerberos,

        /// <summary>
        /// NTLMv2 over SMB with a credential's access key and secret key.
        /// </summary>
        NtlmAccessKey,

        /// <summary>
        /// NTLMv2 over SMB with a user's ID and SMB password.
        /// </summary>
        NtlmSmbPassword
    }
}
