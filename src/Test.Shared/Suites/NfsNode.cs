namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Settings;
    using Test.Shared.FileProtocols;

    /// <summary>
    /// One node with NFS on loopback ports, a container, and an export of its root to 127.0.0.1 with squash off, for
    /// <see cref="NfsNodeSuite"/>. The container holds docs/readme.txt.
    /// </summary>
    public sealed class NfsNode : IAsyncDisposable
    {
        #region Public-Members

        /// <summary>
        /// The node.
        /// </summary>
        public RestTestServer Server { get; }

        /// <summary>
        /// Container name.
        /// </summary>
        public string Container { get; }

        /// <summary>
        /// Export name (the container name).
        /// </summary>
        public string ExportName { get; }

        /// <summary>
        /// Export ID.
        /// </summary>
        public string ExportId { get; }

        /// <summary>
        /// NFS port.
        /// </summary>
        public int NfsPort
        {
            get
            {
                return Server.Settings!.Nfs.Port;
            }
        }

        /// <summary>
        /// MOUNT port.
        /// </summary>
        public int MountPort
        {
            get
            {
                return Server.Settings!.Nfs.MountPort;
            }
        }

        /// <summary>
        /// NLM port.
        /// </summary>
        public int LockPort
        {
            get
            {
                return Server.Settings!.Nfs.LockManagerPort;
            }
        }

        #endregion

        #region Private-Members

        private const string _Loopback = "127.0.0.1";

        #endregion

        #region Constructors-and-Factories

        private NfsNode(RestTestServer server, string container, string exportId)
        {
            Server = server;
            Container = container;
            ExportName = container;
            ExportId = exportId;
        }

        /// <summary>
        /// Start a node for the current target.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The node.</returns>
        public static Task<NfsNode> StartAsync(CancellationToken token)
        {
            return StartAsync(NfsNodeSuite.EnableNfs, token);
        }

        /// <summary>
        /// Start a node for the current target with its own settings.
        /// </summary>
        /// <param name="configure">Sets the node's settings; it must turn NFS on.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The node.</returns>
        public static Task<NfsNode> StartAsync(Action<PepperXSettings> configure, CancellationToken token)
        {
            return StartAsync(TestTarget.Current, configure, token);
        }

        /// <summary>
        /// Start a node with its own settings.
        /// </summary>
        /// <param name="target">Durable or Memory mode.</param>
        /// <param name="configure">Sets the node's settings; it must turn NFS on.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The node.</returns>
        public static async Task<NfsNode> StartAsync(TestTargetEnum target, Action<PepperXSettings> configure, CancellationToken token)
        {
            RestTestServer server = await RestTestServer.StartAsync(target, false, false, false, false, configure, token).ConfigureAwait(false);
            try
            {
                string container = "nfs" + Guid.NewGuid().ToString("N").Substring(0, 12);
                await CreateContainerAsync(server.Client, container, token).ConfigureAwait(false);
                NfsExport export = await server.Server.NfsExports!.CreateAsync(new NfsExportRequest
                {
                    Name = container,
                    ContainerName = container,
                    ClientNetworks = new List<string> { _Loopback },
                    Squash = NfsSquashEnum.None
                }, token).ConfigureAwait(false);
                NfsNode node = new NfsNode(server, container, export.Id);
                await NfsNodeSuite.PutObjectAsync(node, "docs/readme.txt", "readme", token).ConfigureAwait(false);
                return node;
            }
            catch
            {
                await server.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Mount the case export as a user.
        /// </summary>
        /// <param name="uid">User ID.</param>
        /// <param name="gid">Group ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The mount.</returns>
        public Task<NfsTestMount> MountAsync(uint uid, uint gid, CancellationToken token)
        {
            return NfsTestMount.MountAsync(_Loopback, NfsPort, MountPort, "/" + ExportName, uid, gid, token);
        }

        /// <summary>
        /// Create another export of the container.
        /// </summary>
        /// <param name="name">Export name.</param>
        /// <param name="networks">Client networks.</param>
        /// <param name="squash">Squash.</param>
        /// <param name="readOnly">Read-only.</param>
        /// <param name="path">Folder ("" for the root).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The export.</returns>
        public Task<NfsExport> CreateExportAsync(string name, List<string> networks, NfsSquashEnum squash, bool readOnly, string path, CancellationToken token)
        {
            return Server.Server.NfsExports!.CreateAsync(new NfsExportRequest
            {
                Name = name,
                ContainerName = Container,
                Path = path,
                ClientNetworks = networks,
                Squash = squash,
                ReadOnly = readOnly
            }, token);
        }

        /// <summary>
        /// The stored owner of a path.
        /// </summary>
        /// <param name="path">Path.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>User ID.</returns>
        public async Task<uint> UidAsync(string path, CancellationToken token)
        {
            FileResolution r = await Server.Server.FileSystem!.ResolveAsync(Container, path, false, token).ConfigureAwait(false);
            return (uint)(r.Object.FileAttributes?.Uid ?? 0);
        }

        /// <summary>
        /// The stored group of a path.
        /// </summary>
        /// <param name="path">Path.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Group ID.</returns>
        public async Task<uint> GidAsync(string path, CancellationToken token)
        {
            FileResolution r = await Server.Server.FileSystem!.ResolveAsync(Container, path, false, token).ConfigureAwait(false);
            return (uint)(r.Object.FileAttributes?.Gid ?? 0);
        }

        /// <summary>
        /// Stop the node.
        /// </summary>
        /// <returns>Task.</returns>
        public async ValueTask DisposeAsync()
        {
            await Server.DisposeAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Create a container over REST.
        /// </summary>
        /// <param name="http">Client.</param>
        /// <param name="name">Container name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task CreateContainerAsync(HttpClient http, string name, CancellationToken token)
        {
            using (StringContent body = new StringContent("{\"Name\":\"" + name + "\"}", Encoding.UTF8, "application/json"))
            using (HttpResponseMessage response = await http.PutAsync("/v1.0/containers", body, token).ConfigureAwait(false))
            {
                if ((int)response.StatusCode >= 300) throw new InvalidOperationException("create container " + name + " answered " + (int)response.StatusCode);
            }
        }

        #endregion
    }
}
