namespace PepperX.StorageNode.Core.Volumes
{
    using System;
    using System.Threading.Tasks;

    /// <summary>
    /// How a volume uses its journal. Only <see cref="IsEnabled"/> is a setting; the others are here for tests.
    /// </summary>
    internal sealed class JournalOptions
    {
        /// <summary>
        /// Whether small shards go through a journal where the system can do it safely.
        /// </summary>
        internal bool IsEnabled { get; set; } = true;

        /// <summary>
        /// Use it on every system. Without <c>syncfs</c> every file is flushed when a segment is emptied.
        /// </summary>
        internal bool IsForced { get; set; } = false;

        /// <summary>
        /// Small shards that are written before the journal is created, so that a volume that is hardly written to has none.
        /// </summary>
        internal int StartAfter { get; set; } = 100;

        /// <summary>
        /// Size of each of the two files.
        /// </summary>
        internal int SegmentBytes { get; set; } = 33554432;

        /// <summary>
        /// Runs before each flush of the journal. An <see cref="System.IO.IOException"/> from it counts as a failed flush.
        /// </summary>
        internal Action? BeforeFlush { get; set; } = null;

        /// <summary>
        /// Runs before the files of a segment are flushed.
        /// </summary>
        internal Func<Task>? BeforeSettle { get; set; } = null;
    }
}
