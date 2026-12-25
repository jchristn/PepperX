namespace PepperX.Sdk
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk.Models;

    /// <summary>
    /// File sharing: SMB shares and SMB accounts (<c>/v1.0/admin/smb/shares</c> and <c>/v1.0/admin/smb/accounts</c>).
    /// They work whether or not <c>Smb.Enabled</c> is set; a change reaches this controller's listener at once and the
    /// other controllers shortly after. Shares are addressed by ID (<c>shr_...</c>), accounts by name, ignoring case.
    /// </summary>
    public sealed partial class PepperXRestClient
    {
        #region Private-Members

        private const string _SmbSharesPath = "/v1.0/admin/smb/shares";
        private const string _SmbAccountsPath = "/v1.0/admin/smb/accounts";

        #endregion

        #region Public-Methods-Smb

        /// <summary>
        /// Create an SMB share (<c>POST /v1.0/admin/smb/shares</c>). <see cref="SmbShare.Warnings"/> says when clients
        /// cannot connect yet (SMB off, guests off) or when the share is lost on restart (Memory mode).
        /// </summary>
        /// <param name="request">The share. <see cref="SmbShareRequest.ContainerName"/> and
        /// <see cref="SmbShareRequest.ClientNetworks"/> are required.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The share.</returns>
        /// <exception cref="NotADirectoryException"><see cref="SmbShareRequest.Path"/> is a file (409).</exception>
        /// <exception cref="PepperXException">A field is not valid (400, <c>Context.Field</c> names it); the container,
        /// the folder, or a listed account does not exist (404); or another share has the name, ignoring case
        /// (409).</exception>
        public async Task<SmbShare> CreateSmbShareAsync(SmbShareRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Post, Path(_SmbSharesPath)) { Content = JsonBody(request) })
            {
                return await SendAsync<SmbShare>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// List SMB shares ordered by name, ignoring case (<c>POST /v1.0/admin/smb/shares/enumerate</c>).
        /// </summary>
        /// <param name="query">Filters and page. Null uses defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page.</returns>
        /// <exception cref="PepperXException">A filter is malformed (400).</exception>
        public async Task<EnumerationResult<SmbShare>> EnumerateSmbSharesAsync(SmbShareQuery? query = null, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Post, Path(_SmbSharesPath + "/enumerate")) { Content = JsonBody(query ?? new SmbShareQuery()) })
            {
                return await SendAsync<EnumerationResult<SmbShare>>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Enumerate every SMB share that matches the query, across pages.
        /// </summary>
        /// <param name="query">Filters and page size. Null uses defaults. Not modified.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The shares, ordered by name.</returns>
        public IAsyncEnumerable<SmbShare> AllSmbSharesAsync(SmbShareQuery? query = null, CancellationToken token = default)
        {
            return StorageHelper.AllAsync<SmbShareQuery, SmbShare>(EnumerateSmbSharesAsync, query, token);
        }

        /// <summary>
        /// Read an SMB share, with the folder's current path and the last client that connected
        /// (<c>GET /v1.0/admin/smb/shares/{id}</c>).
        /// </summary>
        /// <param name="id">Share ID (<c>shr_...</c>).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The share, or null when it does not exist.</returns>
        public async Task<SmbShare?> ReadSmbShareAsync(string id, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Get, Path(_SmbSharesPath + "/" + SmbSegment(id))))
            {
                return await SendOrNullAsync<SmbShare>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Replace an SMB share (<c>PUT /v1.0/admin/smb/shares/{id}</c>). Every field is replaced; one left at its default
        /// takes that default. Connected clients see a changed <see cref="SmbShareRequest.ReadOnly"/>,
        /// <see cref="SmbShareRequest.WriteThroughAlways"/>, or folder at their next request; a new name or access rule
        /// applies to the next connection.
        /// </summary>
        /// <param name="id">Share ID (<c>shr_...</c>).</param>
        /// <param name="request">The whole share.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The share after the change.</returns>
        /// <exception cref="NotADirectoryException"><see cref="SmbShareRequest.Path"/> is a file (409).</exception>
        /// <exception cref="PepperXException">A field is not valid (400); there is no such share, container, folder, or
        /// account (404); or another share has the name (409).</exception>
        public async Task<SmbShare> UpdateSmbShareAsync(string id, SmbShareRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Put, Path(_SmbSharesPath + "/" + SmbSegment(id))) { Content = JsonBody(request) })
            {
                return await SendAsync<SmbShare>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Delete an SMB share (<c>DELETE /v1.0/admin/smb/shares/{id}</c>). The files stay. Connected clients get
        /// <c>STATUS_NETWORK_NAME_DELETED</c> at their next request.
        /// </summary>
        /// <param name="id">Share ID (<c>shr_...</c>).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when deleted; false when it did not exist.</returns>
        public async Task<bool> DeleteSmbShareAsync(string id, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Delete, Path(_SmbSharesPath + "/" + SmbSegment(id))))
            {
                return await SendSmbDeleteAsync(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Create an SMB account (<c>POST /v1.0/admin/smb/accounts</c>). Without
        /// <see cref="SmbAccountRequest.Password"/> the account cannot sign in until one is set.
        /// </summary>
        /// <param name="request">The account. <see cref="SmbAccountRequest.Name"/> is required.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The account.</returns>
        /// <exception cref="PepperXException">A field is not valid or the password is too short (400,
        /// <c>Context.Field</c> names it), or the name is taken, ignoring case, or defined in <c>Smb.Accounts</c>
        /// (409).</exception>
        public async Task<SmbAccount> CreateSmbAccountAsync(SmbAccountRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Post, Path(_SmbAccountsPath)) { Content = JsonBody(request) })
            {
                return await SendAsync<SmbAccount>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// List SMB accounts ordered by name, ignoring case (<c>POST /v1.0/admin/smb/accounts/enumerate</c>): accounts
        /// from <c>Smb.Accounts</c> (<see cref="SmbAccountSourceEnum.Settings"/>) and accounts made over the API
        /// (<see cref="SmbAccountSourceEnum.Api"/>).
        /// </summary>
        /// <param name="query">Filters and page. Null uses defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page.</returns>
        /// <exception cref="PepperXException">A filter is malformed (400).</exception>
        public async Task<EnumerationResult<SmbAccount>> EnumerateSmbAccountsAsync(SmbAccountQuery? query = null, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Post, Path(_SmbAccountsPath + "/enumerate")) { Content = JsonBody(query ?? new SmbAccountQuery()) })
            {
                return await SendAsync<EnumerationResult<SmbAccount>>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Enumerate every SMB account that matches the query, across pages.
        /// </summary>
        /// <param name="query">Filters and page size. Null uses defaults. Not modified.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The accounts, ordered by name.</returns>
        public IAsyncEnumerable<SmbAccount> AllSmbAccountsAsync(SmbAccountQuery? query = null, CancellationToken token = default)
        {
            return StorageHelper.AllAsync<SmbAccountQuery, SmbAccount>(EnumerateSmbAccountsAsync, query, token);
        }

        /// <summary>
        /// Read an SMB account (<c>GET /v1.0/admin/smb/accounts/{name}</c>).
        /// </summary>
        /// <param name="name">Account name, ignoring case.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The account, or null when it does not exist.</returns>
        public async Task<SmbAccount?> ReadSmbAccountAsync(string name, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Get, Path(_SmbAccountsPath + "/" + SmbSegment(name))))
            {
                return await SendOrNullAsync<SmbAccount>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Replace an SMB account's <see cref="SmbAccountRequest.Uid"/>, <see cref="SmbAccountRequest.Gid"/>, and
        /// <see cref="SmbAccountRequest.Groups"/> (<c>PUT /v1.0/admin/smb/accounts/{name}</c>). The password is kept;
        /// change it with <see cref="SetSmbAccountPasswordAsync"/>.
        /// </summary>
        /// <param name="name">Account name, ignoring case.</param>
        /// <param name="request">The IDs. <see cref="SmbAccountRequest.Name"/> may repeat the name;
        /// <see cref="SmbAccountRequest.Password"/> is refused.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The account after the change.</returns>
        /// <exception cref="PepperXException">A field is not valid (400), there is no such account (404), or the account
        /// is defined in <c>Smb.Accounts</c> (409).</exception>
        public async Task<SmbAccount> UpdateSmbAccountAsync(string name, SmbAccountRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Put, Path(_SmbAccountsPath + "/" + SmbSegment(name))) { Content = JsonBody(request) })
            {
                return await SendAsync<SmbAccount>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Delete an SMB account (<c>DELETE /v1.0/admin/smb/accounts/{name}</c>). Sessions already signed in keep working
        /// until they end; shares that list the account keep the name.
        /// </summary>
        /// <param name="name">Account name, ignoring case.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when deleted; false when it did not exist.</returns>
        /// <exception cref="PepperXException">The account is defined in <c>Smb.Accounts</c> (409).</exception>
        public async Task<bool> DeleteSmbAccountAsync(string name, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Delete, Path(_SmbAccountsPath + "/" + SmbSegment(name))))
            {
                return await SendSmbDeleteAsync(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Set an SMB account's password (<c>PUT /v1.0/admin/smb/accounts/{name}/password</c> with <c>{ Password }</c>).
        /// </summary>
        /// <param name="name">Account name, ignoring case.</param>
        /// <param name="password">The password, at least <c>Smb.MinAccountPasswordLength</c> characters.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>When the password was set; <see cref="SmbAccountPasswordResult.Password"/> is null.</returns>
        /// <exception cref="PepperXException">The password is too short (400), there is no such account (404), or the
        /// account is defined in <c>Smb.Accounts</c> (409).</exception>
        public async Task<SmbAccountPasswordResult> SetSmbAccountPasswordAsync(string name, string password, CancellationToken token = default)
        {
            if (password == null) throw new ArgumentNullException(nameof(password));
            return await SendSmbPasswordAsync(name, new { Password = password }, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Generate a password for an SMB account (<c>PUT /v1.0/admin/smb/accounts/{name}/password</c> with
        /// <c>{ Generate: true }</c>). The password is in the answer this once and never again.
        /// </summary>
        /// <param name="name">Account name, ignoring case.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The generated password in <see cref="SmbAccountPasswordResult.Password"/>, and when it was
        /// set.</returns>
        /// <exception cref="PepperXException">There is no such account (404), or the account is defined in
        /// <c>Smb.Accounts</c> (409).</exception>
        public async Task<SmbAccountPasswordResult> GenerateSmbAccountPasswordAsync(string name, CancellationToken token = default)
        {
            return await SendSmbPasswordAsync(name, new { Generate = true }, token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods-Smb

        private static string SmbSegment(string value)
        {
            if (String.IsNullOrEmpty(value)) throw new ArgumentException("An identifier is required.", nameof(value));
            return Escape(value);
        }

        private async Task<SmbAccountPasswordResult> SendSmbPasswordAsync(string name, object body, CancellationToken token)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Put, Path(_SmbAccountsPath + "/" + SmbSegment(name) + "/password")) { Content = JsonBody(body) })
            {
                return await SendAsync<SmbAccountPasswordResult>(message, token).ConfigureAwait(false);
            }
        }

        private async Task<bool> SendSmbDeleteAsync(HttpRequestMessage message, CancellationToken token)
        {
            using (HttpResponseMessage response = await SendRawAsync(message, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false))
            {
                if (response.StatusCode == HttpStatusCode.NotFound) return false;
                await EnsureSuccessAsync(response, token).ConfigureAwait(false);
                return true;
            }
        }

        #endregion
    }
}
