namespace PepperX.Core.FileState
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// One object whose caching grants are in the way of an access (archive/FILE_PROTOCOLS_PLAN.md FP13). Every protocol that lets its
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
        /// The protocol whose client makes the change, or wrote the data that is committed, when its server on this node has already
        /// dealt with that protocol's grants here. A holder of this protocol leaves its grants on this node alone, so a client keeps
        /// what it caches of its own writes. Null for every other access, and for data of several protocols.
        /// </summary>
        public FileStateProtocolEnum? WrittenBy { get; }

        /// <summary>
        /// The commit of data that this node held back, made while the file's buffer is locked. The grants of this node were taken
        /// back when the data was written, and those given since saw it.
        /// </summary>
        public bool IsBuffered { get; }

        /// <summary>
        /// Whether the object is gone already, as after expiry. A client is told, and one whose protocol can say no more about the object
        /// is not waited for.
        /// </summary>
        public bool IsGone { get; init; } = false;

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
        /// <param name="isBuffered">See <see cref="IsBuffered"/>.</param>
        /// <exception cref="ArgumentNullException">ContainerId is null or empty.</exception>
        public CachingRecall(string containerId, long objectId, CachingConflictEnum conflict, TimeSpan timeout, FileStateProtocolEnum? writtenBy = null, bool isBuffered = false)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            ContainerId = containerId;
            ObjectId = objectId;
            Conflict = conflict;
            Timeout = timeout;
            WrittenBy = writtenBy;
            IsBuffered = isBuffered;
        }

        #endregion
    }
}
