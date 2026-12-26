namespace PepperX.Warden.Server.DataPlane.Smb
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using OpenCIFS.Server;

    /// <summary>
    /// What the connections of this Warden hold on one file, as the nodes last confirmed it, less what was let go since. Its
    /// members are changed with <see cref="Gate"/> held.
    /// </summary>
    internal sealed class WardenSmbStateEntry
    {
        /// <summary>
        /// File.
        /// </summary>
        public OpenCifsSharedFileKey File { get; }

        /// <summary>
        /// One change of the file at a time, so they reach the nodes in order.
        /// </summary>
        public SemaphoreSlim Gate { get; } = new SemaphoreSlim(1, 1);

        /// <summary>
        /// Opens of this Warden's connections.
        /// </summary>
        public IReadOnlyList<OpenCifsSharedOpen> Opens { get; set; } = Array.Empty<OpenCifsSharedOpen>();

        /// <summary>
        /// Their byte-range locks.
        /// </summary>
        public IReadOnlyList<OpenCifsSharedByteRangeLock> Locks { get; set; } = Array.Empty<OpenCifsSharedByteRangeLock>();

        /// <summary>
        /// Whether the nodes may hold something else than this: a change got no answer, or something was let go while no node
        /// answered. Nothing new is taken on the file until the two agree.
        /// </summary>
        public bool Unsettled { get; set; } = false;

        /// <summary>
        /// Calls using the entry. Guarded by the store's lock.
        /// </summary>
        public int Users { get; set; } = 0;

        /// <summary>
        /// Whether there is anything to remember.
        /// </summary>
        public bool IsIdle
        {
            get
            {
                return Opens.Count == 0 && Locks.Count == 0 && !Unsettled;
            }
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="file">File.</param>
        public WardenSmbStateEntry(OpenCifsSharedFileKey file)
        {
            File = file ?? throw new ArgumentNullException(nameof(file));
        }
    }
}
