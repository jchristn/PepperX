namespace Test.Shared.FileProtocols
{
    using System;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A container created on a test server and written by a file client with <see cref="FileTree"/> (archive/FILE_PROTOCOLS_PLAN.md
    /// FP4.8), with what it must look like. Not thread safe.
    /// </summary>
    public sealed class SeededContainer
    {
        #region Public-Members

        /// <summary>
        /// Server.
        /// </summary>
        public RestTestServer Server { get; }

        /// <summary>
        /// Container name.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// The writer that wrote it.
        /// </summary>
        public IFileTreeWriter Writer { get; }

        /// <summary>
        /// What the container holds.
        /// </summary>
        public FileTreeExpectation Expected { get; }

        #endregion

        #region Constructors-and-Factories

        private SeededContainer(RestTestServer server, string name, IFileTreeWriter writer, FileTreeExpectation expected)
        {
            Server = server;
            Name = name;
            Writer = writer;
            Expected = expected;
        }

        /// <summary>
        /// Create a container with the tree's piece size and write the tree into it.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <param name="writer">Writer.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The seeded container.</returns>
        /// <exception cref="InvalidOperationException">The container could not be created.</exception>
        public static async Task<SeededContainer> CreateAsync(RestTestServer server, IFileTreeWriter writer, CancellationToken token)
        {
            if (server == null) throw new ArgumentNullException(nameof(server));
            if (writer == null) throw new ArgumentNullException(nameof(writer));
            string name = DbTest.NewContainerName();
            string body = "{\"Name\":\"" + name + "\",\"PieceBytes\":" + FileTree.PieceBytes + "}";
            using (HttpResponseMessage created = await server.Client.PutAsync("/v1.0/containers", new StringContent(body, Encoding.UTF8, "application/json"), token).ConfigureAwait(false))
            {
                if (!created.IsSuccessStatusCode) throw new InvalidOperationException("Container " + name + " was not created: " + (int)created.StatusCode + " " + await created.Content.ReadAsStringAsync(token).ConfigureAwait(false));
            }
            FileTreeExpectation expected = await FileTree.SeedAsync(writer, name, token).ConfigureAwait(false);
            return new SeededContainer(server, name, writer, expected);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Delete the container (best effort).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task DeleteAsync(CancellationToken token)
        {
            try
            {
                using (HttpResponseMessage _ = await Server.Client.DeleteAsync("/v1.0/containers/" + Name + "?force=true", token).ConfigureAwait(false))
                {
                }
            }
            catch (HttpRequestException)
            {
                // Best effort: the test database is dropped at the end of the run.
            }
        }

        #endregion
    }
}
