namespace PepperX.Core.Memory
{
    using System;
    using PepperX.Core.Models;

    /// <summary>
    /// An object of a memory store whose last name went while a file client held it open (archive/FILE_PROTOCOLS_PLAN.md F26): its
    /// current version row, in state <c>Unlinked</c>, and the removed entry whose value still holds a string the data type
    /// engine wrote. Held by <see cref="MemoryUnlinkedObjects"/>.
    /// </summary>
    public sealed class MemoryUnlinkedObject
    {
        #region Public-Members

        /// <summary>
        /// The object's current version, state <c>Unlinked</c>. Replaced by each commit; never shared outside a copy.
        /// </summary>
        public Extent Row { get; set; }

        /// <summary>
        /// The entry the object had when its last name went, for a value that lives in the entry; null after a commit.
        /// </summary>
        public MemoryEntry? Entry { get; set; }

        /// <summary>
        /// The key it had when its last name went.
        /// </summary>
        public string Key { get; }

        /// <summary>
        /// When its last name went.
        /// </summary>
        public DateTimeOffset UnlinkedUtc { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="row">Current version row, state <c>Unlinked</c>.</param>
        /// <param name="entry">The removed entry, or null.</param>
        /// <param name="key">Key it had.</param>
        /// <param name="unlinkedUtc">When its last name went.</param>
        public MemoryUnlinkedObject(Extent row, MemoryEntry? entry, string key, DateTimeOffset unlinkedUtc)
        {
            Row = row ?? throw new ArgumentNullException(nameof(row));
            Entry = entry;
            Key = key ?? throw new ArgumentNullException(nameof(key));
            UnlinkedUtc = unlinkedUtc;
        }

        #endregion
    }
}
