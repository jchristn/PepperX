namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Backend;
    using PepperX.Warden.Core.Responses;

    /// <summary>
    /// Readiness check that passes when at least one PepperX node answers its health route. The node hostname is
    /// resolved on every check and every address is probed, so a compose service with several replicas
    /// (<c>node</c>) counts each replica. With a static node list, each listed node is probed. This type is
    /// thread-safe.
    /// </summary>
    public class NodeHealthCheck : IReadinessCheck, IDisposable
    {
        /// <summary>
        /// Name reported in the readiness response: <c>nodes</c>.
        /// </summary>
        public string Name
        {
            get
            {
                return "nodes";
            }
        }

        private readonly string _Hostname = String.Empty;
        private readonly int _Port = 0;
        private readonly List<NodeEndpoint>? _Nodes = null;
        private readonly HttpClient _Http;
        private bool _Disposed = false;

        /// <summary>
        /// Instantiate the check.
        /// </summary>
        /// <param name="hostname">Node hostname or address, for example <c>node</c> or <c>127.0.0.1</c>.</param>
        /// <param name="port">Node REST port. Minimum 1, maximum 65535.</param>
        /// <param name="timeoutMs">Per-probe timeout in milliseconds. Minimum 100.</param>
        /// <exception cref="ArgumentNullException"><paramref name="hostname"/> is null or empty.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="port"/> or <paramref name="timeoutMs"/> is out of range.</exception>
        public NodeHealthCheck(string hostname, int port, int timeoutMs)
        {
            if (String.IsNullOrWhiteSpace(hostname)) throw new ArgumentNullException(nameof(hostname));
            if (port < 1 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port), "port must be between 1 and 65535.");
            if (timeoutMs < 100) throw new ArgumentOutOfRangeException(nameof(timeoutMs), "timeoutMs must be at least 100.");

            _Hostname = hostname;
            _Port = port;
            _Http = new HttpClient();
            _Http.Timeout = TimeSpan.FromMilliseconds(timeoutMs);
        }

        /// <summary>
        /// Instantiate the check over a static list of nodes (<c>Backend.Nodes</c>): every listed node's REST endpoint is
        /// probed.
        /// </summary>
        /// <param name="nodes">The nodes' REST endpoints.</param>
        /// <param name="timeoutMs">Per-probe timeout in milliseconds. Minimum 100.</param>
        /// <exception cref="ArgumentNullException"><paramref name="nodes"/> is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeoutMs"/> is out of range.</exception>
        public NodeHealthCheck(NodeEndpointList nodes, int timeoutMs)
        {
            ArgumentNullException.ThrowIfNull(nodes);
            if (timeoutMs < 100) throw new ArgumentOutOfRangeException(nameof(timeoutMs), "timeoutMs must be at least 100.");
            _Nodes = new List<NodeEndpoint>(nodes.Endpoints);
            _Http = new HttpClient();
            _Http.Timeout = TimeSpan.FromMilliseconds(timeoutMs);
        }

        /// <summary>
        /// Probe every address the hostname resolves to, or every listed node.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Ready when at least one node answers 200. Never null.</returns>
        public async Task<ReadinessCheckResult> CheckAsync(CancellationToken token)
        {
            List<string> targets = new List<string>();
            if (_Nodes != null)
            {
                foreach (NodeEndpoint node in _Nodes) targets.Add(node.HttpBaseUrl);
            }
            else
            {
                foreach (string host in await ResolveAsync(token).ConfigureAwait(false)) targets.Add("http://" + host + ":" + _Port);
            }

            if (targets.Count == 0)
            {
                return new ReadinessCheckResult(Name, false, "'" + _Hostname + "' did not resolve to any address");
            }

            List<Task<bool>> probes = new List<Task<bool>>();
            foreach (string target in targets)
            {
                probes.Add(ProbeAsync(target, token));
            }

            bool[] results = await Task.WhenAll(probes).ConfigureAwait(false);
            int healthy = 0;
            foreach (bool ok in results)
            {
                if (ok) healthy++;
            }

            return new ReadinessCheckResult(Name, healthy > 0, healthy + " of " + targets.Count + " nodes healthy");
        }

        /// <summary>
        /// Release the HTTP client.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Release resources.
        /// </summary>
        /// <param name="disposing">True when called from <see cref="Dispose()"/>.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (_Disposed) return;
            if (disposing) _Http.Dispose();
            _Disposed = true;
        }

        private async Task<List<string>> ResolveAsync(CancellationToken token)
        {
            List<string> targets = new List<string>();
            IPAddress? literal;
            if (IPAddress.TryParse(_Hostname, out literal))
            {
                targets.Add(FormatHost(literal));
                return targets;
            }

            try
            {
                IPAddress[] addresses = await Dns.GetHostAddressesAsync(_Hostname, token).ConfigureAwait(false);
                foreach (IPAddress address in addresses)
                {
                    if (address.AddressFamily != AddressFamily.InterNetwork && address.AddressFamily != AddressFamily.InterNetworkV6) continue;
                    string host = FormatHost(address);
                    if (!targets.Contains(host)) targets.Add(host);
                }
            }
            catch (SocketException)
            {
            }

            return targets;
        }

        private async Task<bool> ProbeAsync(string baseUrl, CancellationToken token)
        {
            string url = baseUrl + Constants.NodeHealthPath;
            try
            {
                using (HttpResponseMessage response = await _Http.GetAsync(url, token).ConfigureAwait(false))
                {
                    return response.StatusCode == HttpStatusCode.OK;
                }
            }
            catch (HttpRequestException)
            {
                return false;
            }
            catch (TaskCanceledException) when (!token.IsCancellationRequested)
            {
                return false;
            }
        }

        private static string FormatHost(IPAddress address)
        {
            return address.AddressFamily == AddressFamily.InterNetworkV6 ? "[" + address.ToString() + "]" : address.ToString();
        }
    }
}
