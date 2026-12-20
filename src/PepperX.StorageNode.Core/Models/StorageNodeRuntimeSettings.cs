namespace PepperX.StorageNode.Core.Models
{
    using System;

    /// <summary>
    /// Settings of a storage node that a controller can change while it runs. They last until the storage node starts again.
    /// </summary>
    public class StorageNodeRuntimeSettings
    {
        /// <summary>
        /// Hours from the end of one scrub of a volume to the start of the next, 1 to 8760. Null in a change: leave it.
        /// </summary>
        public int? ScrubIntervalHours { get; set; } = null;

        /// <summary>
        /// Most bytes to read per second and volume while scrubbing, 1048576 to 10737418240. Null in a change: leave it.
        /// </summary>
        public long? ScrubBytesPerSecond { get; set; } = null;

        /// <summary>
        /// Whether a change would change anything.
        /// </summary>
        /// <param name="current">Settings that a storage node has.</param>
        /// <returns>False when it has them already.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="current"/> is null.</exception>
        public bool Changes(StorageNodeRuntimeSettings current)
        {
            ArgumentNullException.ThrowIfNull(current);
            return ScrubIntervalHours.HasValue && ScrubIntervalHours != current.ScrubIntervalHours || ScrubBytesPerSecond.HasValue && ScrubBytesPerSecond != current.ScrubBytesPerSecond;
        }
    }
}
