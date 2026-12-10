namespace PepperX.Warden.Core.Backend
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Threading;

    /// <summary>
    /// The nodes Warden calls directly, in order, with the one in use. A caller starts with <see cref="Current"/> and,
    /// when it cannot connect, reports it with <see cref="Failed"/> and moves to the next, so every caller sticks to a
    /// node that works until it stops working. With a static node list (<c>Backend.Nodes</c>) there is one endpoint per
    /// node; with a hostname there is one endpoint, and DNS spreads the connections. Thread-safe.
    /// </summary>
    public sealed class NodeEndpointList
    {
        /// <summary>
        /// The endpoints, in configured order. Never null or empty.
        /// </summary>
        public IReadOnlyList<NodeEndpoint> Endpoints
        {
            get
            {
                return _Endpoints;
            }
        }

        /// <summary>
        /// The endpoint in use.
        /// </summary>
        public NodeEndpoint Current
        {
            get
            {
                return _Endpoints[Volatile.Read(ref _Index)];
            }
        }

        private readonly List<NodeEndpoint> _Endpoints;
        private int _Index = 0;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="endpoints">The endpoints, in order.</param>
        /// <exception cref="ArgumentNullException"><paramref name="endpoints"/> is null.</exception>
        /// <exception cref="ArgumentException"><paramref name="endpoints"/> is empty or holds a null.</exception>
        public NodeEndpointList(IEnumerable<NodeEndpoint> endpoints)
        {
            ArgumentNullException.ThrowIfNull(endpoints);
            _Endpoints = new List<NodeEndpoint>();
            foreach (NodeEndpoint endpoint in endpoints)
            {
                if (endpoint == null) throw new ArgumentException("An endpoint is null.", nameof(endpoints));
                _Endpoints.Add(endpoint);
            }

            if (_Endpoints.Count == 0) throw new ArgumentException("At least one endpoint is required.", nameof(endpoints));
        }

        /// <summary>
        /// A list of one endpoint.
        /// </summary>
        /// <param name="host">Host name or address.</param>
        /// <param name="port">Port.</param>
        /// <returns>The list.</returns>
        public static NodeEndpointList Single(string host, int port)
        {
            return new NodeEndpointList(new NodeEndpoint[] { new NodeEndpoint(host, port) });
        }

        /// <summary>
        /// The endpoints in the order to try them: <see cref="Current"/> first, then the others in configured order.
        /// </summary>
        /// <returns>A new list. Never null or empty.</returns>
        public List<NodeEndpoint> InOrder()
        {
            int start = Volatile.Read(ref _Index);
            List<NodeEndpoint> order = new List<NodeEndpoint>(_Endpoints.Count);
            for (int i = 0; i < _Endpoints.Count; i++) order.Add(_Endpoints[(start + i) % _Endpoints.Count]);
            return order;
        }

        /// <summary>
        /// Report that <paramref name="endpoint"/> could not be reached: when it is <see cref="Current"/>, the next
        /// endpoint becomes current. A report about an endpoint that is no longer current changes nothing, so callers
        /// that fail at the same moment move on once.
        /// </summary>
        /// <param name="endpoint">The endpoint that failed.</param>
        public void Failed(NodeEndpoint endpoint)
        {
            if (endpoint == null || _Endpoints.Count < 2) return;
            int index = _Endpoints.IndexOf(endpoint);
            if (index < 0) return;
            Interlocked.CompareExchange(ref _Index, (index + 1) % _Endpoints.Count, index);
        }

        /// <summary>
        /// Report that <paramref name="endpoint"/> answered: it becomes <see cref="Current"/>.
        /// </summary>
        /// <param name="endpoint">The endpoint that answered.</param>
        public void Succeeded(NodeEndpoint endpoint)
        {
            if (endpoint == null || _Endpoints.Count < 2) return;
            int index = _Endpoints.IndexOf(endpoint);
            if (index >= 0) Volatile.Write(ref _Index, index);
        }

        /// <summary>
        /// Whether an HTTP failure happened before the node received the request (the connection or the name lookup
        /// failed), so the request can go to another node whatever its method.
        /// </summary>
        /// <param name="exception">The failure.</param>
        /// <returns>True for a connect or name resolution failure.</returns>
        public static bool IsConnectFailure(HttpRequestException exception)
        {
            ArgumentNullException.ThrowIfNull(exception);
            return exception.HttpRequestError == HttpRequestError.ConnectionError || exception.HttpRequestError == HttpRequestError.NameResolutionError;
        }
    }
}
