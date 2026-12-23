namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One content change being committed: bytes at an offset, a whole replacement, or a new size. Not thread safe.
    /// </summary>
    internal sealed class RangeChange
    {
        #region Internal-Members

        /// <summary>
        /// Offset of the first new byte.
        /// </summary>
        internal long Offset { get; }

        /// <summary>
        /// Number of new bytes.
        /// </summary>
        internal long Length { get; }

        /// <summary>
        /// The new bytes, in order, each at most the container's piece size. Never null.
        /// </summary>
        internal List<byte[]> Chunks { get; }

        /// <summary>
        /// Whether this is a change of size only.
        /// </summary>
        internal bool IsResize { get; }

        /// <summary>
        /// The new size of a resize.
        /// </summary>
        internal long NewSize { get; }

        /// <summary>
        /// Whether the new bytes replace the whole content.
        /// </summary>
        internal bool Replace { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Bytes at an offset.
        /// </summary>
        /// <param name="offset">Offset.</param>
        /// <param name="length">Length.</param>
        /// <param name="chunks">Bytes.</param>
        internal RangeChange(long offset, long length, List<byte[]> chunks)
        {
            Offset = offset;
            Length = length;
            Chunks = chunks ?? throw new ArgumentNullException(nameof(chunks));
        }

        /// <summary>
        /// A new size.
        /// </summary>
        /// <param name="newSize">Size.</param>
        internal RangeChange(long newSize)
        {
            Offset = 0;
            Length = 0;
            Chunks = new List<byte[]>();
            IsResize = true;
            NewSize = newSize;
        }

        #endregion
    }
}
