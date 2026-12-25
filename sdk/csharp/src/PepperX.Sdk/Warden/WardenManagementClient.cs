namespace PepperX.Sdk.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Net.Http;
    using System.Runtime.CompilerServices;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Client for PepperX.Warden's management API (its own port, 9000 by default): accounts, administrators, tenants and
    /// their users, credentials, sessions, roles, permissions, and assignments, audit, request history, the container
    /// registry, settings, and the tenant and user nuke APIs. Authenticate with <see cref="PepperXAuthOptions"/> (for
    /// example <see cref="PepperXAuthOptions.FromLogin"/> for an administrator, with no tenant), a shared
    /// <see cref="PepperXAuthenticator"/>, or an admin API key (<see cref="WithApiKey"/>). Session tokens are issued and
    /// refreshed against the management base URL unless <see cref="PepperXAuthOptions.TokenBaseUrl"/> says otherwise.
    /// This type is thread-safe and intended to be created once and reused.
    /// </summary>
    public sealed class WardenManagementClient : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Management base URL.
        /// </summary>
        public string BaseUrl
        {
            get
            {
                return _Transport.BaseUrl;
            }
        }

        /// <summary>
        /// The authenticator applied to every request, or null (no credentials, or an admin API key).
        /// </summary>
        public PepperXAuthenticator? Authenticator
        {
            get
            {
                return _Transport.Auth;
            }
        }

        /// <summary>
        /// Accounts (<c>/v1.0/accounts</c>), for system administrators.
        /// </summary>
        public WardenCollection<WardenAccount, WardenAccountRequest> Accounts { get; }

        /// <summary>
        /// Account-level administrators (<c>/v1.0/admins</c>), for system administrators.
        /// </summary>
        public WardenCollection<WardenAdministrator, WardenAdministratorRequest> Administrators { get; }

        /// <summary>
        /// Tenants (<c>/v1.0/tenants</c>), with the tenant nuke.
        /// </summary>
        public WardenTenantCollection Tenants { get; }

        /// <summary>
        /// System-wide audit records (<c>/v1.0/audit</c>), for system administrators.
        /// </summary>
        public WardenAuditCollection Audit { get; }

        /// <summary>
        /// Request history (<c>/v1.0/api/request-history</c>).
        /// </summary>
        public WardenRequestHistoryCollection RequestHistory { get; }

        #endregion

        #region Private-Members

        private readonly WardenTransport _Transport;
        private readonly bool _OwnsHttp;
        private readonly bool _OwnsAuth;
        private bool _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a client.
        /// </summary>
        /// <param name="baseUrl">Management base URL, for example <c>http://127.0.0.1:9000</c>.</param>
        /// <param name="auth">Authentication options; null or <see cref="PepperXAuthModeEnum.None"/> sends no credentials.</param>
        /// <param name="timeout">Request timeout. Default 100 seconds.</param>
        /// <exception cref="ArgumentNullException"><paramref name="baseUrl"/> is null or empty.</exception>
        /// <exception cref="ArgumentException">The options are incomplete for their mode.</exception>
        public WardenManagementClient(string baseUrl, PepperXAuthOptions? auth = null, TimeSpan? timeout = null)
            : this(Normalize(baseUrl), new HttpClient { Timeout = timeout ?? TimeSpan.FromSeconds(100) }, true, auth, null, null)
        {
        }

        /// <summary>
        /// Instantiate a client that uses a shared authenticator, which this instance does not dispose.
        /// </summary>
        /// <param name="baseUrl">Management base URL.</param>
        /// <param name="authenticator">Authenticator.</param>
        /// <param name="timeout">Request timeout. Default 100 seconds.</param>
        /// <exception cref="ArgumentNullException">An argument is null or empty.</exception>
        public WardenManagementClient(string baseUrl, PepperXAuthenticator authenticator, TimeSpan? timeout = null)
            : this(Normalize(baseUrl), new HttpClient { Timeout = timeout ?? TimeSpan.FromSeconds(100) }, true, null, authenticator ?? throw new ArgumentNullException(nameof(authenticator)), null)
        {
        }

        /// <summary>
        /// Instantiate a client over a caller-supplied <see cref="HttpClient"/>, which this instance does not dispose.
        /// </summary>
        /// <param name="baseUrl">Management base URL.</param>
        /// <param name="httpClient">HTTP client.</param>
        /// <param name="auth">Authentication options; null or <see cref="PepperXAuthModeEnum.None"/> sends no credentials.</param>
        /// <exception cref="ArgumentNullException"><paramref name="baseUrl"/> or <paramref name="httpClient"/> is null.</exception>
        /// <exception cref="ArgumentException">The options are incomplete for their mode.</exception>
        public WardenManagementClient(string baseUrl, HttpClient httpClient, PepperXAuthOptions? auth = null)
            : this(Normalize(baseUrl), httpClient ?? throw new ArgumentNullException(nameof(httpClient)), false, auth, null, null)
        {
        }

        private WardenManagementClient(string baseUrl, HttpClient http, bool ownsHttp, PepperXAuthOptions? auth, PepperXAuthenticator? shared, string? apiKey)
        {
            PepperXAuthenticator? authenticator = shared;
            bool ownsAuth = false;
            if (authenticator == null && auth != null && auth.Mode != PepperXAuthModeEnum.None)
            {
                authenticator = new PepperXAuthenticator(auth, baseUrl, http);
                ownsAuth = true;
            }

            _Transport = new WardenTransport(baseUrl, http, authenticator, apiKey);
            _OwnsHttp = ownsHttp;
            _OwnsAuth = ownsAuth;
            Accounts = new WardenCollection<WardenAccount, WardenAccountRequest>(_Transport, "/v1.0/accounts");
            Administrators = new WardenCollection<WardenAdministrator, WardenAdministratorRequest>(_Transport, "/v1.0/admins");
            Tenants = new WardenTenantCollection(_Transport);
            Audit = new WardenAuditCollection(_Transport, "/v1.0/audit");
            RequestHistory = new WardenRequestHistoryCollection(_Transport);
        }

        /// <summary>
        /// Instantiate a client that authenticates with an admin API key (<c>x-api-key</c>, one of
        /// <c>Auth.AdminApiKeys</c>). Admin API keys act as a system administrator and work on the management port only.
        /// </summary>
        /// <param name="baseUrl">Management base URL.</param>
        /// <param name="apiKey">Admin API key.</param>
        /// <param name="timeout">Request timeout. Default 100 seconds.</param>
        /// <returns>The client.</returns>
        /// <exception cref="ArgumentNullException">An argument is null or empty.</exception>
        public static WardenManagementClient WithApiKey(string baseUrl, string apiKey, TimeSpan? timeout = null)
        {
            if (String.IsNullOrEmpty(apiKey)) throw new ArgumentNullException(nameof(apiKey));
            return new WardenManagementClient(Normalize(baseUrl), new HttpClient { Timeout = timeout ?? TimeSpan.FromSeconds(100) }, true, null, null, apiKey);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The collections of one tenant. Sends no request.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <returns>The tenant scope.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="tenantId"/> is null or empty.</exception>
        public WardenTenantScope Tenant(string tenantId)
        {
            return new WardenTenantScope(_Transport, tenantId);
        }

        /// <summary>
        /// Warden's health (no credentials needed).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The health answer.</returns>
        /// <exception cref="WardenException">Warden answered with an error.</exception>
        public async Task<WardenHealth> HealthAsync(CancellationToken token = default)
        {
            WardenReply reply = await GetUnauthenticatedAsync("/v1.0/api/health", token).ConfigureAwait(false);
            WardenTransport.EnsureSuccess(reply);
            return WardenJson.Deserialize<WardenHealth>(reply.Body) ?? new WardenHealth();
        }

        /// <summary>
        /// Warden's readiness (no credentials needed). Returned for both 200 (ready) and 503 (not ready).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The readiness answer.</returns>
        /// <exception cref="WardenException">Warden answered with an error other than 503.</exception>
        public async Task<WardenReadiness> ReadyAsync(CancellationToken token = default)
        {
            WardenReply reply = await GetUnauthenticatedAsync("/v1.0/api/ready", token).ConfigureAwait(false);
            if (reply.StatusCode != 503) WardenTransport.EnsureSuccess(reply);
            WardenReadiness? readiness = null;
            try
            {
                readiness = WardenJson.Deserialize<WardenReadiness>(reply.Body);
            }
            catch (JsonException)
            {
                if (reply.StatusCode == 503) throw WardenTransport.ToException(reply);
                throw;
            }

            return readiness ?? new WardenReadiness();
        }

        /// <summary>
        /// The management API's OpenAPI document.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The document.</returns>
        /// <exception cref="WardenException">Warden answered with an error.</exception>
        public async Task<JsonElement> OpenApiAsync(CancellationToken token = default)
        {
            WardenReply reply = await GetUnauthenticatedAsync("/openapi.json", token).ConfigureAwait(false);
            WardenTransport.EnsureSuccess(reply);
            using (JsonDocument doc = JsonDocument.Parse(reply.Body))
            {
                return doc.RootElement.Clone();
            }
        }

        /// <summary>
        /// Issue a session token with an email and password (<c>POST /v1.0/token</c>). Leave the tenant null for an
        /// administrator.
        /// </summary>
        /// <param name="email">Email.</param>
        /// <param name="password">Password.</param>
        /// <param name="tenantId">Tenant ID for a tenant user, or null for an administrator.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The token.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="email"/> or <paramref name="password"/> is null or empty.</exception>
        /// <exception cref="PepperXException">Warden refused the request.</exception>
        public Task<TokenResponse> IssueTokenAsync(string email, string password, string? tenantId = null, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(email)) throw new ArgumentNullException(nameof(email));
            if (String.IsNullOrEmpty(password)) throw new ArgumentNullException(nameof(password));
            return TokenRouteClient.IssueWithPasswordAsync(_Transport.Http, BaseUrl, email, password, tenantId, token);
        }

        /// <summary>
        /// Exchange a credential's access key and secret key for a session token.
        /// </summary>
        /// <param name="accessKey">Access key.</param>
        /// <param name="secretKey">Secret key.</param>
        /// <param name="tenantId">Tenant ID, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The token.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="accessKey"/> or <paramref name="secretKey"/> is null or empty.</exception>
        /// <exception cref="PepperXException">Warden refused the request.</exception>
        public Task<TokenResponse> IssueCredentialTokenAsync(string accessKey, string secretKey, string? tenantId = null, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(accessKey)) throw new ArgumentNullException(nameof(accessKey));
            if (String.IsNullOrEmpty(secretKey)) throw new ArgumentNullException(nameof(secretKey));
            return TokenRouteClient.IssueWithKeysAsync(_Transport.Http, BaseUrl, accessKey, secretKey, tenantId, token);
        }

        /// <summary>
        /// Refresh a session token. The old token stops working.
        /// </summary>
        /// <param name="sessionToken">Token to refresh.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The new token.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="sessionToken"/> is null or empty.</exception>
        /// <exception cref="PepperXException">Warden refused the request.</exception>
        public Task<TokenResponse> RefreshTokenAsync(string sessionToken, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(sessionToken)) throw new ArgumentNullException(nameof(sessionToken));
            return TokenRouteClient.RefreshAsync(_Transport.Http, BaseUrl, sessionToken, token);
        }

        /// <summary>
        /// Revoke a session token.
        /// </summary>
        /// <param name="sessionToken">Token to revoke.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="sessionToken"/> is null or empty.</exception>
        /// <exception cref="PepperXException">Warden refused the request.</exception>
        public Task RevokeTokenAsync(string sessionToken, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(sessionToken)) throw new ArgumentNullException(nameof(sessionToken));
            return TokenRouteClient.RevokeAsync(_Transport.Http, BaseUrl, sessionToken, token);
        }

        /// <summary>
        /// Whether a session token is valid.
        /// </summary>
        /// <param name="sessionToken">Token.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when valid, false when Warden answers 401.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="sessionToken"/> is null or empty.</exception>
        /// <exception cref="PepperXException">Warden answered with another error.</exception>
        public Task<bool> ValidateTokenAsync(string sessionToken, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(sessionToken)) throw new ArgumentNullException(nameof(sessionToken));
            return TokenRouteClient.ValidateAsync(_Transport.Http, BaseUrl, sessionToken, token);
        }

        /// <summary>
        /// A session token's details.
        /// </summary>
        /// <param name="sessionToken">Token.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The details.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="sessionToken"/> is null or empty.</exception>
        /// <exception cref="PepperXException">Warden refused the request.</exception>
        public Task<TokenDetails> TokenDetailsAsync(string sessionToken, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(sessionToken)) throw new ArgumentNullException(nameof(sessionToken));
            return TokenRouteClient.DetailsAsync(_Transport.Http, BaseUrl, sessionToken, token);
        }

        /// <summary>
        /// The calling principal: type, IDs, tenant, the <see cref="TokenDetails.IsAdmin"/> and
        /// <see cref="TokenDetails.IsTenantAdmin"/> flags, roles, and permissions.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The principal.</returns>
        /// <exception cref="WardenException">Warden refused the request.</exception>
        public async Task<TokenDetails> WhoAmIAsync(CancellationToken token = default)
        {
            WardenReply reply = await _Transport.SendCoreAsync(HttpMethod.Get, "/v1.0/whoami", null, token).ConfigureAwait(false);
            WardenTransport.EnsureSuccess(reply);
            TokenDetails? details = JsonSerializer.Deserialize<TokenDetails>(reply.Body, SdkJson.Options);
            return TokenRouteClient.Normalize(details ?? new TokenDetails());
        }

        /// <summary>
        /// Revoke the managed session (if any) and forget it. Does nothing without an authenticator.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="PepperXException">Warden refused the request.</exception>
        public Task LogoutAsync(CancellationToken token = default)
        {
            if (_Transport.Auth == null) return Task.CompletedTask;
            return _Transport.Auth.SignOutAsync(token);
        }

        /// <summary>
        /// Which tenants may choose a protection policy (system administrators).
        /// </summary>
        /// <param name="policyId">Policy.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The publication.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="policyId"/> is null or empty.</exception>
        /// <exception cref="WardenException">Warden refused the request.</exception>
        public Task<WardenProtectionPolicyPublication> ReadPolicyPublicationAsync(string policyId, CancellationToken token = default)
        {
            return _Transport.SendAsync<WardenProtectionPolicyPublication>(HttpMethod.Get, PublicationPath(policyId), null, token);
        }

        /// <summary>
        /// Replace which tenants may choose a protection policy (system administrators). Containers that follow the
        /// policy keep it.
        /// </summary>
        /// <param name="policyId">Policy.</param>
        /// <param name="request">What to set.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The publication.</returns>
        /// <exception cref="ArgumentNullException">An argument is null or empty.</exception>
        /// <exception cref="WardenException">Warden refused the request.</exception>
        public Task<WardenProtectionPolicyPublication> PublishPolicyAsync(string policyId, WardenProtectionPolicyPublicationRequest request, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            return _Transport.SendAsync<WardenProtectionPolicyPublication>(HttpMethod.Put, PublicationPath(policyId), request, token);
        }

        /// <summary>
        /// One page of container reconciler findings (system administrators).
        /// </summary>
        /// <param name="query">Paging and search, or null.</param>
        /// <param name="refresh">Run a reconcile pass first.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The page.</returns>
        /// <exception cref="WardenException">Warden refused the request.</exception>
        public Task<WardenEnumerationResult<WardenReconcileFinding>> ListContainerFindingsAsync(WardenEnumerationQuery? query = null, bool refresh = false, CancellationToken token = default)
        {
            List<KeyValuePair<string, string>> parameters = FindingParameters(query ?? new WardenEnumerationQuery(), refresh, null);
            return _Transport.SendAsync<WardenEnumerationResult<WardenReconcileFinding>>(HttpMethod.Get, "/v1.0/containers/findings" + WardenTransport.Query(parameters), null, token);
        }

        /// <summary>
        /// Every container reconciler finding, following continuation tokens.
        /// </summary>
        /// <param name="query">Page size and search, or null.</param>
        /// <param name="refresh">Run a reconcile pass before the first page.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The findings.</returns>
        /// <exception cref="WardenException">Warden refused a request.</exception>
        public async IAsyncEnumerable<WardenReconcileFinding> AllContainerFindingsAsync(WardenEnumerationQuery? query = null, bool refresh = false, [EnumeratorCancellation] CancellationToken token = default)
        {
            WardenEnumerationQuery source = query ?? new WardenEnumerationQuery();
            string? continuation = source.ContinuationToken;
            bool first = true;
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            while (true)
            {
                List<KeyValuePair<string, string>> parameters = FindingParameters(source, first && refresh, continuation);
                if (!first) parameters.RemoveAll(p => p.Key == "skip");
                WardenEnumerationResult<WardenReconcileFinding> page = await _Transport.SendAsync<WardenEnumerationResult<WardenReconcileFinding>>(HttpMethod.Get, "/v1.0/containers/findings" + WardenTransport.Query(parameters), null, token).ConfigureAwait(false);
                foreach (WardenReconcileFinding finding in page.Objects) yield return finding;
                if (page.EndOfResults || page.Objects.Count == 0 || String.IsNullOrEmpty(page.ContinuationToken) || !seen.Add(page.ContinuationToken)) yield break;
                continuation = page.ContinuationToken;
                first = false;
            }
        }

        /// <summary>
        /// Warden's settings, with secrets masked and environment overrides marked.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The settings document.</returns>
        /// <exception cref="WardenException">Warden refused the request.</exception>
        public async Task<JsonElement> GetSettingsAsync(CancellationToken token = default)
        {
            WardenReply reply = await _Transport.SendCoreAsync(HttpMethod.Get, "/v1.0/settings", null, token).ConfigureAwait(false);
            WardenTransport.EnsureSuccess(reply);
            using (JsonDocument doc = JsonDocument.Parse(reply.Body))
            {
                return doc.RootElement.Clone();
            }
        }

        /// <summary>
        /// Update Warden's settings. Send only the sections and fields to change (camelCase, as
        /// <see cref="GetSettingsAsync"/> returns them); a masked secret sent back unchanged is ignored.
        /// </summary>
        /// <param name="partial">The fields to change, for example an anonymous object or a <see cref="JsonElement"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What applied live, what needs a restart, warnings, and whether the file was written.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="partial"/> is null.</exception>
        /// <exception cref="WardenException">Warden refused the update (400 carries per-field errors in <see cref="WardenException.Details"/>).</exception>
        public Task<WardenSettingsUpdateResult> UpdateSettingsAsync(object partial, CancellationToken token = default)
        {
            if (partial == null) throw new ArgumentNullException(nameof(partial));
            return _Transport.SendAsync<WardenSettingsUpdateResult>(HttpMethod.Put, "/v1.0/settings", partial, token);
        }

        /// <summary>
        /// The S3 data plane's settings, <c>dataPlane.s3Protocol</c> from <c>GET /v1.0/settings</c>.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The settings; every property null when Warden reports no S3 section.</returns>
        /// <exception cref="WardenException">Warden refused the request.</exception>
        public async Task<WardenS3ProtocolSettings> GetS3ProtocolSettingsAsync(CancellationToken token = default)
        {
            JsonElement settings = await GetSettingsAsync(token).ConfigureAwait(false);
            if (settings.ValueKind == JsonValueKind.Object
                && settings.TryGetProperty("dataPlane", out JsonElement dataPlane)
                && dataPlane.ValueKind == JsonValueKind.Object
                && dataPlane.TryGetProperty("s3Protocol", out JsonElement s3)
                && s3.ValueKind == JsonValueKind.Object)
            {
                return s3.Deserialize<WardenS3ProtocolSettings>(WardenJson.Options) ?? new WardenS3ProtocolSettings();
            }

            return new WardenS3ProtocolSettings();
        }

        /// <summary>
        /// Update the S3 data plane's settings: <c>PUT /v1.0/settings</c> with
        /// <c>{"dataPlane":{"s3Protocol":{...}}}</c> carrying only the properties that are not null. The section applies
        /// live.
        /// </summary>
        /// <param name="settings">The fields to change.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What applied live, what needs a restart, warnings, and whether the file was written.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        /// <exception cref="WardenException">Warden refused the update: <c>400 InvalidSettings</c> names each bad field in
        /// <see cref="WardenException.FieldErrors"/> (for example <c>DataPlane.S3Protocol.BaseDomains</c>).</exception>
        public Task<WardenSettingsUpdateResult> UpdateS3ProtocolSettingsAsync(WardenS3ProtocolSettings settings, CancellationToken token = default)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            Dictionary<string, object> body = new Dictionary<string, object>
            {
                { "dataPlane", new Dictionary<string, object> { { "s3Protocol", settings } } }
            };
            return UpdateSettingsAsync(body, token);
        }

        /// <summary>
        /// The file-protocol settings, <c>files</c> from <c>GET /v1.0/settings</c>.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The settings; every property null when Warden reports no files section.</returns>
        /// <exception cref="WardenException">Warden refused the request.</exception>
        public async Task<WardenFilesSettings> GetFilesSettingsAsync(CancellationToken token = default)
        {
            JsonElement settings = await GetSettingsAsync(token).ConfigureAwait(false);
            if (settings.ValueKind == JsonValueKind.Object
                && settings.TryGetProperty("files", out JsonElement files)
                && files.ValueKind == JsonValueKind.Object)
            {
                return files.Deserialize<WardenFilesSettings>(WardenJson.Options) ?? new WardenFilesSettings();
            }

            return new WardenFilesSettings();
        }

        /// <summary>
        /// Update the file-protocol settings: <c>PUT /v1.0/settings</c> with <c>{"files":{...}}</c> carrying only the
        /// properties that are not null. The section applies live.
        /// </summary>
        /// <param name="settings">The fields to change.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What applied live, what needs a restart, warnings, and whether the file was written.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        /// <exception cref="WardenException">Warden refused the update: <c>400 InvalidSettings</c> names each bad field in
        /// <see cref="WardenException.FieldErrors"/>.</exception>
        public Task<WardenSettingsUpdateResult> UpdateFilesSettingsAsync(WardenFilesSettings settings, CancellationToken token = default)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            Dictionary<string, object> body = new Dictionary<string, object>
            {
                { "files", settings }
            };
            return UpdateSettingsAsync(body, token);
        }

        /// <summary>
        /// The NFS listener's settings, <c>dataPlane.nfs</c> from <c>GET /v1.0/settings</c>.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The settings; every property null when Warden reports no NFS section.</returns>
        /// <exception cref="WardenException">Warden refused the request.</exception>
        public async Task<WardenNfsListenerSettings> GetNfsListenerSettingsAsync(CancellationToken token = default)
        {
            JsonElement settings = await GetSettingsAsync(token).ConfigureAwait(false);
            if (settings.ValueKind == JsonValueKind.Object
                && settings.TryGetProperty("dataPlane", out JsonElement dataPlane)
                && dataPlane.ValueKind == JsonValueKind.Object
                && dataPlane.TryGetProperty("nfs", out JsonElement nfs)
                && nfs.ValueKind == JsonValueKind.Object)
            {
                return nfs.Deserialize<WardenNfsListenerSettings>(WardenJson.Options) ?? new WardenNfsListenerSettings();
            }

            return new WardenNfsListenerSettings();
        }

        /// <summary>
        /// Update the NFS listener's settings: <c>PUT /v1.0/settings</c> with <c>{"dataPlane":{"nfs":{...}}}</c> carrying
        /// only the properties that are not null. Changes need a restart, except
        /// <see cref="WardenNfsListenerSettings.ServerHostnames"/>, which applies live.
        /// </summary>
        /// <param name="settings">The fields to change.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What applied live, what needs a restart, warnings, and whether the file was written.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        /// <exception cref="WardenException">Warden refused the update: <c>400 InvalidSettings</c> names each bad field in
        /// <see cref="WardenException.FieldErrors"/>.</exception>
        public Task<WardenSettingsUpdateResult> UpdateNfsListenerSettingsAsync(WardenNfsListenerSettings settings, CancellationToken token = default)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            Dictionary<string, object> body = new Dictionary<string, object>
            {
                { "dataPlane", new Dictionary<string, object> { { "nfs", settings } } }
            };
            return UpdateSettingsAsync(body, token);
        }

        /// <summary>
        /// The SMB listener's settings, <c>dataPlane.smb</c> from <c>GET /v1.0/settings</c>.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The settings; every property null when Warden reports no SMB section.</returns>
        /// <exception cref="WardenException">Warden refused the request.</exception>
        public async Task<WardenSmbListenerSettings> GetSmbListenerSettingsAsync(CancellationToken token = default)
        {
            JsonElement settings = await GetSettingsAsync(token).ConfigureAwait(false);
            if (settings.ValueKind == JsonValueKind.Object
                && settings.TryGetProperty("dataPlane", out JsonElement dataPlane)
                && dataPlane.ValueKind == JsonValueKind.Object
                && dataPlane.TryGetProperty("smb", out JsonElement smb)
                && smb.ValueKind == JsonValueKind.Object)
            {
                return smb.Deserialize<WardenSmbListenerSettings>(WardenJson.Options) ?? new WardenSmbListenerSettings();
            }

            return new WardenSmbListenerSettings();
        }

        /// <summary>
        /// Update the SMB listener's settings: <c>PUT /v1.0/settings</c> with <c>{"dataPlane":{"smb":{...}}}</c> carrying
        /// only the properties that are not null. Changes need a restart, except
        /// <see cref="WardenSmbListenerSettings.ServerHostnames"/>, which applies live.
        /// </summary>
        /// <param name="settings">The fields to change.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What applied live, what needs a restart, warnings, and whether the file was written.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        /// <exception cref="WardenException">Warden refused the update: <c>400 InvalidSettings</c> names each bad field in
        /// <see cref="WardenException.FieldErrors"/>.</exception>
        public Task<WardenSettingsUpdateResult> UpdateSmbListenerSettingsAsync(WardenSmbListenerSettings settings, CancellationToken token = default)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            Dictionary<string, object> body = new Dictionary<string, object>
            {
                { "dataPlane", new Dictionary<string, object> { { "smb", settings } } }
            };
            return UpdateSettingsAsync(body, token);
        }

        /// <summary>
        /// The settings fields an environment variable overrides (<c>overriddenFields</c> from <c>GET /v1.0/settings</c>,
        /// for example <c>DataPlane.S3Protocol.BaseDomains</c> when <c>PEPPERX_WARDEN_S3_BASE_DOMAINS</c> is set). A saved
        /// value for one of them is used only once the variable is removed.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The overridden fields. Never null.</returns>
        /// <exception cref="WardenException">Warden refused the request.</exception>
        public async Task<List<string>> GetOverriddenFieldsAsync(CancellationToken token = default)
        {
            JsonElement settings = await GetSettingsAsync(token).ConfigureAwait(false);
            List<string> fields = new List<string>();
            if (settings.ValueKind == JsonValueKind.Object
                && settings.TryGetProperty("overriddenFields", out JsonElement overridden)
                && overridden.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement field in overridden.EnumerateArray())
                {
                    if (field.ValueKind == JsonValueKind.String) fields.Add(field.GetString()!);
                }
            }

            return fields;
        }

        /// <summary>
        /// Ask Warden to restart: it drains, then exits with its restart code so the supervisor starts it again.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="WardenException">Warden refused the request.</exception>
        public Task RestartAsync(CancellationToken token = default)
        {
            return _Transport.SendNoContentAsync(HttpMethod.Post, "/v1.0/restart", null, token);
        }

        /// <summary>
        /// Dispose of the client and, when owned, its HTTP client and authenticator.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            if (_OwnsAuth) _Transport.Auth!.Dispose();
            if (_OwnsHttp) _Transport.Http.Dispose();
        }

        #endregion

        #region Private-Methods

        private static string Normalize(string baseUrl)
        {
            if (String.IsNullOrEmpty(baseUrl)) throw new ArgumentNullException(nameof(baseUrl));
            return baseUrl.TrimEnd('/');
        }

        private async Task<WardenReply> GetUnauthenticatedAsync(string path, CancellationToken token)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, BaseUrl + path))
            using (HttpResponseMessage response = await _Transport.Http.SendAsync(request, token).ConfigureAwait(false))
            {
                string body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                return new WardenReply((int)response.StatusCode, body, null);
            }
        }

        private static string PublicationPath(string policyId)
        {
            if (String.IsNullOrEmpty(policyId)) throw new ArgumentNullException(nameof(policyId));
            return "/v1.0/protection-policies/" + WardenTransport.Escape(policyId) + "/publication";
        }

        private static List<KeyValuePair<string, string>> FindingParameters(WardenEnumerationQuery query, bool refresh, string? continuation)
        {
            List<KeyValuePair<string, string>> parameters = new List<KeyValuePair<string, string>>();
            if (query.MaxResults != null) parameters.Add(new KeyValuePair<string, string>("maxResults", query.MaxResults.Value.ToString(CultureInfo.InvariantCulture)));
            if (query.Skip != null) parameters.Add(new KeyValuePair<string, string>("skip", query.Skip.Value.ToString(CultureInfo.InvariantCulture)));
            string? next = continuation ?? query.ContinuationToken;
            if (!String.IsNullOrEmpty(next)) parameters.Add(new KeyValuePair<string, string>("continuationToken", next));
            if (query.Ordering != null) parameters.Add(new KeyValuePair<string, string>("ordering", WardenJson.EnumText(query.Ordering.Value)));
            if (!String.IsNullOrEmpty(query.Search)) parameters.Add(new KeyValuePair<string, string>("search", query.Search));
            if (refresh) parameters.Add(new KeyValuePair<string, string>("refresh", "true"));
            return parameters;
        }

        #endregion
    }
}
