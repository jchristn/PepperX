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
        /// When it was read, in <see cref="Environment.TickCount64"/> milliseconds.
        /// </summary>
        public long ReadMs { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="obj">Object.</param>
        /// <param name="readMs">When it was read.</param>
        /// <exception cref="ArgumentNullException"><paramref name="obj"/> is null.</exception>
        public WardenNfsCachedObject(FileObject obj, long readMs)
        {
            Object = obj ?? throw new ArgumentNullException(nameof(obj));
            ReadMs = readMs;
        }
    }
}
