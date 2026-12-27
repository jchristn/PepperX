namespace PepperX.Core.FileState
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;

    /// <summary>
    /// Finds the objects of a change that have caching grants, of any file protocol.
    /// </summary>
    public interface ICachingGrantIndex
    {
        /// <summary>
        /// Whether objects of a container can have grants. It is asked for every write of every protocol, and answers from memory.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <param name="except">A protocol whose grants do not matter to the caller; null for none.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False only if there is none and none can be granted before the caller's change commits and is checked again.</returns>
        ValueTask<bool> MayHoldAsync(string containerId, FileStateProtocolEnum? except, CancellationToken token);

        /// <summary>
        /// The objects behind some keys and object IDs, and the folders whose listings show them. For a key that is not there, the
        /// folder is the nearest one that is.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <param name="keys">Keys; a folder's ends with a slash.</param>
        /// <param name="objectIds">Object IDs.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Objects and folders.</returns>
        Task<List<CachingTarget>> FindAsync(string containerId, IReadOnlyCollection<string> keys, IReadOnlyCollection<long> objectIds, CancellationToken token);

        /// <summary>
        /// Every object of a container that has a grant.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Object IDs.</returns>
        Task<List<long>> ListAsync(string containerId, CancellationToken token);
    }
}
