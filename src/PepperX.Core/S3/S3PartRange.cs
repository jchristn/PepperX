namespace PepperX.Core.S3
{
    using System;

    /// <summary>
    /// The bytes of one part of an object, as <see cref="S3PartNumber.Resolve"/> finds them for
    /// <c>GetObject?partNumber=N</c> and <c>HeadObject?partNumber=N</c> (S14).
    /// </summary>
    public sealed class S3PartRange
    {
        #region Public-Members

        /// <summary>
        /// The requested part number, 1 or more.
        /// </summary>
        public int PartNumber { get; }

        /// <summary>
        /// Offset of the part's first byte in the object.
        /// </summary>
        public long Start { get; }

        /// <summary>
        /// The part's length in bytes.
        /// </summary>
        public long Length { get; }

        /// <summary>
        /// The whole object's size in bytes.
        /// </summary>
        public long TotalSize { get; }

        /// <summary>
        /// The object's number of parts for <c>x-amz-mp-parts-count</c>, or zero for an object that was not completed
        /// as a multipart upload (Amazon S3 sends no parts count for one).
        /// </summary>
        public int PartsCount { get; }

        /// <summary>
        /// The offset of the part's last byte, for <c>Content-Range</c>. Meaningless when <see cref="Length"/> is zero.
        /// </summary>
        public long End
        {
            get
            {
                return Start + Length - 1;
            }
        }

        /// <summary>
        /// The <c>Content-Range</c> value, <c>bytes start-end/total</c>, or null for an empty part (no range of bytes
        /// can describe it; the response is then a <c>200</c> with an empty body).
        /// </summary>
        public string? ContentRange
        {
            get
            {
                if (Length <= 0) return null;
                return "bytes " + Start.ToString(System.Globalization.CultureInfo.InvariantCulture) + "-"
                    + End.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/"
                    + TotalSize.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="partNumber">Part number, 1 or more.</param>
        /// <param name="start">Offset of the first byte.</param>
        /// <param name="length">Length in bytes.</param>
        /// <param name="totalSize">The whole object's size.</param>
        /// <param name="partsCount">The object's parts count, or zero for a single-part object.</param>
        /// <exception cref="ArgumentOutOfRangeException">A value is out of range.</exception>
        public S3PartRange(int partNumber, long start, long length, long totalSize, int partsCount)
        {
            if (partNumber < 1) throw new ArgumentOutOfRangeException(nameof(partNumber));
            if (start < 0) throw new ArgumentOutOfRangeException(nameof(start));
            if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
            if (totalSize < start + length) throw new ArgumentOutOfRangeException(nameof(totalSize));
            if (partsCount < 0) throw new ArgumentOutOfRangeException(nameof(partsCount));
            PartNumber = partNumber;
            Start = start;
            Length = length;
            TotalSize = totalSize;
            PartsCount = partsCount;
        }

        #endregion
    }
}
