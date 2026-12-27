namespace PepperX.Core.Memory
{
    using PepperX.Core.Enums;

    /// <summary>
    /// What holds payloads in memory: a key's entry, a noncurrent version, an object unlinked while open, or a snapshot. A payload
    /// several of them hold (hard links, copies, the pieces versions of a file have in common) is charged once, to one of them
    /// (archive/FILE_PROTOCOLS_PLAN.md FP19.2); <see cref="SharedBytes"/> is what this holder is charged for such payloads.
    /// </summary>
    public abstract class MemoryHolder
    {
        #region Public-Members

        /// <summary>
        /// Bytes of shared payloads charged to this holder.
        /// </summary>
        public long SharedBytes
        {
            get
            {
                return _SharedBytes;
            }
        }

        /// <summary>
        /// Every byte this holder is charged.
        /// </summary>
        public virtual long AccountedBytes
        {
            get
            {
                return _SharedBytes;
            }
        }

        #endregion

        #region Internal-Members

        /// <summary>
        /// The part of the accountant this holder's bytes are attributed to. Changed under a lock on the holder.
        /// </summary>
        internal MemoryHolderStateEnum HolderState { get; set; } = MemoryHolderStateEnum.Unattributed;

        /// <summary>
        /// Value type its bytes count under while it is an entry.
        /// </summary>
        internal abstract ValueTypeEnum HolderType { get; }

        /// <summary>
        /// Container its bytes count under while it is an entry.
        /// </summary>
        internal abstract string HolderContainerId { get; }

        #endregion

        #region Private-Members

        private long _SharedBytes = 0;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Change the bytes of shared payloads charged to this holder. The caller holds the lock on the holder.
        /// </summary>
        /// <param name="delta">Change.</param>
        internal void AddSharedBytes(long delta)
        {
            _SharedBytes += delta;
        }

        #endregion
    }
}
