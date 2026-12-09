namespace PepperX.Sdk
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Http;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Raw calls to PepperX.Warden's token routes (<c>/v1.0/token</c>, <c>/v1.0/token/refresh</c>,
    /// <c>/v1.0/token/details</c>), served on the REST data port and the management port.
    /// </summary>
    internal static class TokenRouteClient
    {
        #region Internal-Members

        /// <summary>
        /// <c>/v1.0/token</c>.
        /// </summary>
        internal const string TokenPath = "/v1.0/token";

        /// <summary>
        /// <c>/v1.0/token/refresh</c>.
        /// </summary>
        internal const string RefreshPath = "/v1.0/token/refresh";

        /// <summary>
        /// <c>/v1.0/token/details</c>.
        /// </summary>
        internal const string DetailsPath = "/v1.0/token/details";

        /// <summary>
        /// <c>/v1.0/whoami</c>.
        /// </summary>
        internal const string WhoAmIPath = "/v1.0/whoami";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Issue a token with <c>x-email</c> and <c>x-password</c>.
        /// </summary>
        /// <param name="http">HTTP client.</param>
        /// <param name="baseUrl">Base URL.</param>
        /// <param name="email">Email.</param>
        /// <param name="password">Password.</param>
        /// <param name="tenantId">Tenant GUID, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The token.</returns>
        internal static Task<TokenResponse> IssueWithPasswordAsync(HttpClient http, string baseUrl, string email, string password, string? tenantId, CancellationToken token)
        {
            Dictionary<string, string> headers = new Dictionary<string, string>();
            headers["x-email"] = email;
            headers["x-password"] = password;
            if (!String.IsNullOrEmpty(tenantId)) headers["x-tenant-guid"] = tenantId;
            return PostTokenAsync(http, baseUrl + TokenPath, headers, token);
        }

        /// <summary>
        /// Issue a token with <c>x-access-key</c> and <c>x-secret-key</c>.
        /// </summary>
        /// <param name="http">HTTP client.</param>
        /// <param name="baseUrl">Base URL.</param>
        /// <param name="accessKey">Access key.</param>
        /// <param name="secretKey">Secret key.</param>
        /// <param name="tenantId">Tenant GUID, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The token.</returns>
        internal static Task<TokenResponse> IssueWithKeysAsync(HttpClient http, string baseUrl, string accessKey, string secretKey, string? tenantId, CancellationToken token)
        {
            Dictionary<string, string> headers = new Dictionary<string, string>();
            headers["x-access-key"] = accessKey;
            headers["x-secret-key"] = secretKey;
            if (!String.IsNullOrEmpty(tenantId)) headers["x-tenant-guid"] = tenantId;
            return PostTokenAsync(http, baseUrl + TokenPath, headers, token);
        }

        /// <summary>
        /// Refresh a token.
        /// </summary>
        /// <param name="http">HTTP client.</param>
        /// <param name="baseUrl">Base URL.</param>
        /// <param name="sessionToken">Token to refresh.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The new token; the old one stops working.</returns>
        internal static Task<TokenResponse> RefreshAsync(HttpClient http, string baseUrl, string sessionToken, CancellationToken token)
        {
            Dictionary<string, string> headers = new Dictionary<string, string>();
            headers["Authorization"] = "Bearer " + sessionToken;
            return PostTokenAsync(http, baseUrl + RefreshPath, headers, token);
        }

        /// <summary>
        /// Revoke a token's session.
        /// </summary>
        /// <param name="http">HTTP client.</param>
        /// <param name="baseUrl">Base URL.</param>
        /// <param name="sessionToken">Token.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal static async Task RevokeAsync(HttpClient http, string baseUrl, string sessionToken, CancellationToken token)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Delete, baseUrl + TokenPath))
            {
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + sessionToken);
                using (HttpResponseMessage response = await http.SendAsync(request, token).ConfigureAwait(false))
                {
                    await PepperXRestClient.EnsureSuccessAsync(response, token).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// Check a token.
        /// </summary>
        /// <param name="http">HTTP client.</param>
        /// <param name="baseUrl">Base URL.</param>
        /// <param name="sessionToken">Token.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when valid; false on 401.</returns>
        internal static async Task<bool> ValidateAsync(HttpClient http, string baseUrl, string sessionToken, CancellationToken token)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, baseUrl + TokenPath))
            {
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + sessionToken);
                using (HttpResponseMessage response = await http.SendAsync(request, token).ConfigureAwait(false))
                {
                    if (response.StatusCode == HttpStatusCode.Unauthorized) return false;
                    await PepperXRestClient.EnsureSuccessAsync(response, token).ConfigureAwait(false);
                    return true;
                }
            }
        }

        /// <summary>
        /// Describe a token.
        /// </summary>
        /// <param name="http">HTTP client.</param>
        /// <param name="baseUrl">Base URL.</param>
        /// <param name="sessionToken">Token.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Details.</returns>
        internal static async Task<TokenDetails> DetailsAsync(HttpClient http, string baseUrl, string sessionToken, CancellationToken token)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, baseUrl + DetailsPath))
            {
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + sessionToken);
                using (HttpResponseMessage response = await http.SendAsync(request, token).ConfigureAwait(false))
                {
                    await PepperXRestClient.EnsureSuccessAsync(response, token).ConfigureAwait(false);
                    string body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                    return Normalize(JsonSerializer.Deserialize<TokenDetails>(body, SdkJson.Options) ?? new TokenDetails());
                }
            }
        }

        /// <summary>
        /// Treat a time without a zone as UTC.
        /// </summary>
        /// <param name="value">Time.</param>
        /// <returns>UTC time.</returns>
        internal static DateTime AsUtc(DateTime value)
        {
            if (value.Kind == DateTimeKind.Utc) return value;
            if (value.Kind == DateTimeKind.Local) return value.ToUniversalTime();
            return DateTime.SpecifyKind(value, DateTimeKind.Utc);
        }

        /// <summary>
        /// Normalize the times in token details to UTC.
        /// </summary>
        /// <param name="details">Details.</param>
        /// <returns>The same instance.</returns>
        internal static TokenDetails Normalize(TokenDetails details)
        {
            if (details.ExpiresUtc != null) details.ExpiresUtc = AsUtc(details.ExpiresUtc.Value);
            if (details.IssuedUtc != null) details.IssuedUtc = AsUtc(details.IssuedUtc.Value);
            return details;
        }

        #endregion

        #region Private-Methods

        private static async Task<TokenResponse> PostTokenAsync(HttpClient http, string url, Dictionary<string, string> headers, CancellationToken token)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, url))
            {
                foreach (KeyValuePair<string, string> header in headers) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                using (HttpResponseMessage response = await http.SendAsync(request, token).ConfigureAwait(false))
                {
                    await PepperXRestClient.EnsureSuccessAsync(response, token).ConfigureAwait(false);
                    string body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                    TokenResponse? issued = JsonSerializer.Deserialize<TokenResponse>(body, SdkJson.Options);
                    if (issued == null || String.IsNullOrEmpty(issued.Token)) throw new PepperXException(ApiErrorEnum.InternalError, (int)response.StatusCode, "The token response carried no token.", body);
                    issued.ExpiresUtc = AsUtc(issued.ExpiresUtc);
                    return issued;
                }
            }
        }

        #endregion
    }
}
