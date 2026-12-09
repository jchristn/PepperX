namespace PepperX.Sdk
{
    using System;

    /// <summary>
    /// Authentication settings for talking to PepperX through PepperX.Warden. Everything is optional and off by
    /// default: a client without options (or with <see cref="PepperXAuthModeEnum.None"/>) sends no credentials, which
    /// is what a bare PepperX node expects. Use the static factories for the common cases.
    /// </summary>
    public sealed class PepperXAuthOptions
    {
        #region Public-Members

        /// <summary>
        /// Authentication mode. Default <see cref="PepperXAuthModeEnum.None"/>.
        /// </summary>
        public PepperXAuthModeEnum Mode { get; set; } = PepperXAuthModeEnum.None;

        /// <summary>
        /// Session token. Required for <see cref="PepperXAuthModeEnum.BearerToken"/>; for
        /// <see cref="PepperXAuthModeEnum.SessionToken"/> it seeds the session (set <see cref="TokenExpiresUtc"/> too).
        /// </summary>
        public string? Token { get; set; } = null;

        /// <summary>
        /// Expiry of <see cref="Token"/> when it seeds a <see cref="PepperXAuthModeEnum.SessionToken"/> session. Null
        /// means unknown: the token is used until the server rejects it.
        /// </summary>
        public DateTime? TokenExpiresUtc { get; set; } = null;

        /// <summary>
        /// Send the token in <c>x-token</c> instead of <c>Authorization: Bearer</c>. Default false.
        /// </summary>
        public bool UseXTokenHeader { get; set; } = false;

        /// <summary>
        /// Credential access key, for <see cref="PepperXAuthModeEnum.AccessKey"/>,
        /// <see cref="PepperXAuthModeEnum.SignedRequest"/>, or a credential session.
        /// </summary>
        public string? AccessKey { get; set; } = null;

        /// <summary>
        /// Credential secret key. Signed requests use it only to compute the signature.
        /// </summary>
        public string? SecretKey { get; set; } = null;

        /// <summary>
        /// User or administrator email for a <see cref="PepperXAuthModeEnum.SessionToken"/> session.
        /// </summary>
        public string? Email { get; set; } = null;

        /// <summary>
        /// Password for <see cref="Email"/>.
        /// </summary>
        public string? Password { get; set; } = null;

        /// <summary>
        /// Tenant GUID, sent as <c>x-tenant-guid</c> on every request when set. Required for signed requests (it is
        /// part of the signature) and for a user's sign-in when the host does not name the tenant. Leave null for an
        /// administrator's sign-in.
        /// </summary>
        public string? TenantId { get; set; } = null;

        /// <summary>
        /// How long before expiry a session token is refreshed. Clamped to 0 to 1 hour. Default 60 seconds. When a
        /// token's whole lifetime is shorter than twice this, half its lifetime is used instead.
        /// </summary>
        public TimeSpan RefreshBeforeExpiry
        {
            get
            {
                return _RefreshBeforeExpiry;
            }
            set
            {
                if (value < TimeSpan.Zero) value = TimeSpan.Zero;
                if (value > TimeSpan.FromHours(1)) value = TimeSpan.FromHours(1);
                _RefreshBeforeExpiry = value;
            }
        }

        /// <summary>
        /// Whether signed requests hash the body into <c>x-content-sha256</c>. Default true. When false, or when the body
        /// is a stream larger than <see cref="MaxHashedBodyBytes"/>, <c>UNSIGNED-PAYLOAD</c> is sent instead.
        /// </summary>
        public bool SignPayload { get; set; } = true;

        /// <summary>
        /// Largest stream body hashed for a signed request; larger streams are sent with <c>UNSIGNED-PAYLOAD</c> so they
        /// are not buffered. Minimum 0. Default 16 MiB. In-memory bodies are always hashed.
        /// </summary>
        public long MaxHashedBodyBytes
        {
            get
            {
                return _MaxHashedBodyBytes;
            }
            set
            {
                _MaxHashedBodyBytes = value < 0 ? 0 : value;
            }
        }

        /// <summary>
        /// Host signed into the canonical string, when a proxy between the client and Warden changes the <c>Host</c>
        /// header. Null uses the request URL's host (without the port), which is what Warden sees directly.
        /// </summary>
        public string? SigningHost { get; set; } = null;

        /// <summary>
        /// Base URL of Warden's REST data port (or management port), which serves the token routes. Null uses the REST
        /// client's own base URL. A WebSocket client with a <see cref="PepperXAuthModeEnum.SessionToken"/> session needs
        /// it, since the WebSocket port does not serve token routes.
        /// </summary>
        public string? TokenBaseUrl { get; set; } = null;

        #endregion

        #region Private-Members

        private TimeSpan _RefreshBeforeExpiry = TimeSpan.FromSeconds(60);
        private long _MaxHashedBodyBytes = 16L * 1024 * 1024;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate options with no authentication.
        /// </summary>
        public PepperXAuthOptions()
        {
        }

        /// <summary>
        /// A fixed bearer token.
        /// </summary>
        /// <param name="token">Session token.</param>
        /// <param name="tenantId">Optional tenant GUID for <c>x-tenant-guid</c>.</param>
        /// <returns>Options.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="token"/> is null or empty.</exception>
        public static PepperXAuthOptions FromToken(string token, string? tenantId = null)
        {
            if (String.IsNullOrEmpty(token)) throw new ArgumentNullException(nameof(token));
            return new PepperXAuthOptions { Mode = PepperXAuthModeEnum.BearerToken, Token = token, TenantId = tenantId };
        }

        /// <summary>
        /// A managed session for a user (with a tenant) or an administrator (without one), signed in with
        /// <c>x-email</c> and <c>x-password</c> and refreshed automatically.
        /// </summary>
        /// <param name="email">Email.</param>
        /// <param name="password">Password.</param>
        /// <param name="tenantId">Tenant GUID for a user; null for an administrator.</param>
        /// <returns>Options.</returns>
        /// <exception cref="ArgumentNullException">An argument is null or empty.</exception>
        public static PepperXAuthOptions FromLogin(string email, string password, string? tenantId = null)
        {
            if (String.IsNullOrEmpty(email)) throw new ArgumentNullException(nameof(email));
            if (String.IsNullOrEmpty(password)) throw new ArgumentNullException(nameof(password));
            return new PepperXAuthOptions { Mode = PepperXAuthModeEnum.SessionToken, Email = email, Password = password, TenantId = tenantId };
        }

        /// <summary>
        /// A managed session for a <c>SessionExchange</c> or <c>Hybrid</c> credential: the access key and secret key are
        /// exchanged for a session token, which is refreshed automatically.
        /// </summary>
        /// <param name="accessKey">Access key.</param>
        /// <param name="secretKey">Secret key.</param>
        /// <param name="tenantId">Optional tenant GUID.</param>
        /// <returns>Options.</returns>
        /// <exception cref="ArgumentNullException">A key is null or empty.</exception>
        public static PepperXAuthOptions FromCredentialSession(string accessKey, string secretKey, string? tenantId = null)
        {
            if (String.IsNullOrEmpty(accessKey)) throw new ArgumentNullException(nameof(accessKey));
            if (String.IsNullOrEmpty(secretKey)) throw new ArgumentNullException(nameof(secretKey));
            return new PepperXAuthOptions { Mode = PepperXAuthModeEnum.SessionToken, AccessKey = accessKey, SecretKey = secretKey, TenantId = tenantId };
        }

        /// <summary>
        /// A managed session seeded with a token you already hold; it is refreshed before <paramref name="expiresUtc"/>
        /// but cannot be issued again once the session ends.
        /// </summary>
        /// <param name="token">Session token.</param>
        /// <param name="expiresUtc">Token expiry.</param>
        /// <param name="tenantId">Optional tenant GUID.</param>
        /// <returns>Options.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="token"/> is null or empty.</exception>
        public static PepperXAuthOptions FromSession(string token, DateTime expiresUtc, string? tenantId = null)
        {
            if (String.IsNullOrEmpty(token)) throw new ArgumentNullException(nameof(token));
            return new PepperXAuthOptions { Mode = PepperXAuthModeEnum.SessionToken, Token = token, TokenExpiresUtc = expiresUtc, TenantId = tenantId };
        }

        /// <summary>
        /// A <c>DirectHeader</c> or <c>Hybrid</c> credential's access key and secret key on every request.
        /// </summary>
        /// <param name="accessKey">Access key.</param>
        /// <param name="secretKey">Secret key.</param>
        /// <param name="tenantId">Optional tenant GUID.</param>
        /// <returns>Options.</returns>
        /// <exception cref="ArgumentNullException">A key is null or empty.</exception>
        public static PepperXAuthOptions FromAccessKey(string accessKey, string secretKey, string? tenantId = null)
        {
            if (String.IsNullOrEmpty(accessKey)) throw new ArgumentNullException(nameof(accessKey));
            if (String.IsNullOrEmpty(secretKey)) throw new ArgumentNullException(nameof(secretKey));
            return new PepperXAuthOptions { Mode = PepperXAuthModeEnum.AccessKey, AccessKey = accessKey, SecretKey = secretKey, TenantId = tenantId };
        }

        /// <summary>
        /// Requests signed with a <c>SignedRequest</c> or <c>Hybrid</c> credential's secret key.
        /// </summary>
        /// <param name="accessKey">Access key.</param>
        /// <param name="secretKey">Secret key.</param>
        /// <param name="tenantId">The credential's tenant GUID (signed into every request).</param>
        /// <returns>Options.</returns>
        /// <exception cref="ArgumentNullException">An argument is null or empty.</exception>
        public static PepperXAuthOptions FromSignedRequests(string accessKey, string secretKey, string tenantId)
        {
            if (String.IsNullOrEmpty(accessKey)) throw new ArgumentNullException(nameof(accessKey));
            if (String.IsNullOrEmpty(secretKey)) throw new ArgumentNullException(nameof(secretKey));
            if (String.IsNullOrEmpty(tenantId)) throw new ArgumentNullException(nameof(tenantId));
            return new PepperXAuthOptions { Mode = PepperXAuthModeEnum.SignedRequest, AccessKey = accessKey, SecretKey = secretKey, TenantId = tenantId };
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Check that the settings the mode needs are present.
        /// </summary>
        /// <exception cref="ArgumentException">A required setting is missing.</exception>
        internal void Validate()
        {
            switch (Mode)
            {
                case PepperXAuthModeEnum.BearerToken:
                    if (String.IsNullOrEmpty(Token)) throw new ArgumentException("BearerToken mode needs Token.");
                    break;
                case PepperXAuthModeEnum.SessionToken:
                    if (String.IsNullOrEmpty(Token) && !HasLogin && !HasKeys) throw new ArgumentException("SessionToken mode needs Email and Password, AccessKey and SecretKey, or a Token to seed it.");
                    break;
                case PepperXAuthModeEnum.AccessKey:
                    if (!HasKeys) throw new ArgumentException("AccessKey mode needs AccessKey and SecretKey.");
                    break;
                case PepperXAuthModeEnum.SignedRequest:
                    if (!HasKeys) throw new ArgumentException("SignedRequest mode needs AccessKey and SecretKey.");
                    if (String.IsNullOrEmpty(TenantId)) throw new ArgumentException("SignedRequest mode needs TenantId.");
                    break;
            }
        }

        /// <summary>
        /// Whether an email and password are set.
        /// </summary>
        internal bool HasLogin
        {
            get
            {
                return !String.IsNullOrEmpty(Email) && !String.IsNullOrEmpty(Password);
            }
        }

        /// <summary>
        /// Whether an access key and secret key are set.
        /// </summary>
        internal bool HasKeys
        {
            get
            {
                return !String.IsNullOrEmpty(AccessKey) && !String.IsNullOrEmpty(SecretKey);
            }
        }

        #endregion
    }
}
