namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Models;

    /// <summary>
    /// One content change committed as one new version (archive/FILE_PROTOCOLS_PLAN.md FP1.3, FP2): a new size, holes punched, ranges
    /// of another object's pieces placed, and runs of new bytes, applied in that order over the current content (or over
    /// nothing, for a replacement). Not thread safe.
    /// </summary>
    internal sealed class RangeChange
    {
        #region Internal-Members

        /// <summary>
        /// Runs of new bytes, sorted by offset and not overlapping. Never null.
        /// </summary>
        internal List<RangeSpan> Spans { get; } = new List<RangeSpan>();

        /// <summary>
        /// The size to set before the other changes, or null to keep it (a span past the end still grows it).
        /// </summary>
        internal long? NewSize { get; set; } = null;

        /// <summary>
        /// Whether the change replaces the whole content (the current content is not kept).
        /// </summary>
        internal bool Replace { get; set; } = false;

        /// <summary>
        /// Whether the spans' offsets are relative to the object's size at commit (an append).
        /// </summary>
        internal bool Append { get; set; } = false;

        /// <summary>
        /// Ranges to turn into holes, each start and end (exclusive). The size does not change. Never null.
        /// </summary>
        internal List<long[]> Holes { get; } = new List<long[]>();

        /// <summary>
        /// Groups of pieces already placed at their offsets in this object (a server-side copy): each group is contiguous and
        /// replaces what it covers. Never null.
        /// </summary>
        internal List<List<ContentPiece>> Placed { get; } = new List<List<ContentPiece>>();

        /// <summary>
        /// A size the object grows to at least (an empty write past the end), or 0.
        /// </summary>
        internal long NewSizeAtLeast { get; set; } = 0;

        /// <summary>
        /// Total bytes in the spans.
        /// </summary>
        internal long SpanBytes
        {
            get
            {
                long total = 0;
                foreach (RangeSpan span in Spans) total += span.Length;
                return total;
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// An empty change.
        /// </summary>
        internal RangeChange()
        {
        }

        /// <summary>
        /// Bytes at an offset.
        /// </summary>
        /// <param name="offset">Offset of the first byte.</param>
        /// <param name="chunks">The bytes, in order.</param>
        internal RangeChange(long offset, List<byte[]> chunks)
        {
            if (chunks == null) throw new ArgumentNullException(nameof(chunks));
            RangeSpan span = new RangeSpan(offset);
            foreach (byte[] chunk in chunks) span.Add(chunk);
            if (span.Length > 0) Spans.Add(span);
            else if (offset > 0) NewSizeAtLeast = offset;
        }

        /// <summary>
        /// A new size.
        /// </summary>
        /// <param name="newSize">New size.</param>
        internal RangeChange(long newSize)
        {
            NewSize = newSize;
        }

        #endregion
    }
}
