namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text.Json;
    using PepperX.Core.Enums;

    /// <summary>
    /// Base of the five probabilistic structures (D29). A sketch is a small header (its parameters and counters,
    /// stored as JSON in <c>sketch_meta.parameters</c> and <c>sketch_meta.counters</c>) plus a byte image made of
    /// fixed regions laid end to end (stored in <c>sketch_pages</c>, <see cref="SketchPageTracker.PageSizeBytes"/>
    /// per row). Images only grow or shrink at their end, so a page number always addresses the same bytes.
    /// <para>
    /// Durable mode: load with <see cref="SketchStorage.Load"/>, set <see cref="SketchPageTracker.Enabled"/> on
    /// <see cref="Pages"/>, run the operation, then write <see cref="SketchPageTracker.GetDirtyPages"/> (each from
    /// <see cref="GetPage"/>), delete stored pages numbered <see cref="PageCount"/> or higher, and update the header.
    /// Memory mode: keep the object; accounting uses <see cref="AllocatedBytes"/>.
    /// </para>
    /// </summary>
    public abstract class ProbabilisticSketch
    {
        #region Public-Members

        /// <summary>
        /// The value type (<see cref="ValueTypeEnum.BloomFilter"/> and the rest); also <c>sketch_meta.kind</c>.
        /// </summary>
        public abstract ValueTypeEnum ValueType { get; }

        /// <summary>
        /// Page tracking for Durable writes.
        /// </summary>
        public SketchPageTracker Pages { get; }

        /// <summary>
        /// Image length in bytes (<c>sketch_meta.total_bytes</c>).
        /// </summary>
        public long ImageLength
        {
            get
            {
                PrepareImage();
                long total = 0;
                foreach (SketchBytes r in Regions) total += r.Length;
                return total;
            }
        }

        /// <summary>
        /// Number of pages the image spans.
        /// </summary>
        public long PageCount
        {
            get
            {
                long length = ImageLength;
                return (length + Pages.PageSizeBytes - 1) / Pages.PageSizeBytes;
            }
        }

        /// <summary>
        /// The bytes Redis reports for this value (its <c>mem_usage</c> callback, as in <c>BF.INFO</c> Size,
        /// <c>CF.INFO</c> Size, and <c>TDIGEST.INFO</c> Memory usage). Memory-mode accounting adds 128 (§3.3).
        /// </summary>
        public abstract long AllocatedBytes { get; }

        /// <summary>
        /// The count shown as an envelope's and metadata's member count: items inserted (Bloom, Cuckoo), the total
        /// count (count-min), the number of items in the top list (Top-K), or observations (t-digest).
        /// </summary>
        public abstract long MemberCount { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="tracker">Page tracker, or null for a new one with the default page size.</param>
        protected ProbabilisticSketch(SketchPageTracker? tracker)
        {
            Pages = tracker ?? new SketchPageTracker();
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Copy image bytes.
        /// </summary>
        /// <param name="offset">Image offset.</param>
        /// <param name="destination">Destination (offset plus length must not pass the image end).</param>
        public void CopyImage(long offset, Span<byte> destination)
        {
            if (Pages.Partial != null) throw new InvalidOperationException("The sketch was loaded in part and has no whole image.");
            PrepareImage();
            int done = 0;
            foreach (SketchBytes r in Regions)
            {
                if (done >= destination.Length) break;
                long at = offset + done;
                if (at >= r.BaseOffset + r.Length) continue;
                long within = at - r.BaseOffset;
                int n = (int)Math.Min(r.Length - within, destination.Length - done);
                r.CopyTo(within, destination.Slice(done, n));
                done += n;
            }
            if (done < destination.Length) throw new ArgumentOutOfRangeException(nameof(destination), "The range passes the end of the image.");
        }

        /// <summary>
        /// One page of the image (the last page may be shorter than the page size).
        /// </summary>
        /// <param name="pageNumber">Page number.</param>
        /// <returns>Page bytes.</returns>
        public byte[] GetPage(long pageNumber)
        {
            long length = ImageLength;
            long start = pageNumber * Pages.PageSizeBytes;
            if (pageNumber < 0 || start >= length) throw new ArgumentOutOfRangeException(nameof(pageNumber));
            byte[] page = new byte[(int)Math.Min(Pages.PageSizeBytes, length - start)];
            if (Pages.Partial != null)
            {
                Pages.PartialPage(start).AsSpan(0, page.Length).CopyTo(page);
                return page;
            }
            CopyImage(start, page);
            return page;
        }

        /// <summary>
        /// The whole image as one array (snapshots and envelopes).
        /// </summary>
        /// <returns>Image bytes.</returns>
        public byte[] GetImage()
        {
            long length = ImageLength;
            if (length > Int32.MaxValue - 64) throw new InvalidOperationException("The sketch image is too large for one buffer.");
            byte[] image = new byte[length];
            CopyImage(0, image);
            return image;
        }

        /// <summary>
        /// Fill the fixed regions from an image without recording pages (Bloom and Cuckoo dumps, whose data part
        /// is exactly the image). Not for Top-K, whose heap region is rebuilt from the header.
        /// </summary>
        /// <param name="image">Image source.</param>
        public void LoadImage(SketchImageSource image)
        {
            if (image == null) throw new ArgumentNullException(nameof(image));
            foreach (SketchBytes r in Regions) r.Load(image);
        }

        /// <summary>
        /// The parameters as a JSON object (<c>sketch_meta.parameters</c>).
        /// </summary>
        /// <returns>JSON text.</returns>
        public string GetParametersJson()
        {
            return Json(WriteParameters);
        }

        /// <summary>
        /// The counters as a JSON object (<c>sketch_meta.counters</c>).
        /// </summary>
        /// <returns>JSON text.</returns>
        public string GetCountersJson()
        {
            return Json(WriteCounters);
        }

        /// <summary>
        /// Write the parameters object.
        /// </summary>
        /// <param name="writer">Writer.</param>
        public abstract void WriteParameters(Utf8JsonWriter writer);

        /// <summary>
        /// Write the counters object.
        /// </summary>
        /// <param name="writer">Writer.</param>
        public abstract void WriteCounters(Utf8JsonWriter writer);

        #endregion

        #region Protected-Methods

        /// <summary>
        /// The image regions in order.
        /// </summary>
        protected abstract IReadOnlyList<SketchBytes> Regions { get; }

        /// <summary>
        /// Bring lazily built regions up to date before the image is read (Top-K's heap).
        /// </summary>
        protected virtual void PrepareImage()
        {
        }

        /// <summary>
        /// Assign each region its image offset after the region list changed.
        /// </summary>
        protected void Relayout()
        {
            long offset = 0;
            foreach (SketchBytes r in Regions)
            {
                r.BaseOffset = offset;
                offset += r.Length;
            }
        }

        /// <summary>
        /// Record that the image shrank to a length, so the new last page is rewritten (its stored copy may hold
        /// bytes past the new end) and the caller deletes pages from <see cref="PageCount"/> on.
        /// </summary>
        /// <param name="newLength">New image length.</param>
        protected void MarkTruncated(long newLength)
        {
            if (newLength > 0) Pages.Mark(newLength - 1);
        }

        #endregion

        #region Private-Methods

        private static string Json(Action<Utf8JsonWriter> body)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                using (Utf8JsonWriter w = new Utf8JsonWriter(ms))
                {
                    body(w);
                }
                return System.Text.Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        #endregion
    }
}
