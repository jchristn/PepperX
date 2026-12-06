namespace Test.Shared.Suites
{
    using System;
    using System.Threading.Tasks;

    /// <summary>
    /// A Memory server filled to its limit (see <see cref="MemoryProtocolCases.FullServerAsync"/>). Disposing stops it.
    /// </summary>
    public sealed class FullServer : IAsyncDisposable
    {
        #region Public-Members

        /// <summary>
        /// The server.
        /// </summary>
        public RestTestServer Server { get; }

        /// <summary>
        /// The container that was filled.
        /// </summary>
        public string Container { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <param name="container">Container name.</param>
        public FullServer(RestTestServer server, string container)
        {
            Server = server;
            Container = container;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Stop the server.
        /// </summary>
        /// <returns>Task.</returns>
        public async ValueTask DisposeAsync()
        {
            await Server.DisposeAsync().ConfigureAwait(false);
        }

        #endregion
    }
}
