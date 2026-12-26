namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using PepperX.Core.Models;

    /// <summary>
    /// An object's attributes as the NFS frontend last read them from the node.
    /// </summary>
    public sealed class WardenNfsCachedObject
    {
        /// <summary>
        /// The object.
        /// </summary>
        public FileObject Object { get; }

        /// <summary>
        /// When its read began, in <see cref="Environment.TickCount64"/> milliseconds.
        /// </summary>
        public long ReadMs { get; }

        /// <summary>
        /// When it was kept, which is after the node answered, in the same milliseconds.
        /// </summary>
        public long KeptMs { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="obj">Object.</param>
        /// <param name="readMs">When its read began.</param>
        /// <param name="keptMs">When it was kept.</param>
        /// <exception cref="ArgumentNullException"><paramref name="obj"/> is null.</exception>
        public WardenNfsCachedObject(FileObject obj, long readMs, long keptMs)
        {
            Object = obj ?? throw new ArgumentNullException(nameof(obj));
            ReadMs = readMs;
            KeptMs = keptMs;
        }
    }
}
