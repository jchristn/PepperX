namespace PepperX.Core.Database.Interfaces
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;

    /// <summary>
    /// SMB shares and API accounts of the controllers (archive/FILE_PROTOCOLS_PLAN.md FP8.2). Durable mode keeps them in PostgreSQL, shared
    /// by every controller; Memory mode keeps them in process memory, lost on restart. Shares and accounts are configuration,
    /// at most <see cref="MaxRecords"/> of each, so they list whole and the service pages them.
    /// </summary>
    public interface ISmbMethods
    {
        /// <summary>
        /// Most shares, and most accounts, a cluster keeps.
        /// </summary>
        public const int MaxRecords = 10000;

        /// <summary>
        /// Every share, with the container name filled in (empty when the container is gone).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Shares in no particular order.</returns>
        Task<List<SmbShare>> ListSharesAsync(CancellationToken token = default);

        /// <summary>
        /// One share by ID, or null.
        /// </summary>
        /// <param name="id">Share ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The share, or null.</returns>
        Task<SmbShare?> ReadShareAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Store a new share. Fails with <see cref="InvalidOperationException"/> when another share has the name (ignoring case).
        /// </summary>
        /// <param name="share">Share.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task CreateShareAsync(SmbShare share, CancellationToken token = default);

        /// <summary>
        /// Replace a share. Fails with <see cref="InvalidOperationException"/> when another share has the name (ignoring case).
        /// </summary>
        /// <param name="share">Share.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when it existed.</returns>
        Task<bool> UpdateShareAsync(SmbShare share, CancellationToken token = default);

        /// <summary>
        /// Record the last client of a share.
        /// </summary>
        /// <param name="id">Share ID.</param>
        /// <param name="address">Client address.</param>
        /// <param name="utc">Time.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task TouchShareAsync(string id, string address, DateTime utc, CancellationToken token = default);

        /// <summary>
        /// Delete a share.
        /// </summary>
        /// <param name="id">Share ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when it existed.</returns>
        Task<bool> DeleteShareAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Every API account.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Accounts in no particular order.</returns>
        Task<List<SmbAccountRecord>> ListAccountsAsync(CancellationToken token = default);

        /// <summary>
        /// One API account by name (ignoring case), or null.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The account, or null.</returns>
        Task<SmbAccountRecord?> ReadAccountAsync(string name, CancellationToken token = default);

        /// <summary>
        /// Store a new account. Fails with <see cref="InvalidOperationException"/> when the name is taken (ignoring case).
        /// </summary>
        /// <param name="account">Account.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task CreateAccountAsync(SmbAccountRecord account, CancellationToken token = default);

        /// <summary>
        /// Replace an account (matched by name, ignoring case).
        /// </summary>
        /// <param name="account">Account.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when it existed.</returns>
        Task<bool> UpdateAccountAsync(SmbAccountRecord account, CancellationToken token = default);

        /// <summary>
        /// Delete an account (by name, ignoring case).
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when it existed.</returns>
        Task<bool> DeleteAccountAsync(string name, CancellationToken token = default);

        /// <summary>
        /// The stored account key, creating it from <paramref name="candidate"/> when there is none. Every controller gets the
        /// same key.
        /// </summary>
        /// <param name="candidate">Key to store when none is stored (base64 of 32 bytes).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stored key.</returns>
        Task<string> EnsureAccountKeyAsync(string candidate, CancellationToken token = default);
    }
}
