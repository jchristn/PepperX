namespace PepperX.Warden.Core.Backend
{
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Models;

    /// <summary>
    /// The open files and locks of NFS and SMB clients on the nodes (archive/FILE_PROTOCOLS_PLAN.md FP16.6).
    /// </summary>
    public interface IBackendFileHoldClient
    {
        /// <summary>
        /// List open files and locks.
        /// </summary>
        /// <param name="query">Query, with the containers' names on the nodes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The page.</returns>
        /// <exception cref="BackendUnavailableException">No node answered.</exception>
        /// <exception cref="System.ArgumentException">The nodes refused the query.</exception>
        Task<EnumerationResult<FileHold>> ListHoldsAsync(FileHoldQuery query, CancellationToken token = default);

        /// <summary>
        /// Release an open file or lock, or everything a client holds.
        /// </summary>
        /// <param name="request">Request, with the containers' names on the nodes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The outcome, or null when nothing in the containers matches.</returns>
        /// <exception cref="BackendUnavailableException">No node answered.</exception>
        /// <exception cref="System.ArgumentException">The nodes refused the request.</exception>
        Task<FileHoldReleaseResult?> ReleaseHoldsAsync(FileHoldReleaseRequest request, CancellationToken token = default);
    }
}
