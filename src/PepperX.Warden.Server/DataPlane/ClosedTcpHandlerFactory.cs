namespace PepperX.Warden.Server.DataPlane
{
    using Switchboard.Core.Tcp;

    /// <summary>
    /// Fail-closed TCP session handler factory for a surface whose handler is not built yet: the connection closes
    /// without reaching a node. Registered so the key resolves (no <c>HookHandlerNotRegistered</c>).
    /// </summary>
    public sealed class ClosedTcpHandlerFactory : ITcpSessionHandlerFactory
    {
        /// <inheritdoc />
        public ITcpSessionHandler Create(TcpSessionContext context)
        {
            return new ClosedTcpHandler();
        }
    }
}
