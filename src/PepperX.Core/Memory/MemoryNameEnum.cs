namespace PepperX.Core.Memory
{
    /// <summary>
    /// What becomes of a key's name when its entry leaves the index.
    /// </summary>
    internal enum MemoryNameEnum
    {
        /// <summary>
        /// The name goes. A folder left with no name under it goes with it, unless it has a key of its own.
        /// </summary>
        Removed,

        /// <summary>
        /// The name goes, removed by a file protocol: a folder left with no name under it stays (archive/FILE_PROTOCOLS_PLAN.md OQ10).
        /// </summary>
        RemovedByFileProtocol,

        /// <summary>
        /// The name stays, for the entry the caller commits next.
        /// </summary>
        Replaced
    }
}
