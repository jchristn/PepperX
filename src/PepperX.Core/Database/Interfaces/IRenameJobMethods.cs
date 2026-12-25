namespace PepperX.Core.Database.Interfaces
{
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;

    /// <summary>
    /// The database side of the <c>Rename</c> job kind (FILE_PROTOCOLS_PLAN.md F25, F27): a batch of a folder rename's rewrite of
    /// stored keys, and the release of a container's old prefixes once none of its rename jobs is open. The jobs themselves are
    /// rows of the job table (<see cref="IJobMethods"/>). Durable mode only: Memory mode renames in place.
    /// </summary>
    public interface IRenameJobMethods
    {
        /// <summary>
        /// Run one batch of a rename job the controller holds: rewrite the next stored keys under the moved folder, advance the
        /// cursor, count the progress, and renew the lease, in one transaction fenced by the lease epoch; complete the job when
        /// nothing is left.
        /// </summary>
        /// <param name="jobId">Job.</param>
        /// <param name="nodeId">Controller.</param>
        /// <param name="leaseEpoch">Epoch of the claim.</param>
        /// <param name="batchKeys">Names a batch.</param>
        /// <param name="leaseSeconds">Lease length.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The batch's outcome.</returns>
        Task<RenameJobBatchResult> RunBatchAsync(string jobId, string nodeId, long leaseEpoch, int batchKeys, int leaseSeconds, CancellationToken token = default);

        /// <summary>
        /// Forget the old prefixes of every container none of whose rename jobs is open any more.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Containers released.</returns>
        Task<int> SweepPrefixesAsync(CancellationToken token = default);

        /// <summary>
        /// Whether a container has a move whose stored keys may still be stale.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True while a rename job of the container is open (or its prefixes are not yet released).</returns>
        Task<bool> IsMovingAsync(string containerId, CancellationToken token = default);
    }
}
