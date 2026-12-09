namespace PepperX.Warden.Core.Database.Interfaces
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// MCP over HTTP session bindings (<c>mcpsessions</c>, W10.1), shared by every replica on the database. A session ID
    /// is unique: the unique index refuses a second binding of the same ID. System methods: a session ID arrives before
    /// Warden knows whose it is, so lookups are by session ID and the caller compares the tenant and principal.
    /// </summary>
    public interface IMcpSessionMethods
    {
        /// <summary>
        /// Record a binding. When the session ID is already bound, the existing binding is returned unchanged.
        /// </summary>
        /// <param name="session">Binding; <see cref="McpSession.Id"/> is assigned when empty.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stored binding. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="session"/> is null.</exception>
        /// <exception cref="ArgumentException">The session ID, tenant, or principal is empty.</exception>
        Task<McpSession> CreateAsync(McpSession session, CancellationToken token = default);

        /// <summary>
        /// Read a binding by session ID.
        /// </summary>
        /// <param name="mcpSessionId">Session ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The binding, or null.</returns>
        Task<McpSession?> ReadAsync(string mcpSessionId, CancellationToken token = default);

        /// <summary>
        /// Move a binding's expiry.
        /// </summary>
        /// <param name="mcpSessionId">Session ID.</param>
        /// <param name="expiresUtc">New expiry (UTC).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        Task RenewAsync(string mcpSessionId, DateTime expiresUtc, CancellationToken token = default);

        /// <summary>
        /// Delete a binding.
        /// </summary>
        /// <param name="mcpSessionId">Session ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        Task DeleteAsync(string mcpSessionId, CancellationToken token = default);

        /// <summary>
        /// Delete bindings that expired before a time.
        /// </summary>
        /// <param name="beforeUtc">Cutoff (UTC).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        Task PruneAsync(DateTime beforeUtc, CancellationToken token = default);
    }
}
