namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The members a command's lookup removed silently from a set because they had expired. Redis removes an
    /// expired member only when a command names it (<c>SISMEMBER</c>, <c>SMISMEMBER</c>, <c>SMOVE</c>, <c>SREM</c>)
    /// or works on the whole set (<c>SADD</c>, <c>SPOP</c>, <c>SRANDMEMBER</c>, the <c>STORE</c> forms of set
    /// algebra), and notifies only then; the engine removes them at once and the command publishes what Redis
    /// would from this record.
    /// </summary>
    internal sealed class MemorySetExpiryPurge
    {
        #region Internal-Members

        /// <summary>
        /// Container.
        /// </summary>
        internal MemoryContainer Container { get; }

        /// <summary>
        /// The set's entry (removed when <see cref="Emptied"/>).
        /// </summary>
        internal MemoryEntry Entry { get; }

        /// <summary>
        /// Removed members not yet notified.
        /// </summary>
        internal HashSet<ByteKey> Pending { get; }

        /// <summary>
        /// Whether the removal left the set with no member (the key is gone).
        /// </summary>
        internal bool Emptied { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry.</param>
        /// <param name="members">Removed members.</param>
        /// <param name="emptied">Whether the key was removed.</param>
        internal MemorySetExpiryPurge(MemoryContainer container, MemoryEntry entry, IEnumerable<ByteKey> members, bool emptied)
        {
            Container = container ?? throw new ArgumentNullException(nameof(container));
            Entry = entry ?? throw new ArgumentNullException(nameof(entry));
            Pending = new HashSet<ByteKey>(members);
            Emptied = emptied;
        }

        #endregion
    }
}
