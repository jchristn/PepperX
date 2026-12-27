namespace PepperX.Core.Nfs
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Rpc.Transport;
    using OpenNFS.Server;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;

    /// <summary>
    /// What the NFS listeners of a node and of Warden have in common.
    /// </summary>
    public static class NfsListeners
    {
        #region Public-Methods

        /// <summary>
        /// The library's PROXY protocol settings. A trusted proxy may connect without a header, as its health checks do.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <returns>The library's settings.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        public static RpcProxyProtocolOptions ProxyProtocolOf(ProxyProtocolSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            List<IPNetwork> trusted = new List<IPNetwork>();
            foreach (string entry in settings.TrustedProxies)
            {
                if (NfsExportService.TryParseNetwork(entry, out IPNetwork network)) trusted.Add(network);
            }
            return new RpcProxyProtocolOptions
            {
                TrustedNetworks = trusted,
                HeaderTimeout = TimeSpan.FromMilliseconds(settings.HeaderTimeoutMs),
                AllowMissingHeader = true
            };
        }

        /// <summary>
        /// Start an NFS server, without rpcbind when only its port cannot be had: the host may run an rpcbind of its own, or not let
        /// this process use a port under 1024, and NFSv4 needs none.
        /// </summary>
        /// <param name="build">Builds the server; its argument is whether with rpcbind. Called again for the second try.</param>
        /// <param name="rpcBind">Whether rpcbind is wanted.</param>
        /// <param name="withoutRpcBind">Told why rpcbind is not served.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The started server.</returns>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        /// <exception cref="OpenNfsServerException">The server could not start without rpcbind either.</exception>
        public static async Task<OpenNfsServerApplication> StartAsync(Func<bool, OpenNfsServerApplication> build, bool rpcBind, Action<SocketException> withoutRpcBind, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(build);
            ArgumentNullException.ThrowIfNull(withoutRpcBind);
            SocketException? refused = null;
            while (true)
            {
                OpenNfsServerApplication app = build(rpcBind && refused == null);
                try
                {
                    await app.StartAsync(token).ConfigureAwait(false);
                    if (refused != null) withoutRpcBind(refused);
                    return app;
                }
                catch (Exception ex)
                {
                    await app.DisposeAsync().ConfigureAwait(false);
                    if (!rpcBind || refused != null || ex is not OpenNfsServerException || ex.InnerException is not SocketException socket) throw;
                    refused = socket;
                }
            }
        }

        #endregion
    }
}
