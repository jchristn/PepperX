namespace PepperX.Warden.Core.Backend
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The nodes Warden's file servers call, one at a time. A node buffers the writes of a file until their commit, so the writes and
    /// the commit have to reach the same node. A static list (<see cref="NodeEndpointList"/>) does that by itself. A host name
    /// that stands for several nodes does not, because each new connection may get another of its addresses: here the name is
    /// resolved to its addresses, and one of them is used until it cannot be connected to. Thread-safe.
    /// </summary>
    public sealed class StickyNodeEndpoints
    {
        /// <summary>
        /// The host name the addresses belong to, with the port, for the <c>Host</c> header; null for a static list or an address.
        /// </summary>
        public string? HostHeader { get; }

        private readonly NodeEndpointList _Nodes;
        private readonly Func<string, CancellationToken, Task<IPAddress[]>> _Resolve;
        private readonly object _Lock = new object();
        private List<NodeEndpoint> _Addresses = new List<NodeEndpoint>();

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="nodes">The configured nodes.</param>
        /// <param name="resolve">Resolves a host name to its addresses. Default DNS.</param>
        /// <exception cref="ArgumentNullException"><paramref name="nodes"/> is null.</exception>
        public StickyNodeEndpoints(NodeEndpointList nodes, Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null)
        {
            _Nodes = nodes ?? throw new ArgumentNullException(nameof(nodes));
            _Resolve = resolve ?? Dns.GetHostAddressesAsync;
            if (nodes.Endpoints.Count == 1 && !IPAddress.TryParse(nodes.Endpoints[0].Host, out _)) HostHeader = nodes.Endpoints[0].ToString();
        }

        /// <summary>
        /// The nodes in the order to try them, the one in use first.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A new list. Never null or empty.</returns>
        /// <exception cref="SocketException">The host name does not resolve.</exception>
        public async Task<List<NodeEndpoint>> InOrderAsync(CancellationToken token)
        {
            if (HostHeader == null) return _Nodes.InOrder();
            lock (_Lock)
            {
                if (_Addresses.Count > 0) return new List<NodeEndpoint>(_Addresses);
            }

            List<NodeEndpoint> resolved = await ResolveAsync(token).ConfigureAwait(false);
            lock (_Lock)
            {
                // Calls that start together resolve together, and DNS may answer each in another order: the first answer counts.
                if (_Addresses.Count == 0) _Addresses = resolved;
                return new List<NodeEndpoint>(_Addresses);
            }
        }

        /// <summary>
        /// Resolve the host name again after none of the known addresses could be connected to, for nodes that came back elsewhere.
        /// </summary>
        /// <param name="tried">The nodes already tried.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The addresses not tried yet. Never null; empty when there are none, and for a static list.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="tried"/> is null.</exception>
        /// <exception cref="SocketException">The host name does not resolve.</exception>
        public async Task<List<NodeEndpoint>> RefreshAsync(IReadOnlyCollection<NodeEndpoint> tried, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(tried);
            if (HostHeader == null) return new List<NodeEndpoint>();
            HashSet<string> known = new HashSet<string>(StringComparer.Ordinal);
            foreach (NodeEndpoint node in tried) known.Add(node.Host);
            List<NodeEndpoint> untried = await ResolveAsync(token).ConfigureAwait(false);
            untried.RemoveAll(node => known.Contains(node.Host));
            lock (_Lock)
            {
                // Another call may have found a working node meanwhile; it is first then, and stays.
                if (_Addresses.Count > 0 && !known.Contains(_Addresses[0].Host)) return new List<NodeEndpoint>(_Addresses);
                _Addresses = new List<NodeEndpoint>(untried);
            }

            return untried;
        }

        /// <summary>
        /// Report that a node could not be connected to: when it is the one in use, the next one is used.
        /// </summary>
        /// <param name="node">The node.</param>
        public void Failed(NodeEndpoint node)
        {
            if (node == null) return;
            if (HostHeader == null)
            {
                _Nodes.Failed(node);
                return;
            }

            lock (_Lock)
            {
                if (_Addresses.Count < 2 || !String.Equals(_Addresses[0].Host, node.Host, StringComparison.Ordinal)) return;
                NodeEndpoint first = _Addresses[0];
                _Addresses.RemoveAt(0);
                _Addresses.Add(first);
            }
        }

        /// <summary>
        /// Report that a node answered.
        /// </summary>
        /// <param name="node">The node.</param>
        public void Succeeded(NodeEndpoint node)
        {
            // By host name the node in use changes only when it fails, so a late answer of an earlier one does not bring it back.
            if (HostHeader == null) _Nodes.Succeeded(node);
        }

        private async Task<List<NodeEndpoint>> ResolveAsync(CancellationToken token)
        {
            NodeEndpoint named = _Nodes.Endpoints[0];
            List<NodeEndpoint> resolved = new List<NodeEndpoint>();
            foreach (IPAddress address in await _Resolve(named.Host, token).ConfigureAwait(false)) resolved.Add(new NodeEndpoint(address.ToString(), named.Port));
            if (resolved.Count == 0) throw new SocketException((int)SocketError.HostNotFound);
            return resolved;
        }
    }
}
