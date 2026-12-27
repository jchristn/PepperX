namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A run of new bytes at one offset of an object (archive/FILE_PROTOCOLS_PLAN.md FP2.1): the parts, in order, make one contiguous
    /// range. Not thread safe.
    /// </summary>
    internal sealed class RangeSpan
    {
        #region Internal-Members

        /// <summary>
        /// Offset of the first byte in the object, or, for an append, relative to the object's end at commit.
        /// </summary>
        internal long Offset { get; set; }

        /// <summary>
        /// The bytes, in order. Never null; no part is empty.
        /// </summary>
        internal List<ReadOnlyMemory<byte>> Parts { get; }

        /// <summary>
        /// Number of bytes.
        /// </summary>
        internal long Length { get; private set; }

        /// <summary>
        /// Offset just past the last byte.
        /// </summary>
        internal long End
        {
            get
            {
                return Offset + Length;
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// A span at an offset with no bytes yet.
        /// </summary>
        /// <param name="offset">Offset of the first byte.</param>
        internal RangeSpan(long offset)
        {
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            Offset = offset;
            Parts = new List<ReadOnlyMemory<byte>>();
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Add bytes at the end of the span.
        /// </summary>
        /// <param name="part">Bytes; an empty part is ignored.</param>
        internal void Add(ReadOnlyMemory<byte> part)
        {
            if (part.Length == 0) return;
            Parts.Add(part);
            Length += part.Length;
        }

        /// <summary>
        /// Copy the span's bytes into a buffer.
        /// </summary>
        /// <param name="target">Buffer.</param>
        /// <param name="targetOffset">Where in the buffer the span's first byte goes.</param>
        internal void CopyTo(byte[] target, long targetOffset)
        {
            long at = targetOffset;
            foreach (ReadOnlyMemory<byte> part in Parts)
            {
                part.Span.CopyTo(target.AsSpan((int)at, part.Length));
                at += part.Length;
            }
        }

        #endregion
    }
}
