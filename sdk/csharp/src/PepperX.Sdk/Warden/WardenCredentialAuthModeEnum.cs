namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// How a credential may authenticate. Values travel as camelCase strings.
    /// </summary>
    public enum WardenCredentialAuthModeEnum
    {
        /// <summary>
        /// The access key and secret key are sent as headers on every request.
        /// </summary>
        DirectHeader,

        /// <summary>
        /// Requests are signed with the secret key (HMAC-SHA256); the secret never travels.
        /// </summary>
        SignedRequest,

        /// <summary>
        /// The keys are exchanged for a session token at <c>POST /v1.0/token</c>.
        /// </summary>
        SessionExchange,

        /// <summary>
        /// Any of the above.
        /// </summary>
        Hybrid
    }
}
