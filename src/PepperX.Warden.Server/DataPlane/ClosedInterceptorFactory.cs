namespace PepperX.Warden.Server.DataPlane
{
    using Switchboard.Core;

    /// <summary>
    /// Fail-closed WebSocket interceptor factory for a surface whose interceptor is not built yet: every message
    /// closes the connection with 1008. Registered so the key resolves.
    /// </summary>
    public sealed class ClosedInterceptorFactory : IWebSocketInterceptorFactory
    {
        /// <inheritdoc />
        public IWebSocketInterceptor Create(WebSocketInterceptorContext context)
        {
            return new ClosedInterceptor();
        }
    }
}
