namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// Outcome of authentication (<c>AUTHENTICATION.md</c>, Authentication Context).
    /// </summary>
    public enum AuthenticationResultEnum
    {
        /// <summary>
        /// No authentication was attempted (anonymous route, or not yet run).
        /// </summary>
        None,

        /// <summary>
        /// The caller is authenticated.
        /// </summary>
        Success,

        /// <summary>
        /// The named principal, session, or key does not exist.
        /// </summary>
        NotFound,

        /// <summary>
        /// The principal, its owner, tenant, or account is disabled, or the session expired or was revoked.
        /// </summary>
        Inactive,

        /// <summary>
        /// The material is malformed, ambiguous, or does not verify.
        /// </summary>
        Invalid,

        /// <summary>
        /// Tenant hints disagree.
        /// </summary>
        Conflict
    }
}
