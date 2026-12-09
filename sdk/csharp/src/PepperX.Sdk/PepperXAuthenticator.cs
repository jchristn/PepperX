namespace PepperX.Sdk
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Applies <see cref="PepperXAuthOptions"/> to outgoing requests and manages a session token: it signs in on first
    /// use, refreshes the token before it expires, and signs in again (when it holds credentials) once refresh can no
    /// longer extend the session. One instance may be shared by a REST client and a WebSocket client so they use the
    /// same session. Thread-safe.
    /// </summary>
    public sealed class PepperXAuthenticator : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// The options in use.
        /// </summary>
        public PepperXAuthOptions Options
        {
            get
            {
                return _Options;
            }
        }

        /// <summary>
        /// The current session token, or null before sign-in and in modes without one.
        /// </summary>
        public string? Token
        {
            get
            {
                lock (_StateLock)
                {
                    return _Token;
                }
            }
        }

        /// <summary>
        /// Expiry of <see cref="Token"/>, or null when unknown.
        /// </summary>
        public DateTime? TokenExpiresUtc
        {
            get
            {
                lock (_StateLock)
                {
                    return _ExpiresUtc;
                }
            }
        }

        /// <summary>
        /// Raised after a session token is issued or refreshed. Handlers must not block.
        /// </summary>
        public event EventHandler<TokenResponse>? TokenChanged;

        #endregion

        #region Private-Members

        private readonly PepperXAuthOptions _Options;
        private readonly HttpClient _Http;
        private readonly bool _OwnsHttp;
        private readonly string? _TokenBaseUrl;
        private readonly SemaphoreSlim _Gate = new SemaphoreSlim(1, 1);
        private readonly object _StateLock = new object();
        private string? _Token;
        private DateTime? _ExpiresUtc;
        private TimeSpan? _Lifetime;
        private bool _RefreshExhausted;
        private bool _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an authenticator. Session modes call the token routes at <see cref="PepperXAuthOptions.TokenBaseUrl"/>.
        /// </summary>
        /// <param name="options">Options.</param>
        /// <param name="httpClient">HTTP client for the token routes; null creates one, disposed with this instance.</param>
        /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
        /// <exception cref="ArgumentException">The options are incomplete for their mode.</exception>
        public PepperXAuthenticator(PepperXAuthOptions options, HttpClient? httpClient = null)
            : this(options, null, httpClient)
        {
        }

        /// <summary>
        /// Instantiate an authenticator whose token routes default to a REST client's base URL.
        /// </summary>
        /// <param name="options">Options.</param>
        /// <param name="defaultTokenBaseUrl">Base URL used when the options name none.</param>
        /// <param name="httpClient">HTTP client, or null to create one.</param>
        internal PepperXAuthenticator(PepperXAuthOptions options, string? defaultTokenBaseUrl, HttpClient? httpClient)
        {
            _Options = options ?? throw new ArgumentNullException(nameof(options));
            _Options.Validate();
            string? baseUrl = !String.IsNullOrEmpty(options.TokenBaseUrl) ? options.TokenBaseUrl : defaultTokenBaseUrl;
            _TokenBaseUrl = String.IsNullOrEmpty(baseUrl) ? null : baseUrl.TrimEnd('/');
            if (httpClient != null)
            {
                _Http = httpClient;
                _OwnsHttp = false;
            }
            else
            {
                _Http = new HttpClient { Timeout = TimeSpan.FromSeconds(100) };
                _OwnsHttp = true;
            }

            if (options.Mode == PepperXAuthModeEnum.SessionToken && !String.IsNullOrEmpty(options.Token))
            {
                _Token = options.Token;
                _ExpiresUtc = options.TokenExpiresUtc == null ? null : TokenRouteClient.AsUtc(options.TokenExpiresUtc.Value);
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The token to send now: signs in or refreshes first when needed. Null in modes without a token.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The token, or null.</returns>
        /// <exception cref="PepperXException">Sign-in or refresh failed.</exception>
        /// <exception cref="InvalidOperationException">The session ended and there are no credentials to sign in again.</exception>
        public async Task<string?> GetTokenAsync(CancellationToken token = default)
        {
            switch (_Options.Mode)
            {
                case PepperXAuthModeEnum.BearerToken:
                    return _Options.Token;
                case PepperXAuthModeEnum.SessionToken:
                    return await EnsureSessionAsync(token).ConfigureAwait(false);
                default:
                    return null;
            }
        }

        /// <summary>
        /// Sign in now with the configured email and password or access key and secret key, replacing any current token.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The issued token.</returns>
        /// <exception cref="InvalidOperationException">No sign-in credentials are configured.</exception>
        /// <exception cref="PepperXException">The server refused.</exception>
        public async Task<TokenResponse> SignInAsync(CancellationToken token = default)
        {
            await _Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                return await IssueLockedAsync(token).ConfigureAwait(false);
            }
            finally
            {
                _Gate.Release();
            }
        }

        /// <summary>
        /// Refresh the current session token now.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The new token.</returns>
        /// <exception cref="InvalidOperationException">There is no current token.</exception>
        /// <exception cref="PepperXException">The server refused.</exception>
        public async Task<TokenResponse> RefreshAsync(CancellationToken token = default)
        {
            await _Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                string? current = Token;
                if (current == null) throw new InvalidOperationException("There is no session token to refresh.");
                TokenResponse refreshed = await TokenRouteClient.RefreshAsync(_Http, RequireTokenBaseUrl(), current, token).ConfigureAwait(false);
                Store(refreshed, true);
                return refreshed;
            }
            finally
            {
                _Gate.Release();
            }
        }

        /// <summary>
        /// Revoke the current session (log out) and forget the token. Does nothing without a token. A later request
        /// signs in again when credentials are configured.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task SignOutAsync(CancellationToken token = default)
        {
            await _Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                string? current = Token;
                if (current == null) return;
                await TokenRouteClient.RevokeAsync(_Http, RequireTokenBaseUrl(), current, token).ConfigureAwait(false);
                Forget(current);
            }
            finally
            {
                _Gate.Release();
            }
        }

        /// <summary>
        /// Add authentication headers to a request. A signed request hashes the body when it is in memory (or a stream
        /// no larger than <see cref="PepperXAuthOptions.MaxHashedBodyBytes"/>).
        /// </summary>
        /// <param name="request">Request with an absolute URI.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
        /// <exception cref="ArgumentException">The request URI is not absolute.</exception>
        public async Task ApplyAsync(HttpRequestMessage request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (_Options.Mode == PepperXAuthModeEnum.None) return;
            if (request.RequestUri == null || !request.RequestUri.IsAbsoluteUri) throw new ArgumentException("The request URI must be absolute.", nameof(request));

            string contentSha256 = PepperXRequestSigner.UnsignedPayload;
            if (_Options.Mode == PepperXAuthModeEnum.SignedRequest) contentSha256 = await BodyHashAsync(request.Content, token).ConfigureAwait(false);
            Dictionary<string, string> headers = await HeadersAsync(request.Method.Method, request.RequestUri, contentSha256, token).ConfigureAwait(false);
            foreach (KeyValuePair<string, string> header in headers)
            {
                request.Headers.Remove(header.Key);
                request.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        /// <summary>
        /// The authentication headers for a request, for transports that set headers themselves (the WebSocket upgrade).
        /// </summary>
        /// <param name="method">Method.</param>
        /// <param name="uri">Absolute URI as sent.</param>
        /// <param name="contentSha256">Body hash for a signed request, or <see cref="PepperXRequestSigner.UnsignedPayload"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Header names and values; empty in <see cref="PepperXAuthModeEnum.None"/>.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public async Task<Dictionary<string, string>> HeadersAsync(string method, Uri uri, string contentSha256, CancellationToken token = default)
        {
            if (method == null) throw new ArgumentNullException(nameof(method));
            if (uri == null) throw new ArgumentNullException(nameof(uri));
            if (contentSha256 == null) throw new ArgumentNullException(nameof(contentSha256));

            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            switch (_Options.Mode)
            {
                case PepperXAuthModeEnum.BearerToken:
                case PepperXAuthModeEnum.SessionToken:
                    string? sessionToken = await GetTokenAsync(token).ConfigureAwait(false);
                    if (sessionToken != null)
                    {
                        if (_Options.UseXTokenHeader) headers["x-token"] = sessionToken;
                        else headers["Authorization"] = "Bearer " + sessionToken;
                    }

                    break;
                case PepperXAuthModeEnum.AccessKey:
                    headers["x-access-key"] = _Options.AccessKey!;
                    headers["x-secret-key"] = _Options.SecretKey!;
                    break;
                case PepperXAuthModeEnum.SignedRequest:
                    string host = _Options.SigningHost ?? uri.Host;
                    Dictionary<string, string> signed = PepperXRequestSigner.SignatureHeaders(method, uri.PathAndQuery, host, _Options.AccessKey!, _Options.SecretKey!, _Options.TenantId!, contentSha256);
                    foreach (KeyValuePair<string, string> pair in signed) headers[pair.Key] = pair.Value;
                    break;
                default:
                    return headers;
            }

            if (!String.IsNullOrEmpty(_Options.TenantId)) headers["x-tenant-guid"] = _Options.TenantId;
            return headers;
        }

        /// <summary>
        /// Tell the authenticator the server rejected a token (a 401), so the next request signs in again instead of
        /// sending it. Only acts when the token is still the current one.
        /// </summary>
        /// <param name="rejectedToken">The token that was rejected, or null for the current one.</param>
        public void Invalidate(string? rejectedToken = null)
        {
            if (_Options.Mode != PepperXAuthModeEnum.SessionToken) return;
            lock (_StateLock)
            {
                if (_Token == null) return;
                if (rejectedToken != null && !String.Equals(rejectedToken, _Token, StringComparison.Ordinal)) return;
                if (!_Options.HasLogin && !_Options.HasKeys) return;
                _Token = null;
                _ExpiresUtc = null;
            }
        }

        /// <summary>
        /// Dispose the authenticator, releasing the HTTP client when it created one.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            if (_OwnsHttp) _Http.Dispose();
            _Gate.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task<string?> EnsureSessionAsync(CancellationToken token)
        {
            string? fresh = FreshToken();
            if (fresh != null) return fresh;

            await _Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                fresh = FreshToken();
                if (fresh != null) return fresh;

                DateTime now = DateTime.UtcNow;
                string? current;
                DateTime? expires;
                bool exhausted;
                lock (_StateLock)
                {
                    current = _Token;
                    expires = _ExpiresUtc;
                    exhausted = _RefreshExhausted;
                }

                bool alive = current != null && (expires == null || expires.Value > now);
                if (alive && !exhausted)
                {
                    try
                    {
                        TokenResponse refreshed = await TokenRouteClient.RefreshAsync(_Http, RequireTokenBaseUrl(), current!, token).ConfigureAwait(false);
                        Store(refreshed, true);
                        if (FreshToken() != null) return refreshed.Token;
                        current = refreshed.Token;
                    }
                    catch (PepperXException e) when (e.StatusCode == 401)
                    {
                        alive = false;
                    }
                }

                if (_Options.HasLogin || _Options.HasKeys)
                {
                    TokenResponse issued = await IssueLockedAsync(token).ConfigureAwait(false);
                    return issued.Token;
                }

                if (alive && current != null) return current;
                throw new InvalidOperationException("The session token expired and no credentials are configured to sign in again.");
            }
            finally
            {
                _Gate.Release();
            }
        }

        private string? FreshToken()
        {
            lock (_StateLock)
            {
                if (_Token == null) return null;
                if (_ExpiresUtc == null) return _Token;
                DateTime now = DateTime.UtcNow;
                TimeSpan margin = _Options.RefreshBeforeExpiry;
                if (_Lifetime != null)
                {
                    TimeSpan half = TimeSpan.FromTicks(_Lifetime.Value.Ticks / 2);
                    if (half < margin) margin = half;
                }

                if (_ExpiresUtc.Value - now > margin) return _Token;
                if (_RefreshExhausted && !_Options.HasLogin && !_Options.HasKeys && _ExpiresUtc.Value > now) return _Token;
                return null;
            }
        }

        private async Task<TokenResponse> IssueLockedAsync(CancellationToken token)
        {
            TokenResponse issued;
            if (_Options.HasLogin)
            {
                issued = await TokenRouteClient.IssueWithPasswordAsync(_Http, RequireTokenBaseUrl(), _Options.Email!, _Options.Password!, _Options.TenantId, token).ConfigureAwait(false);
            }
            else if (_Options.HasKeys)
            {
                issued = await TokenRouteClient.IssueWithKeysAsync(_Http, RequireTokenBaseUrl(), _Options.AccessKey!, _Options.SecretKey!, _Options.TenantId, token).ConfigureAwait(false);
            }
            else
            {
                throw new InvalidOperationException("No email and password or access key and secret key are configured to sign in.");
            }

            Store(issued, false);
            return issued;
        }

        private void Store(TokenResponse issued, bool refreshed)
        {
            lock (_StateLock)
            {
                DateTime now = DateTime.UtcNow;
                if (refreshed)
                {
                    // Refresh never passes the session's maximum lifetime; once it stops extending the expiry, signing in
                    // again (when credentials are configured) is the only way to keep going.
                    _RefreshExhausted = _ExpiresUtc != null && issued.ExpiresUtc <= _ExpiresUtc.Value.AddSeconds(1);
                    if (_Lifetime == null && !_RefreshExhausted) _Lifetime = issued.ExpiresUtc - now;
                }
                else
                {
                    _RefreshExhausted = false;
                    _Lifetime = issued.ExpiresUtc - now;
                }

                _Token = issued.Token;
                _ExpiresUtc = issued.ExpiresUtc;
            }

            EventHandler<TokenResponse>? handler = TokenChanged;
            if (handler != null)
            {
                try
                {
                    handler(this, issued);
                }
                catch (Exception)
                {
                    // A subscriber's failure must not fail the request that refreshed the token.
                }
            }
        }

        private void Forget(string revoked)
        {
            lock (_StateLock)
            {
                if (!String.Equals(_Token, revoked, StringComparison.Ordinal)) return;
                _Token = null;
                _ExpiresUtc = null;
                _Lifetime = null;
                _RefreshExhausted = false;
            }
        }

        private string RequireTokenBaseUrl()
        {
            if (_TokenBaseUrl == null) throw new InvalidOperationException("Set PepperXAuthOptions.TokenBaseUrl to Warden's REST data port to issue or refresh session tokens.");
            return _TokenBaseUrl;
        }

        private async Task<string> BodyHashAsync(HttpContent? content, CancellationToken token)
        {
            if (content == null) return PepperXRequestSigner.EmptySha256;
            if (!_Options.SignPayload) return PepperXRequestSigner.UnsignedPayload;

            bool inMemory = content is ByteArrayContent || content is ReadOnlyMemoryContent;
            if (!inMemory)
            {
                long? length = content.Headers.ContentLength;
                if (length == null || length.Value > _Options.MaxHashedBodyBytes) return PepperXRequestSigner.UnsignedPayload;
            }

            // Buffering keeps the content sendable: HttpContent serves later reads from the buffer.
            await content.LoadIntoBufferAsync(token).ConfigureAwait(false);
            using (MemoryStream copy = new MemoryStream())
            {
                await content.CopyToAsync(copy, token).ConfigureAwait(false);
                return PepperXRequestSigner.Sha256Hex(copy.ToArray());
            }
        }

        #endregion
    }
}
