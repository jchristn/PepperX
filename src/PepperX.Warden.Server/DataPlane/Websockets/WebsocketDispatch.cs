namespace PepperX.Warden.Server.DataPlane.Websockets
{
    using System;
    using System.Text.Json.Nodes;

    /// <summary>
    /// What Warden does with one client request (W11.2): answer it itself (<see cref="Reply"/>, a response envelope
    /// without its request ID) or send the node a canonical envelope (<see cref="Forward"/>) and remember how to treat
    /// the response (<see cref="Pending"/>). Not thread-safe.
    /// </summary>
    public sealed class WebsocketDispatch
    {
        /// <summary>
        /// The answer, or null when forwarding.
        /// </summary>
        public JsonObject? Reply { get; }

        /// <summary>
        /// The answer's status code; zero when forwarding.
        /// </summary>
        public int Status { get; }

        /// <summary>
        /// The envelope for the node, without its request ID, or null when answering.
        /// </summary>
        public JsonObject? Forward { get; }

        /// <summary>
        /// The pending request for <see cref="Forward"/>, or null when answering.
        /// </summary>
        public WebsocketPending? Pending { get; }

        private WebsocketDispatch(JsonObject? reply, int status, JsonObject? forward, WebsocketPending? pending)
        {
            Reply = reply;
            Status = status;
            Forward = forward;
            Pending = pending;
        }

        /// <summary>
        /// Answer the client.
        /// </summary>
        /// <param name="reply">Response envelope, without its request ID.</param>
        /// <param name="status">Its status code.</param>
        /// <returns>The dispatch. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="reply"/> is null.</exception>
        public static WebsocketDispatch Answer(JsonObject reply, int status)
        {
            ArgumentNullException.ThrowIfNull(reply);
            return new WebsocketDispatch(reply, status, null, null);
        }

        /// <summary>
        /// Send the node an envelope.
        /// </summary>
        /// <param name="forward">Canonical envelope, without its request ID.</param>
        /// <param name="pending">How to treat the response.</param>
        /// <returns>The dispatch. Never null.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static WebsocketDispatch Send(JsonObject forward, WebsocketPending pending)
        {
            ArgumentNullException.ThrowIfNull(forward);
            ArgumentNullException.ThrowIfNull(pending);
            return new WebsocketDispatch(null, 0, forward, pending);
        }
    }
}
