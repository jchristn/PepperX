namespace PepperX.Warden.Server.DataPlane.Websockets
{
    using System;
    using PepperX.Warden.Server.DataPlane.Rest;

    /// <summary>
    /// A request forwarded to the node whose response has not arrived yet (W11.3): the client's own request ID (Warden
    /// sends its own, so a client cannot make two responses share one), how to rewrite the response, the containers it
    /// may name, and what a successful <c>Subscribe</c> or <c>Unsubscribe</c> changes on the connection. Not changed
    /// after it is registered.
    /// </summary>
    public sealed class WebsocketPending
    {
        /// <summary>
        /// The client's request ID, restored on the response; null when the client sent none.
        /// </summary>
        public string? ClientRequestId { get; }

        /// <summary>
        /// The operation, canonical name. Never null.
        /// </summary>
        public string Operation { get; }

        /// <summary>
        /// The request's state: its rewrite mode and the containers its response may name. Never null.
        /// </summary>
        public RestRequestState State { get; }

        /// <summary>
        /// The subscription a successful <c>Subscribe</c> registers, or null.
        /// </summary>
        public WebsocketSubscription? Subscription { get; set; } = null;

        /// <summary>
        /// For <c>Unsubscribe</c>: the subscription it ends, or null for every subscription on the connection.
        /// </summary>
        public string? UnsubscribeId { get; set; } = null;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="clientRequestId">The client's request ID, or null.</param>
        /// <param name="operation">Operation.</param>
        /// <param name="state">Request state.</param>
        /// <exception cref="ArgumentNullException"><paramref name="operation"/> or <paramref name="state"/> is null.</exception>
        public WebsocketPending(string? clientRequestId, string operation, RestRequestState state)
        {
            ClientRequestId = clientRequestId;
            Operation = operation ?? throw new ArgumentNullException(nameof(operation));
            State = state ?? throw new ArgumentNullException(nameof(state));
        }
    }
}
