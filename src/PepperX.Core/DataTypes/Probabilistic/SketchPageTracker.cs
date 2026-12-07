namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Records which fixed-size pages of a sketch's byte image a mutation wrote, so Durable mode rewrites only those
    /// rows of <c>sketch_pages</c> (D29). Tracking is off by default (Memory mode keeps the sketch in memory and needs
    /// no page list); the Durable engine turns it on after loading a sketch, runs the command, reads
    /// <see cref="GetDirtyPages"/>, writes those pages, and calls <see cref="Clear"/>.
    /// </summary>
    public sealed class SketchPageTracker
    {
        #region Public-Members

        /// <summary>
        /// Default page size for new trackers, in bytes (1 MiB, the <c>sketch_meta.page_size_bytes</c> default).
        /// Must be a positive multiple of 65,536.
        /// </summary>
        public static int DefaultPageSizeBytes
        {
            get
            {
                return _DefaultPageSizeBytes;
            }
            set
            {
                ValidatePageSize(value);
                _DefaultPageSizeBytes = value;
            }
        }

        /// <summary>
        /// Page size in bytes.
        /// </summary>
        public int PageSizeBytes { get; }

        /// <summary>
        /// Whether writes are recorded. Off by default.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Number of distinct dirty pages recorded since the last <see cref="Clear"/>.
        /// </summary>
        public int DirtyCount => _Dirty.Count;

        #endregion

        #region Private-Members

        private static int _DefaultPageSizeBytes = 1024 * 1024;
        private readonly HashSet<long> _Dirty = new HashSet<long>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with <see cref="DefaultPageSizeBytes"/>.
        /// </summary>
        public SketchPageTracker() : this(_DefaultPageSizeBytes)
        {
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="pageSizeBytes">Page size, a positive multiple of 65,536.</param>
        public SketchPageTracker(int pageSizeBytes)
        {
            ValidatePageSize(pageSizeBytes);
            PageSizeBytes = pageSizeBytes;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Record a write of one byte at an image offset.
        /// </summary>
        /// <param name="imageOffset">Offset in the sketch image.</param>
        public void Mark(long imageOffset)
        {
            if (!Enabled) return;
            _Dirty.Add(imageOffset / PageSizeBytes);
        }

        /// <summary>
        /// Record a write of a byte range of the image.
        /// </summary>
        /// <param name="imageOffset">Start offset.</param>
        /// <param name="length">Length in bytes (nothing is recorded for zero or less).</param>
        public void MarkRange(long imageOffset, long length)
        {
            if (!Enabled || length <= 0) return;
            long first = imageOffset / PageSizeBytes;
            long last = (imageOffset + length - 1) / PageSizeBytes;
            for (long p = first; p <= last; p++) _Dirty.Add(p);
        }

        /// <summary>
        /// The dirty page numbers in ascending order.
        /// </summary>
        /// <returns>Page numbers.</returns>
        public List<long> GetDirtyPages()
        {
            List<long> pages = new List<long>(_Dirty);
            pages.Sort();
            return pages;
        }

        /// <summary>
        /// Forget the recorded pages (after they were written).
        /// </summary>
        public void Clear()
        {
            _Dirty.Clear();
        }

        #endregion

        #region Private-Methods

        private static void ValidatePageSize(int value)
        {
            if (value <= 0 || value % SketchBytes.SegmentSizeBytes != 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value), "The page size must be a positive multiple of " + SketchBytes.SegmentSizeBytes + " bytes.");
            }
        }

        #endregion
    }
}
