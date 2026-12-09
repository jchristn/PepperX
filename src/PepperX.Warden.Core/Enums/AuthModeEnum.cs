namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// How a credential authenticates (<c>AUTHENTICATION.md</c>, Credential).
    /// </summary>
    public enum AuthModeEnum
    {
        /// <summary>
        /// Access key and secret key in headers.
        /// </summary>
        DirectHeader,

        /// <summary>
        /// Access key and an HMAC request signature.
        /// </summary>
        SignedRequest,

        /// <summary>
        /// Exchanged for a session token, which is then used.
        /// </summary>
        SessionExchange,

        /// <summary>
        /// Any of the above.
        /// </summary>
        Hybrid
    }
}
