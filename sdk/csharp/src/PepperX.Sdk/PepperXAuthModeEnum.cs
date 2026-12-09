namespace PepperX.Sdk
{
    /// <summary>
    /// How a client authenticates to PepperX.Warden's data plane. A bare PepperX node needs none.
    /// </summary>
    public enum PepperXAuthModeEnum
    {
        /// <summary>No credentials are sent. The default, for a bare PepperX node.</summary>
        None,

        /// <summary>A fixed session token, sent as <c>Authorization: Bearer</c> (or <c>x-token</c>); never refreshed.</summary>
        BearerToken,

        /// <summary>
        /// A managed session token: issued through <c>POST /v1.0/token</c> from an email and password or an access key
        /// and secret key (or seeded with an existing token), and refreshed through <c>POST /v1.0/token/refresh</c>
        /// before it expires.
        /// </summary>
        SessionToken,

        /// <summary>A credential's access key and secret key sent on every request (<c>x-access-key</c>, <c>x-secret-key</c>).</summary>
        AccessKey,

        /// <summary>
        /// Requests signed with the credential's secret key (<c>x-access-key</c>, <c>x-signature</c>, <c>x-date</c>,
        /// <c>x-nonce</c>, <c>x-tenant-guid</c>, <c>x-content-sha256</c>); the secret never crosses the wire.
        /// </summary>
        SignedRequest
    }
}
