namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Read access to a stored sketch image when a sketch is rebuilt: either one contiguous buffer (a value
    /// snapshot or an envelope's <c>Data</c>) or the rows of <c>sketch_pages</c>. Bytes past the end of a page, a
    /// missing page, and bytes past the end of the image read as zero, so Durable mode need not store all-zero pages.
    /// </summary>
    public sealed class SketchImageSource
    {
        #region Public-Members

        /// <summary>
        /// Page size of the paged form, or 0 for a contiguous buffer.
        /// </summary>
        public int PageSizeBytes { get; }

        #endregion

        #region Private-Members

        private readonly ReadOnlyMemory<byte> _Contiguous;
        private readonly IReadOnlyDictionary<long, byte[]>? _Pages;

        #endregion

        #region Constructors-and-Factories

        private SketchImageSource(ReadOnlyMemory<byte> contiguous, IReadOnlyDictionary<long, byte[]>? pages, int pageSizeBytes)
        {
            _Contiguous = contiguous;
            _Pages = pages;
            PageSizeBytes = pageSizeBytes;
        }

        /// <summary>
        /// A source over one contiguous image.
        /// </summary>
        /// <param name="image">Image bytes.</param>
        /// <returns>Source.</returns>
        public static SketchImageSource FromBytes(ReadOnlyMemory<byte> image)
        {
            return new SketchImageSource(image, null, 0);
        }

        /// <summary>
        /// A source over stored pages (<c>sketch_pages.page_number</c> to <c>page</c>).
        /// </summary>
        /// <param name="pages">Pages by number; missing pages read as zero.</param>
        /// <param name="pageSizeBytes">Page size (<c>sketch_meta.page_size_bytes</c>).</param>
        /// <returns>Source.</returns>
        public static SketchImageSource FromPages(IReadOnlyDictionary<long, byte[]> pages, int pageSizeBytes)
        {
            if (pages == null) throw new ArgumentNullException(nameof(pages));
            if (pageSizeBytes <= 0) throw new ArgumentOutOfRangeException(nameof(pageSizeBytes));
            return new SketchImageSource(ReadOnlyMemory<byte>.Empty, pages, pageSizeBytes);
        }

        /// <summary>
        /// An all-zero source.
        /// </summary>
        /// <returns>Source.</returns>
        public static SketchImageSource Empty()
        {
            return new SketchImageSource(ReadOnlyMemory<byte>.Empty, null, 0);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Copy image bytes, zero-filling what is not stored.
        /// </summary>
        /// <param name="offset">Image offset.</param>
        /// <param name="destination">Destination.</param>
        public void CopyTo(long offset, Span<byte> destination)
        {
            destination.Clear();
            if (_Pages == null)
            {
                if (offset >= _Contiguous.Length) return;
                int n = (int)Math.Min(destination.Length, _Contiguous.Length - offset);
                _Contiguous.Span.Slice((int)offset, n).CopyTo(destination);
                return;
            }

            int done = 0;
            while (done < destination.Length)
            {
                long at = offset + done;
                long page = at / PageSizeBytes;
                int within = (int)(at % PageSizeBytes);
                int n = Math.Min(PageSizeBytes - within, destination.Length - done);
                byte[]? bytes;
                if (_Pages.TryGetValue(page, out bytes) && bytes != null && within < bytes.Length)
                {
                    int avail = Math.Min(n, bytes.Length - within);
                    bytes.AsSpan(within, avail).CopyTo(destination.Slice(done, avail));
                }
                done += n;
            }
        }

        #endregion
    }
}
