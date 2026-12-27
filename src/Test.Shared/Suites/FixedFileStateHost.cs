namespace Test.Shared.Suites
{
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;
    using PepperX.Warden.Server.DataPlane;

    /// <summary>
    /// A server outside the cluster with one name and nothing to start.
    /// </summary>
    internal sealed class FixedFileStateHost : IFileStateHost
    {
        private readonly FileStateIdentity _Identity;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="id">Instance ID.</param>
        /// <param name="secret">Its secret.</param>
        public FixedFileStateHost(string id, string secret)
        {
            _Identity = new FileStateIdentity(id, secret);
        }

        /// <inheritdoc />
        public Task<FileStateIdentity> IdentifyAsync(string? refused, CancellationToken token)
        {
            return Task.FromResult(_Identity);
        }

        /// <inheritdoc />
        public Task RegisteredAsync(FileStateInstance instance, bool again, CancellationToken token)
        {
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task ReadyAsync(bool again, CancellationToken token)
        {
            return Task.CompletedTask;
        }
    }
}
