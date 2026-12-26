namespace PepperX.Core.FileState
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Instances of servers outside the cluster: which secret and token each has, and its lease.
    /// </summary>
    public interface IFileStateOwnerStore
    {
        /// <summary>
        /// Register an instance, or take it over with a new token when the secret is the one it was first registered with. Changes
        /// guarded by an earlier token are refused from then on. The order of changes starts again.
        /// </summary>
        /// <param name="protocol">Nfs or Smb.</param>
        /// <param name="instanceId">Instance.</param>
        /// <param name="secretHash">SHA-256 of the secret.</param>
        /// <param name="tokenHash">SHA-256 of the new token.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Whether it was accepted.</returns>
        Task<FileStateRegistration> TakeAsync(string protocol, string instanceId, byte[] secretHash, byte[] tokenHash, CancellationToken token);

        /// <summary>
        /// Give the instance a lease, or extend it.
        /// </summary>
        /// <param name="protocol">Nfs or Smb.</param>
        /// <param name="guard">Instance and token.</param>
        /// <param name="lease">Length of the lease.</param>
        /// <param name="start">True to start a lease; false to extend one that has not ended.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when the token is not current, or the lease ended.</returns>
        Task<bool> LeaseAsync(string protocol, FileStateGuard guard, TimeSpan lease, bool start, CancellationToken token);

        /// <summary>
        /// Whether the token is current and the lease has not ended.
        /// </summary>
        /// <param name="protocol">Nfs or Smb.</param>
        /// <param name="guard">Instance and token.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when it is.</returns>
        Task<bool> IsLiveAsync(string protocol, FileStateGuard guard, CancellationToken token);

        /// <summary>
        /// Forget an instance: its secret, its token, and its order of changes.
        /// </summary>
        /// <param name="protocol">Nfs or Smb.</param>
        /// <param name="guard">Instance and token.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when the token is not current.</returns>
        Task<bool> ForgetAsync(string protocol, FileStateGuard guard, CancellationToken token);

        /// <summary>
        /// Remove the order of items that did not change for a while, and instances not seen for a month.
        /// </summary>
        /// <param name="itemsBefore">Remove items last changed before this time.</param>
        /// <param name="instancesBefore">Remove instances without a lease last seen before this time.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows removed.</returns>
        Task<int> PurgeAsync(DateTimeOffset itemsBefore, DateTimeOffset instancesBefore, CancellationToken token);
    }
}
