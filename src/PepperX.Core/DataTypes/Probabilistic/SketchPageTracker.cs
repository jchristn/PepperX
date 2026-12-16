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
        /// Default page size for new trackers, in bytes (4,096). A command on a Bloom filter touches one bit per hash,
        /// scattered over the image, so small pages keep what it reads and writes small. Sketches stored with another
        /// page size (1 MiB before this default) keep it: the size is in <c>sketch_meta.page_size_bytes</c>.
        /// Must be a positive multiple of <see cref="MinPageSizeBytes"/>.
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
        /// Smallest page size, and the unit page sizes are a multiple of (4,096 bytes).
        /// </summary>
        public static int MinPageSizeBytes => 4096;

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

        /// <summary>
        /// The pages of a sketch that was loaded in part, by number, or null for a sketch held whole. Set before the
        /// sketch is built; its regions then read and write these pages and hold no bytes of their own. Reading a page that
        /// is not here throws, so a command can never take a page that was not loaded for an empty one.
        /// </summary>
        internal Dictionary<long, byte[]>? Partial { get; set; } = null;

        #endregion

        #region Private-Members

        private static int _DefaultPageSizeBytes = 4096;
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
        /// <param name="pageSizeBytes">Page size, a positive multiple of <see cref="MinPageSizeBytes"/>.</param>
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

        #region Internal-Methods

        /// <summary>
        /// The page that holds an image offset of a sketch loaded in part.
        /// </summary>
        /// <param name="imageOffset">Offset in the sketch image.</param>
        /// <returns>Page bytes, of the full page size.</returns>
        internal byte[] PartialPage(long imageOffset)
        {
            long number = imageOffset / PageSizeBytes;
            if (Partial != null && Partial.TryGetValue(number, out byte[]? page)) return page;
            throw new InvalidOperationException("Page " + number + " of the sketch was not loaded.");
        }

        #endregion

        #region Private-Methods

        private static void ValidatePageSize(int value)
        {
            if (value <= 0 || value % MinPageSizeBytes != 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value), "The page size must be a positive multiple of " + MinPageSizeBytes + " bytes.");
            }
        }

        #endregion
    }
}
