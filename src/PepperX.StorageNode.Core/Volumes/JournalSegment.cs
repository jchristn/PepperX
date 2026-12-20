namespace PepperX.StorageNode.Core.Volumes
{
    using System;
    using System.Collections.Generic;
    using Microsoft.Win32.SafeHandles;

    /// <summary>
    /// One of the two files of a journal.
    /// </summary>
    internal sealed class JournalSegment : IDisposable
    {
        /// <summary>
        /// Open file.
        /// </summary>
        internal SafeFileHandle File { get; }

        /// <summary>
        /// Number in the header. Only batches with the same number count.
        /// </summary>
        internal long Epoch { get; set; } = 0;

        /// <summary>
        /// Where the next batch goes.
        /// </summary>
        internal long Offset { get; set; } = 0;

        /// <summary>
        /// Shards whose only flushed copy may be in this segment.
        /// </summary>
        internal List<JournalTicket> Tickets { get; } = new List<JournalTicket>();

        /// <summary>
        /// Instantiate the segment.
        /// </summary>
        /// <param name="file">Open file.</param>
        internal JournalSegment(SafeFileHandle file)
        {
            File = file;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            File.Dispose();
        }
    }
}
