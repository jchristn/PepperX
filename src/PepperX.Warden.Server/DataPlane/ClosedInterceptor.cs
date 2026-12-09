namespace PepperX.Warden.Server.DataPlane
{
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;

    /// <summary>
    /// Closes the WebSocket with 1008 (policy violation) on the first message in either direction.
    /// </summary>
    public sealed class ClosedInterceptor : IWebSocketInterceptor
    {
        /// <inheritdoc />
        public Task<WebSocketVerdict> OnClientMessageAsync(WebSocketMessage message, CancellationToken token)
        {
            return Task.FromResult(WebSocketVerdict.Close(1008, "Surface not available."));
        }

        /// <inheritdoc />
        public Task<WebSocketVerdict> OnOriginMessageAsync(WebSocketMessage message, CancellationToken token)
        {
            return Task.FromResult(WebSocketVerdict.Close(1008, "Surface not available."));
        }
    }
}
