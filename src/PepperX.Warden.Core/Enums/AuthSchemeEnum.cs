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
        AdminApiKey
    }
}
