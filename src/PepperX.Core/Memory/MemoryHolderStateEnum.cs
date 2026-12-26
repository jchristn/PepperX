namespace PepperX.Core.Memory
{
    /// <summary>
    /// Where the bytes of a <see cref="MemoryHolder"/> are attributed. They count against the limit in every state.
    /// </summary>
    internal enum MemoryHolderStateEnum
    {
        /// <summary>
        /// Nowhere: the holder is being made or freed.
        /// </summary>
        Unattributed,

        /// <summary>
        /// To the entry bytes of its type and container: a current value or a noncurrent version.
        /// </summary>
        Entry,

        /// <summary>
        /// To the staged bytes: content kept with no name, for an open handle or a snapshot.
        /// </summary>
        Pinned
    }
}
