namespace PepperX.Warden.Server.DataPlane.Resp
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// The fail-closed resolver used until the container namespace (W7) is wired: nothing resolves, so a tenant
    /// connection authenticates but has no container selected, and every container command is denied (D6).
    /// Thread-safe.
    /// </summary>
    public sealed class UnavailableRespContainerResolver : IRespContainerResolver
    {
        /// <inheritdoc />
        public Task<RespContainerTarget?> ResolveIndexAsync(RequestContext context, int index, CancellationToken token)
        {
            return Task.FromResult<RespContainerTarget?>(null);
        }

        /// <inheritdoc />
        public Task<RespContainerTarget?> ResolveNameAsync(RequestContext context, string name, CancellationToken token)
        {
            return Task.FromResult<RespContainerTarget?>(null);
        }

        /// <inheritdoc />
        public Task<SortedDictionary<int, RespContainerTarget>> ListIndexesAsync(RequestContext context, CancellationToken token)
        {
            return Task.FromResult(new SortedDictionary<int, RespContainerTarget>());
        }
    }
}
