namespace Test.Shared.Suites
{
    /// <summary>
    /// An object that has expired on a Memory server (see <see cref="MemoryProtocolCases.ExpiredObjectAsync"/>).
    /// </summary>
    public sealed class ExpiredObject
    {
        #region Public-Members

        /// <summary>
        /// The server.
        /// </summary>
        public RestTestServer Server { get; }

        /// <summary>
        /// The container name.
        /// </summary>
        public string Container { get; }

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key.</param>
        public ExpiredObject(RestTestServer server, string container, string key)
        {
            Server = server;
            Container = container;
            Key = key;
        }

        #endregion
    }
}
