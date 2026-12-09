namespace PepperX.Warden.Server.DataPlane
{
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Tcp;

    /// <summary>
    /// Closes the connection at once.
    /// </summary>
    public sealed class ClosedTcpHandler : ITcpSessionHandler
    {
        /// <inheritdoc />
        public Task RunAsync(TcpSessionContext context, CancellationToken token)
        {
            return Task.CompletedTask;
        }
    }
}
