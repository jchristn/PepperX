namespace PepperX.Core.Memory
{
    using System;

    /// <summary>
    /// One case-folded name (a key or a folder of keys) of a case-insensitive Memory container (archive/FILE_PROTOCOLS_PLAN.md F14):
    /// the spelling in use and how many keys use it. Guarded by the container's lock.
    /// </summary>
    internal sealed class MemoryFoldedName
    {
        #region Internal-Members

        /// <summary>
        /// The spelling in use.
        /// </summary>
        internal string Actual { get; }

        /// <summary>
        /// Keys that use it, as themselves or as a folder.
        /// </summary>
        internal int Count { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="actual">The spelling in use.</param>
        internal MemoryFoldedName(string actual)
        {
            Actual = actual ?? throw new ArgumentNullException(nameof(actual));
        }

        #endregion
    }
}
