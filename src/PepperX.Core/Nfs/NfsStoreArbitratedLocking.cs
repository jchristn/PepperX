namespace PepperX.Core.Nfs
{
    using System;
    using System.Threading.Tasks;
    using OpenNFS.Server;
    using OpenNFS.Server.Abstractions.Capabilities;
    using OpenNFS.Server.Requests;
    using OpenNFS.Server.Responses;

    /// <summary>
    /// The host lock manager OpenNFS consults before the shared state store: it grants everything, so the store (FP5,
    /// PostgreSQL in Durable mode) is the one lock authority for NFSv3 (NLM) and NFSv4 alike, for clients on this node and
    /// on every other. OpenNFS serves NLM only with a host lock manager; with this one and
    /// <c>NfsStateConflictScope.AllInstances</c>, a conflict between two clients of one node and between two nodes is
    /// decided in the same place, by the same rules.
    /// </summary>
    public sealed class NfsStoreArbitratedLocking : INfsLocking
    {
        #region Public-Methods

        /// <summary>
        /// Grant: the state store decides.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Granted.</returns>
        public Task<NfsLockResponse> ProcessLockAsync(NfsLockRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            return Task.FromResult(new NfsLockResponse(NfsLockDisposition.Granted));
        }

        #endregion
    }
}
