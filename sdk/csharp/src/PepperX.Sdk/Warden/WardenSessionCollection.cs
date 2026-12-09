namespace PepperX.Sdk.Warden
{
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A tenant's sessions (<c>/v1.0/tenants/{tenantGuid}/sessions</c>): list and revoke. Thread-safe.
    /// </summary>
    public sealed class WardenSessionCollection : WardenPagedCollection<WardenSession, WardenEnumerationQuery>
    {
        #region Constructors-and-Factories

        internal WardenSessionCollection(WardenTransport transport, string tenantPath)
            : base(transport, tenantPath + "/sessions")
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Revoke a session. Its token stops working at once.
        /// </summary>
        /// <param name="sessionId">Session ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="System.ArgumentNullException"><paramref name="sessionId"/> is null or empty.</exception>
        /// <exception cref="WardenException">The server refused the request.</exception>
        public Task RevokeAsync(string sessionId, CancellationToken token = default)
        {
            return Transport.SendNoContentAsync(HttpMethod.Delete, ItemPath(sessionId), null, token);
        }

        #endregion
    }
}
