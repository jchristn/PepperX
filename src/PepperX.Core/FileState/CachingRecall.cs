namespace PepperX.Core.FileState
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// One object whose caching grants are in the way of an access (FILE_PROTOCOLS_PLAN.md FP13). Every protocol that lets its
    /// clients cache gets it (<see cref="ICachingGrantHolder"/>).
    /// </summary>
    public sealed class CachingRecall
    {
        #region Public-Members

        /// <summary>
        /// Container.
        /// </summary>
        public string ContainerId { get; }

        /// <summary>
        /// Object: a file, or a folder for <see cref="CachingConflictEnum.Listing"/>.
        /// </summary>
        public long ObjectId { get; }

        /// <summary>
        /// What is done to it.
        /// </summary>
        public CachingConflictEnum Conflict { get; }

        /// <summary>
        /// How long clients have to give their grants back, after which they are revoked.
        /// </summary>
        public TimeSpan Timeout { get; }

        /// <summary>
        /// For the commit of written data that this node held back: the protocol whose clients wrote it, which was already in the way
        /// of that protocol's grants on this node when it was written. A holder of this protocol leaves its grants on this node alone,
        /// so a client keeps what it caches of its own writes. Null for every other access, and for data of several protocols.
        /// </summary>
        public FileStateProtocolEnum? WrittenBy { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <param name="objectId">Object.</param>
        /// <param name="conflict">What is done to it.</param>
        /// <param name="timeout">How long clients have.</param>
        /// <param name="writtenBy">See <see cref="WrittenBy"/>.</param>
        /// <exception cref="ArgumentNullException">ContainerId is null or empty.</exception>
        public CachingRecall(string containerId, long objectId, CachingConflictEnum conflict, TimeSpan timeout, FileStateProtocolEnum? writtenBy = null)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            ContainerId = containerId;
            ObjectId = objectId;
            Conflict = conflict;
            Timeout = timeout;
            WrittenBy = writtenBy;
        }

        #endregion
    }
}
