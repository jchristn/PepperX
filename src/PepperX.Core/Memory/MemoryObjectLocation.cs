namespace PepperX.Core.Memory
{
    using System;

    /// <summary>
    /// Where an object ID was last committed in a memory store (archive/FILE_PROTOCOLS_PLAN.md FP2.1): a hint for finding an object by
    /// its ID, checked against the entry before it is trusted.
    /// </summary>
    public sealed class MemoryObjectLocation
    {
        #region Public-Members

        /// <summary>
        /// Container identifier.
        /// </summary>
        public string ContainerId { get; }

        /// <summary>
        /// Key.
        /// </summary>
        public string Key { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Key.</param>
        public MemoryObjectLocation(string containerId, string key)
        {
            ContainerId = containerId ?? throw new ArgumentNullException(nameof(containerId));
            Key = key ?? throw new ArgumentNullException(nameof(key));
        }

        #endregion
    }
}
