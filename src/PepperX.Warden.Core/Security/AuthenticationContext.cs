namespace PepperX.Warden.Core.Security
{
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Who is calling (<c>AUTHENTICATION.md</c>, Authentication Context): the one internal principal model every scheme
    /// normalizes to, <c>(PrincipalType, PrincipalGUID, TenantGUID, AccountGUID?, SessionGUID?, AuthScheme)</c>.
    /// </summary>
    public class AuthenticationContext
    {
        /// <summary>
        /// Outcome. <see cref="AuthenticationResultEnum.None"/> until authentication runs.
        /// </summary>
        public AuthenticationResultEnum Result { get; set; } = AuthenticationResultEnum.None;

        /// <summary>
        /// The scheme that drove the request, or null when none was presented.
        /// </summary>
        public AuthSchemeEnum? Scheme { get; set; } = null;

        /// <summary>
        /// Whether the signature came in a presigned URL or an upload form, which its key may have given to anyone. What the
        /// sender adds is not signed, so a refusal says nothing about the key.
        /// </summary>
        public bool IsDelegated { get; set; } = false;

        /// <summary>
        /// Principal type, or null when unauthenticated.
        /// </summary>
        public PrincipalTypeEnum? PrincipalType { get; set; } = null;

        /// <summary>
        /// Principal ID (administrator, user, or credential), or null. An administrator API key has none.
        /// </summary>
        public string? PrincipalId { get; set; } = null;

        /// <summary>
        /// Session ID when a token was used or issued, or null.
        /// </summary>
        public string? SessionId { get; set; } = null;

        /// <summary>
        /// The authenticated user, or the credential's owner, or null.
        /// </summary>
        public User? User { get; set; } = null;

        /// <summary>
        /// The authenticated administrator, or null.
        /// </summary>
        public Administrator? Administrator { get; set; } = null;

        /// <summary>
        /// The credential used, or null.
        /// </summary>
        public Credential? Credential { get; set; } = null;

        /// <summary>
        /// The principal's tenant, or null for administrators.
        /// </summary>
        public Tenant? Tenant { get; set; } = null;

        /// <summary>
        /// The tenant's or administrator's account, or null.
        /// </summary>
        public Account? Account { get; set; } = null;

        /// <summary>
        /// Why authentication failed, safe to log (never secret material), or null.
        /// </summary>
        public string? FailureReason { get; set; } = null;

        /// <summary>
        /// On a failure, the existing key, user, or session that it was about, so that the audit record lands with it. Null
        /// when there is none.
        /// </summary>
        public FailedTarget? Failed { get; set; } = null;

        /// <summary>
        /// On a failure, the tenant in a token that Warden issued earlier but did not look up, so it may be gone. An audit
        /// record carries it only as a claim. Null otherwise.
        /// </summary>
        public string? ClaimedTenantId { get; set; } = null;

        /// <summary>
        /// What the request tried to authenticate as, for the audit record of a failure: <c>access key AKIA...</c> or
        /// <c>email ana@example.com</c>. Never a password, secret key, signature, token, or API key. Null when the scheme
        /// names no identity (a token, an administrator API key) or nothing was presented.
        /// </summary>
        public string? AttemptedIdentity { get; set; } = null;

        /// <summary>
        /// Whether the failure was an expired session token (the token's or its session's expiry passed); audited as
        /// <c>SessionExpired</c>.
        /// </summary>
        public bool SessionExpired { get; set; } = false;
    }
}
