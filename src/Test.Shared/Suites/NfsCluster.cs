namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Client;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using Test.Shared.FileProtocols;

    /// <summary>
    /// A container and an export on a <see cref="TwoNodeCluster"/> with NFS on both nodes, for <see cref="NfsNodeSuite"/>.
    /// </summary>
    public sealed class NfsCluster
    {
        #region Public-Members

        /// <summary>
        /// Container name.
        /// </summary>
        public string Container { get; }

        /// <summary>
        /// Export name.
        /// </summary>
        public string ExportName { get; }

        /// <summary>
        /// Export ID.
        /// </summary>
        public string ExportId { get; }

        #endregion

        #region Private-Members

        private const string _Loopback = "127.0.0.1";
        private const int _ExportWaitMs = 15000;
        private const int _PollMs = 250;

        #endregion

        #region Constructors-and-Factories

        private NfsCluster(string container, string exportId)
        {
            Container = container;
            ExportName = container;
            ExportId = exportId;
        }

        /// <summary>
        /// Create the container and export through node A and wait until node B serves the export (its export cache
        /// refreshes every few seconds).
        /// </summary>
        /// <param name="cluster">Cluster.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The cluster fixture.</returns>
        public static async Task<NfsCluster> CreateAsync(TwoNodeCluster cluster, CancellationToken token)
        {
            string container = "nfs" + Guid.NewGuid().ToString("N").Substring(0, 12);
            using (HttpClient http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + cluster.SettingsA.Rest.Port) })
            {
                await NfsNode.CreateContainerAsync(http, container, token).ConfigureAwait(false);
            }
            NfsExport export = await cluster.NodeA.NfsExports!.CreateAsync(new NfsExportRequest
            {
                Name = container,
                ContainerName = container,
                ClientNetworks = new List<string> { _Loopback },
                Squash = NfsSquashEnum.None
            }, token).ConfigureAwait(false);
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(_ExportWaitMs);
            while (await NfsTestMount.TryMountAsync(_Loopback, cluster.SettingsB.Nfs.Port, cluster.SettingsB.Nfs.MountPort, "/" + container, token).ConfigureAwait(false) != OpenNfsMountV3Status.Ok)
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("Node B did not serve export " + container + " within " + _ExportWaitMs + " ms.");
                await Task.Delay(_PollMs, token).ConfigureAwait(false);
            }
            return new NfsCluster(container, export.Id);
        }

        /// <summary>
        /// Run one SQL statement against the cluster's database.
        /// </summary>
        /// <param name="cluster">Cluster.</param>
        /// <param name="sql">Statement.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows affected.</returns>
        public static async Task<int> ExecAsync(TwoNodeCluster cluster, string sql, CancellationToken token)
        {
            await using (IMetadataDatabaseDriver driver = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(cluster.DatabaseName), null, token).ConfigureAwait(false))
            {
                return await DurableTestHelper.ExecAsync(driver, sql, token).ConfigureAwait(false);
            }
        }

        #endregion
    }
}
