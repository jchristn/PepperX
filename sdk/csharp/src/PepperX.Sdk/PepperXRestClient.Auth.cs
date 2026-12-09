namespace PepperX.Sdk
{
    using System;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk.Models;

    /// <summary>
    /// PepperX.Warden token helpers (<c>/v1.0/token</c>, <c>/v1.0/token/refresh</c>, <c>/v1.0/token/details</c>, and
    /// <c>/v1.0/whoami</c>). They call this client's base URL, which must be Warden's REST data port or management
    /// port; a bare PepperX node does not serve them.
    /// </summary>
    public sealed partial class PepperXRestClient
    {
        #region Public-Methods-Tokens

        /// <summary>
        /// Issue a session token with an email and password (<c>POST /v1.0/token</c>).
        /// </summary>
        /// <param name="email">Email.</param>
        /// <param name="password">Password.</param>
        /// <param name="tenantId">Tenant GUID for a user; null for an administrator (or when the host names the tenant).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The token and its expiry.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="email"/> or <paramref name="password"/> is null or empty.</exception>
        /// <exception cref="PepperXException">The server refused (401, or 429 after repeated failures).</exception>
        public Task<TokenResponse> IssueTokenAsync(string email, string password, string? tenantId = null, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(email)) throw new ArgumentNullException(nameof(email));
            if (String.IsNullOrEmpty(password)) throw new ArgumentNullException(nameof(password));
            return TokenRouteClient.IssueWithPasswordAsync(_Http, _BaseUrl, email, password, tenantId, token);
        }

        /// <summary>
        /// Exchange a <c>SessionExchange</c> or <c>Hybrid</c> credential's keys for a session token (<c>POST /v1.0/token</c>).
        /// </summary>
        /// <param name="accessKey">Access key.</param>
        /// <param name="secretKey">Secret key.</param>
        /// <param name="tenantId">Optional tenant GUID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The token and its expiry.</returns>
        /// <exception cref="ArgumentNullException">A key is null or empty.</exception>
        /// <exception cref="PepperXException">The server refused.</exception>
        public Task<TokenResponse> IssueCredentialTokenAsync(string accessKey, string secretKey, string? tenantId = null, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(accessKey)) throw new ArgumentNullException(nameof(accessKey));
            if (String.IsNullOrEmpty(secretKey)) throw new ArgumentNullException(nameof(secretKey));
            return TokenRouteClient.IssueWithKeysAsync(_Http, _BaseUrl, accessKey, secretKey, tenantId, token);
        }

        /// <summary>
        /// Refresh a session token (<c>POST /v1.0/token/refresh</c>). The old token stops working; the new expiry never
        /// passes the session's maximum lifetime.
        /// </summary>
        /// <param name="sessionToken">Token to refresh.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The new token.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="sessionToken"/> is null or empty.</exception>
        /// <exception cref="PepperXException">The token is not valid (401).</exception>
        public Task<TokenResponse> RefreshTokenAsync(string sessionToken, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(sessionToken)) throw new ArgumentNullException(nameof(sessionToken));
            return TokenRouteClient.RefreshAsync(_Http, _BaseUrl, sessionToken, token);
        }

        /// <summary>
        /// Revoke a session token's session, logging it out (<c>DELETE /v1.0/token</c>).
        /// </summary>
        /// <param name="sessionToken">Token.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="sessionToken"/> is null or empty.</exception>
        /// <exception cref="PepperXException">The token is not valid (401).</exception>
        public Task RevokeTokenAsync(string sessionToken, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(sessionToken)) throw new ArgumentNullException(nameof(sessionToken));
            return TokenRouteClient.RevokeAsync(_Http, _BaseUrl, sessionToken, token);
        }

        /// <summary>
        /// Check a session token (<c>GET /v1.0/token</c>).
        /// </summary>
        /// <param name="sessionToken">Token.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when valid; false when the server answers 401.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="sessionToken"/> is null or empty.</exception>
        public Task<bool> ValidateTokenAsync(string sessionToken, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(sessionToken)) throw new ArgumentNullException(nameof(sessionToken));
            return TokenRouteClient.ValidateAsync(_Http, _BaseUrl, sessionToken, token);
        }

        /// <summary>
        /// Describe a session token's principal, tenant, and expiry (<c>GET /v1.0/token/details</c>).
        /// </summary>
        /// <param name="sessionToken">Token.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Details.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="sessionToken"/> is null or empty.</exception>
        /// <exception cref="PepperXException">The token is not valid (401).</exception>
        public Task<TokenDetails> TokenDetailsAsync(string sessionToken, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(sessionToken)) throw new ArgumentNullException(nameof(sessionToken));
            return TokenRouteClient.DetailsAsync(_Http, _BaseUrl, sessionToken, token);
        }

        /// <summary>
        /// Describe the caller as this client authenticates, with any scheme, including its roles and effective grants
        /// (<c>GET /v1.0/whoami</c>).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Details.</returns>
        /// <exception cref="PepperXException">The client is not authenticated (401).</exception>
        public async Task<TokenDetails> WhoAmIAsync(CancellationToken token = default)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, Path(TokenRouteClient.WhoAmIPath)))
            {
                TokenDetails? details = await SendAsync<TokenDetails>(request, token).ConfigureAwait(false);
                return TokenRouteClient.Normalize(details ?? new TokenDetails());
            }
        }

        /// <summary>
        /// Revoke this client's managed session, if any, and forget its token (<c>DELETE /v1.0/token</c>).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public Task LogoutAsync(CancellationToken token = default)
        {
            if (_Auth == null) return Task.CompletedTask;
            return _Auth.SignOutAsync(token);
        }

        #endregion
    }
}
