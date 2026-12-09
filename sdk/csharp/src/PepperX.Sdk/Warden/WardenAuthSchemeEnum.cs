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
        AdminApiKey
    }
}
