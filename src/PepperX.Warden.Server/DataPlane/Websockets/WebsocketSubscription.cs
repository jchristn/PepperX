namespace PepperX.Warden.Server.DataPlane.Websockets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Server.DataPlane.Rest;

    /// <summary>
    /// One event subscription on a WebSocket connection (W11.2, W11.3): the containers it was granted when it was made
    /// (the named ones, or every container the caller could read at that moment) and, of those, the ones the caller may
    /// still read. Events for any other container are dropped. Thread-safe: <see cref="Allowed"/> is replaced whole.
    /// </summary>
    public sealed class WebsocketSubscription
    {
        /// <summary>
        /// The containers the subscription was made for. Never null.
        /// </summary>
        public IReadOnlyList<FrontendContainer> Containers { get; }

        /// <summary>
        /// Backend name to the tenant's view, for every container whose events are delivered now. Never null.
        /// </summary>
        public IReadOnlyDictionary<string, RestContainerRef> Allowed
        {
            get
            {
                return _Allowed;
            }
        }

        private volatile Dictionary<string, RestContainerRef> _Allowed;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="containers">The containers the subscription was made for.</param>
        /// <exception cref="ArgumentNullException"><paramref name="containers"/> is null.</exception>
        public WebsocketSubscription(IReadOnlyList<FrontendContainer> containers)
        {
            Containers = containers ?? throw new ArgumentNullException(nameof(containers));
            _Allowed = Map(containers);
        }

        /// <summary>
        /// Replace the containers whose events are delivered (after an authorization change).
        /// </summary>
        /// <param name="readable">The subscription's containers the caller may still read.</param>
        /// <exception cref="ArgumentNullException"><paramref name="readable"/> is null.</exception>
        public void Restrict(IReadOnlyList<FrontendContainer> readable)
        {
            ArgumentNullException.ThrowIfNull(readable);
            _Allowed = Map(readable);
        }

        private static Dictionary<string, RestContainerRef> Map(IReadOnlyList<FrontendContainer> containers)
        {
            Dictionary<string, RestContainerRef> map = new Dictionary<string, RestContainerRef>(StringComparer.Ordinal);
            foreach (FrontendContainer container in containers)
            {
                RestContainerRef view = new RestContainerRef(container);
                if (!String.IsNullOrEmpty(view.BackendName)) map[view.BackendName] = view;
            }

            return map;
        }
    }
}
