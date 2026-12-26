namespace PepperX.Core.FileState
{
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;

    /// <summary>
    /// A file protocol that lets its clients cache, and takes that back when something else needs the file (FILE_PROTOCOLS_PLAN.md
    /// FP13). <see cref="CachingGrantService"/> asks every one before and after each change, whatever protocol the change came over.
    /// </summary>
    public interface ICachingGrantHolder
    {
        /// <summary>
        /// The protocol. Changes its own clients make are not brought to it: its server has dealt with them, on every node.
        /// </summary>
        FileStateProtocolEnum Protocol { get; }

        /// <summary>
        /// Whether a client of this node holds a grant on an object that an access conflicts with. It is asked for every read and
        /// write of a file, so it must answer from memory. It may say yes when the grant has just gone, but never no while one is held.
        /// </summary>
        /// <param name="objectId">Object.</param>
        /// <param name="conflict">The access.</param>
        /// <returns>True if so.</returns>
        bool HoldsHere(long objectId, CachingConflictEnum conflict);

        /// <summary>
        /// Take back the conflicting grants of the clients of every node. Returns when none is left: the clients gave them back, or
        /// they were revoked because the timeout passed or their node is gone.
        /// </summary>
        /// <param name="recall">Object and access.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task RecallAsync(CachingRecall recall, CancellationToken token);
    }
}
