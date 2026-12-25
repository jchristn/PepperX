namespace PepperX.Sdk
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk.Models;

    /// <summary>
    /// File sharing: SMB shares and SMB accounts. The envelope's <c>Key</c> is the share ID or the account name, and the
    /// body is the REST body. The results are those of the REST routes.
    /// </summary>
    public sealed partial class PepperXWebsocketClient
    {
        #region Public-Methods-Smb

        /// <summary>
        /// Create an SMB share (<c>SmbShareCreate</c>). <see cref="SmbShare.Warnings"/> says when clients cannot connect
        /// yet (SMB off, guests off) or when the share is lost on restart (Memory mode).
        /// </summary>
        /// <param name="request">The share. <see cref="SmbShareRequest.ContainerName"/> and
        /// <see cref="SmbShareRequest.ClientNetworks"/> are required.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The share.</returns>
        /// <exception cref="NotADirectoryException"><see cref="SmbShareRequest.Path"/> is a file (409).</exception>
        /// <exception cref="PepperXException">A field is not valid (400); the container, the folder, or a listed account
        /// does not exist (404); or another share has the name, ignoring case (409).</exception>
        public async Task<SmbShare> CreateSmbShareAsync(SmbShareRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.SmbShareCreate, null, null, request, token).ConfigureAwait(false);
            return Require<SmbShare>(response);
        }

        /// <summary>
        /// List SMB shares ordered by name, ignoring case (<c>SmbShareList</c>).
        /// </summary>
        /// <param name="query">Filters and page. Null uses defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page.</returns>
        /// <exception cref="PepperXException">A filter is malformed (400).</exception>
        public async Task<EnumerationResult<SmbShare>> EnumerateSmbSharesAsync(SmbShareQuery? query = null, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.SmbShareList, null, null, query ?? new SmbShareQuery(), token).ConfigureAwait(false);
            return Require<EnumerationResult<SmbShare>>(response);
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
        /// Read an SMB share, with the folder's current path and the last client that connected (<c>SmbShareRead</c>).
        /// </summary>
        /// <param name="id">Share ID (<c>shr_...</c>).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The share, or null when it does not exist.</returns>
        public async Task<SmbShare?> ReadSmbShareAsync(string id, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.SmbShareRead, null, SmbKey(id), null, token).ConfigureAwait(false);
            if (response.StatusCode == 404) return null;
            return Require<SmbShare>(response);
        }

        /// <summary>
        /// Replace an SMB share (<c>SmbShareUpdate</c>). Every field is replaced; one left at its default takes that
        /// default.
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
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.SmbShareUpdate, null, SmbKey(id), request, token).ConfigureAwait(false);
            return Require<SmbShare>(response);
        }

        /// <summary>
        /// Delete an SMB share (<c>SmbShareDelete</c>). The files stay.
        /// </summary>
        /// <param name="id">Share ID (<c>shr_...</c>).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when deleted; false when it did not exist.</returns>
        public async Task<bool> DeleteSmbShareAsync(string id, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.SmbShareDelete, null, SmbKey(id), null, token).ConfigureAwait(false);
            if (response.StatusCode == 404) return false;
            Throw(response);
            return true;
        }

        /// <summary>
        /// Create an SMB account (<c>SmbAccountCreate</c>). Without <see cref="SmbAccountRequest.Password"/> the account
        /// cannot sign in until one is set.
        /// </summary>
        /// <param name="request">The account. <see cref="SmbAccountRequest.Name"/> is required.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The account.</returns>
        /// <exception cref="PepperXException">A field is not valid or the password is too short (400), or the name is
        /// taken, ignoring case, or defined in <c>Smb.Accounts</c> (409).</exception>
        public async Task<SmbAccount> CreateSmbAccountAsync(SmbAccountRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.SmbAccountCreate, null, null, request, token).ConfigureAwait(false);
            return Require<SmbAccount>(response);
        }

        /// <summary>
        /// List SMB accounts ordered by name, ignoring case (<c>SmbAccountList</c>).
        /// </summary>
        /// <param name="query">Filters and page. Null uses defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page.</returns>
        /// <exception cref="PepperXException">A filter is malformed (400).</exception>
        public async Task<EnumerationResult<SmbAccount>> EnumerateSmbAccountsAsync(SmbAccountQuery? query = null, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.SmbAccountList, null, null, query ?? new SmbAccountQuery(), token).ConfigureAwait(false);
            return Require<EnumerationResult<SmbAccount>>(response);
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
        /// Read an SMB account (<c>SmbAccountRead</c>).
        /// </summary>
        /// <param name="name">Account name, ignoring case.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The account, or null when it does not exist.</returns>
        public async Task<SmbAccount?> ReadSmbAccountAsync(string name, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.SmbAccountRead, null, SmbKey(name), null, token).ConfigureAwait(false);
            if (response.StatusCode == 404) return null;
            return Require<SmbAccount>(response);
        }

        /// <summary>
        /// Replace an SMB account's IDs (<c>SmbAccountUpdate</c>). The password is kept; change it with
        /// <see cref="SetSmbAccountPasswordAsync"/>.
        /// </summary>
        /// <param name="name">Account name, ignoring case.</param>
        /// <param name="request">The IDs. <see cref="SmbAccountRequest.Password"/> is refused.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The account after the change.</returns>
        /// <exception cref="PepperXException">A field is not valid (400), there is no such account (404), or the account
        /// is defined in <c>Smb.Accounts</c> (409).</exception>
        public async Task<SmbAccount> UpdateSmbAccountAsync(string name, SmbAccountRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.SmbAccountUpdate, null, SmbKey(name), request, token).ConfigureAwait(false);
            return Require<SmbAccount>(response);
        }

        /// <summary>
        /// Delete an SMB account (<c>SmbAccountDelete</c>).
        /// </summary>
        /// <param name="name">Account name, ignoring case.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when deleted; false when it did not exist.</returns>
        /// <exception cref="PepperXException">The account is defined in <c>Smb.Accounts</c> (409).</exception>
        public async Task<bool> DeleteSmbAccountAsync(string name, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.SmbAccountDelete, null, SmbKey(name), null, token).ConfigureAwait(false);
            if (response.StatusCode == 404) return false;
            Throw(response);
            return true;
        }

        /// <summary>
        /// Set an SMB account's password (<c>SmbAccountSetPassword</c> with <c>{ Password }</c>).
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
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.SmbAccountSetPassword, null, SmbKey(name), new { Password = password }, token).ConfigureAwait(false);
            return Require<SmbAccountPasswordResult>(response);
        }

        /// <summary>
        /// Generate a password for an SMB account (<c>SmbAccountSetPassword</c> with <c>{ Generate: true }</c>). The
        /// password is in the answer this once and never again.
        /// </summary>
        /// <param name="name">Account name, ignoring case.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The generated password in <see cref="SmbAccountPasswordResult.Password"/>, and when it was
        /// set.</returns>
        /// <exception cref="PepperXException">There is no such account (404), or the account is defined in
        /// <c>Smb.Accounts</c> (409).</exception>
        public async Task<SmbAccountPasswordResult> GenerateSmbAccountPasswordAsync(string name, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.SmbAccountSetPassword, null, SmbKey(name), new { Generate = true }, token).ConfigureAwait(false);
            return Require<SmbAccountPasswordResult>(response);
        }

        #endregion

        #region Private-Methods-Smb

        private static string SmbKey(string value)
        {
            if (String.IsNullOrEmpty(value)) throw new ArgumentException("An identifier is required.", nameof(value));
            return value;
        }

        #endregion
    }
}
