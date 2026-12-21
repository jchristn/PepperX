namespace PepperX.Warden.Server.DataPlane.Resp
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// Resolves the containers a RESP connection selects (W12.4, W7.5): a per-tenant database index (<c>SELECT n</c>)
    /// or a frontend container name (<c>PEPPERX.SELECT name</c>) to the backend container Warden selects on the node
    /// with <c>PEPPERX.SELECT &lt;backend&gt;</c> (P1). The container namespace (W7) implements it; the RESP handler only
    /// calls it. Implementations must be thread-safe: every connection calls them concurrently.
    /// </summary>
    public interface IRespContainerResolver
    {
        /// <summary>
        /// Resolve a database index of the caller's tenant.
        /// </summary>
        /// <param name="context">The authenticated connection: tenant (<see cref="RequestContext.TenantId"/>, never null
        /// when called) and principal. Read-only for the resolver.</param>
        /// <param name="index">Index, from 0 to <c>Namespace.RespDatabasesPerTenant</c> minus 1 (Warden checks the
        /// range before calling).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The target, or null when the index maps to no container and the principal may not create one.</returns>
        Task<RespContainerTarget?> ResolveIndexAsync(RequestContext context, int index, CancellationToken token);

        /// <summary>
        /// Resolve a frontend container name of the caller's tenant.
        /// </summary>
        /// <param name="context">The authenticated connection, as for <see cref="ResolveIndexAsync"/>.</param>
        /// <param name="name">Frontend name as the client sent it (not validated by Warden).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The target, or null when the tenant has no such container and the principal may not create it, or
        /// the name is invalid or reserved.</returns>
        Task<RespContainerTarget?> ResolveNameAsync(RequestContext context, string name, CancellationToken token);

        /// <summary>
        /// Find a container of the caller's tenant whose snapshots a <c>PEPPERX.SNAPSHOT.SELECT</c> reads: an existing
        /// one, or one the tenant deleted whose snapshots it still owns. Never creates a container. The default resolves
        /// like <see cref="ResolveNameAsync"/>.
        /// </summary>
        /// <param name="context">The authenticated connection.</param>
        /// <param name="name">Frontend name as the client sent it.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The target, or null.</returns>
        Task<RespContainerTarget?> FindSnapshotContainerAsync(RequestContext context, string name, CancellationToken token)
        {
            return ResolveNameAsync(context, name, token);
        }

        /// <summary>
        /// Every database index of the caller's tenant that selects a container now. Creates nothing and checks no
        /// permission.
        /// </summary>
        /// <param name="context">The authenticated connection, as for <see cref="ResolveIndexAsync"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The targets by index. Never null.</returns>
        Task<SortedDictionary<int, RespContainerTarget>> ListIndexesAsync(RequestContext context, CancellationToken token);
    }
}
