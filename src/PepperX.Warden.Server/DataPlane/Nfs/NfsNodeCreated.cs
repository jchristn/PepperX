namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using PepperX.Core.Models;

    /// <summary>
    /// A name a node created, or the existing one it answered to a create that is not exclusive.
    /// </summary>
    public sealed class NfsNodeCreated
    {
        /// <summary>
        /// The entry. Never null.
        /// </summary>
        public FileEntry Entry { get; }

        /// <summary>
        /// Whether the entry is new.
        /// </summary>
        public bool Created { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="entry">Entry.</param>
        /// <param name="created">Whether it is new.</param>
        /// <exception cref="ArgumentNullException"><paramref name="entry"/> is null.</exception>
        public NfsNodeCreated(FileEntry entry, bool created)
        {
            Entry = entry ?? throw new ArgumentNullException(nameof(entry));
            Created = created;
        }
    }
}
