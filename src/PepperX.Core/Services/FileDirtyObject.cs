namespace PepperX.Core.Services
{
    using System;
    using System.Diagnostics;
    using System.Threading;
    using PepperX.Core.Enums;

    /// <summary>
    /// One object's state in a controller's write-back buffer (archive/FILE_PROTOCOLS_PLAN.md FP2.2): its dirty ranges, when the oldest
    /// of them was written, and what this controller last saw committed. The gate serializes this controller's writes, reads
    /// of dirty data, and flushes of the object.
    /// </summary>
    internal sealed class FileDirtyObject
    {
        #region Internal-Members

        /// <summary>
        /// Object ID.
        /// </summary>
        internal long ObjectId { get; }

        /// <summary>
        /// Held while the object's dirty state is read or changed.
        /// </summary>
        internal SemaphoreSlim Gate { get; } = new SemaphoreSlim(1, 1);

        /// <summary>
        /// The dirty ranges.
        /// </summary>
        internal FileDirtyRanges Ranges { get; } = new FileDirtyRanges();

        /// <summary>
        /// <see cref="Stopwatch.GetTimestamp"/> when the oldest dirty byte was written, or 0 when nothing is dirty.
        /// </summary>
        internal long OldestDirtyTimestamp { get; set; } = 0;

        /// <summary>
        /// Modification time the next flush gives the object, or null for the time of the flush.
        /// </summary>
        internal DateTime? ModifiedUtc { get; set; } = null;

        /// <summary>
        /// The committed size this controller last saw.
        /// </summary>
        internal long CommittedSize { get; set; } = 0;

        /// <summary>
        /// The committed change counter this controller last saw.
        /// </summary>
        internal long CommittedCounter { get; set; } = 0;

        /// <summary>
        /// The committed version ID this controller last saw.
        /// </summary>
        internal string CommittedVersionId { get; set; } = Constants.NullVersionId;

        /// <summary>
        /// The file protocol whose clients wrote the buffered bytes; null when it was not one alone (FP13).
        /// </summary>
        internal FileStateProtocolEnum? WrittenBy { get; private set; } = null;

        /// <summary>
        /// Set, under the gate, when the entry leaves the buffer; a writer that finds it set starts again with a new entry.
        /// </summary>
        internal bool Removed { get; set; } = false;

        /// <summary>
        /// Age of the oldest dirty byte in milliseconds, or 0.
        /// </summary>
        internal long AgeMs
        {
            get
            {
                long stamp = OldestDirtyTimestamp;
                return stamp == 0 ? 0 : (long)Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        internal FileDirtyObject(long objectId)
        {
            ObjectId = objectId;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Bytes are about to be buffered. Caller holds the gate.
        /// </summary>
        /// <param name="protocol">The protocol they came over, or null.</param>
        internal void NoteWriter(FileStateProtocolEnum? protocol)
        {
            WrittenBy = Ranges.Count == 0 || WrittenBy == protocol ? protocol : null;
        }

        #endregion
    }
}
