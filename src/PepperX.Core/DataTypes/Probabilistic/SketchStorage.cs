namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.Text;
    using System.Text.Json;
    using PepperX.Core.Enums;

    /// <summary>
    /// Rebuilds sketches from their stored form and packs them into one blob for snapshots and envelopes.
    /// <para>
    /// Durable mode (migration 7): <c>sketch_meta</c> holds <c>kind</c> (<see cref="ValueTypeEnum"/> as a small
    /// integer), <c>parameters</c> and <c>counters</c> (<see cref="ProbabilisticSketch.GetParametersJson"/> and
    /// <see cref="ProbabilisticSketch.GetCountersJson"/>), <c>page_size_bytes</c>, and <c>total_bytes</c>
    /// (<see cref="ProbabilisticSketch.ImageLength"/>); <c>sketch_pages</c> holds the image pages. Pass the pages to
    /// <see cref="Load"/> through <see cref="SketchImageSource.FromPages"/>.
    /// </para>
    /// <para>
    /// Blob: parameters length (u32 LE), parameters JSON, counters length (u32 LE), counters JSON, image.
    /// </para>
    /// </summary>
    public static class SketchStorage
    {
        #region Public-Methods

        /// <summary>
        /// Whether a value type is one of the five probabilistic types.
        /// </summary>
        /// <param name="type">Type.</param>
        /// <returns>True for Bloom, Cuckoo, count-min, Top-K, and t-digest.</returns>
        public static bool IsSketchType(ValueTypeEnum type)
        {
            return type == ValueTypeEnum.BloomFilter || type == ValueTypeEnum.CuckooFilter || type == ValueTypeEnum.CountMinSketch
                || type == ValueTypeEnum.TopK || type == ValueTypeEnum.TDigest;
        }

        /// <summary>
        /// Rebuild a sketch from its header and image.
        /// </summary>
        /// <param name="kind">Type.</param>
        /// <param name="parametersJson">Parameters JSON.</param>
        /// <param name="countersJson">Counters JSON.</param>
        /// <param name="image">Image.</param>
        /// <param name="pageSizeBytes">Page size of the stored pages (and of the new tracker).</param>
        /// <param name="settings">Settings, or null for <see cref="ProbabilisticSettings.Default"/>.</param>
        /// <returns>Sketch.</returns>
        public static ProbabilisticSketch Load(ValueTypeEnum kind, string parametersJson, string countersJson, SketchImageSource image, int pageSizeBytes, ProbabilisticSettings? settings)
        {
            if (parametersJson == null) throw new ArgumentNullException(nameof(parametersJson));
            if (countersJson == null) throw new ArgumentNullException(nameof(countersJson));
            if (image == null) throw new ArgumentNullException(nameof(image));
            ProbabilisticSettings s = settings ?? ProbabilisticSettings.Default;
            SketchPageTracker tracker = new SketchPageTracker(pageSizeBytes);
            using (JsonDocument p = JsonDocument.Parse(parametersJson))
            using (JsonDocument c = JsonDocument.Parse(countersJson))
            {
                switch (kind)
                {
                    case ValueTypeEnum.BloomFilter:
                        return ScalingBloomFilter.Load(p.RootElement, c.RootElement, image, tracker, s.MaxSketchBytes);
                    case ValueTypeEnum.CuckooFilter:
                        return CuckooFilter.Load(p.RootElement, c.RootElement, image, tracker, s);
                    case ValueTypeEnum.CountMinSketch:
                        return CountMinSketch.Load(p.RootElement, c.RootElement, image, tracker, s.MaxSketchBytes);
                    case ValueTypeEnum.TopK:
                        return TopK.Load(p.RootElement, c.RootElement, image, tracker, s.MaxSketchBytes);
                    case ValueTypeEnum.TDigest:
                        return TDigest.Load(p.RootElement, c.RootElement, image, tracker, s.MaxSketchBytes);
                    default:
                        throw new ArgumentException("Not a probabilistic type: " + kind + ".", nameof(kind));
                }
            }
        }

        /// <summary>
        /// Rebuild a Bloom filter from its header over pages that are loaded as needed
        /// (<see cref="SketchPageTracker.Partial"/>).
        /// </summary>
        /// <param name="parametersJson">Parameters JSON.</param>
        /// <param name="countersJson">Counters JSON.</param>
        /// <param name="pages">The loaded pages by number, each of the full page size; may be filled afterwards.</param>
        /// <param name="pageSizeBytes">Page size of the stored pages.</param>
        /// <param name="settings">Settings.</param>
        /// <returns>Filter.</returns>
        internal static ScalingBloomFilter LoadPartialBloom(string parametersJson, string countersJson, Dictionary<long, byte[]> pages, int pageSizeBytes, ProbabilisticSettings settings)
        {
            SketchPageTracker tracker = new SketchPageTracker(pageSizeBytes) { Partial = pages };
            using (JsonDocument p = JsonDocument.Parse(parametersJson))
            using (JsonDocument c = JsonDocument.Parse(countersJson))
            {
                return ScalingBloomFilter.Load(p.RootElement, c.RootElement, SketchImageSource.Empty(), tracker, settings.MaxSketchBytes);
            }
        }

        /// <summary>
        /// Pack a sketch into one blob.
        /// </summary>
        /// <param name="sketch">Sketch.</param>
        /// <returns>Blob.</returns>
        public static byte[] EncodeBlob(ProbabilisticSketch sketch)
        {
            if (sketch == null) throw new ArgumentNullException(nameof(sketch));
            byte[] p = Encoding.UTF8.GetBytes(sketch.GetParametersJson());
            byte[] c = Encoding.UTF8.GetBytes(sketch.GetCountersJson());
            long imageLength = sketch.ImageLength;
            long total = 8L + p.Length + c.Length + imageLength;
            if (total > Int32.MaxValue - 64) throw new InvalidOperationException("The sketch is too large for one buffer.");
            byte[] blob = new byte[total];
            BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(0), (uint)p.Length);
            p.CopyTo(blob, 4);
            BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(4 + p.Length), (uint)c.Length);
            c.CopyTo(blob, 8 + p.Length);
            sketch.CopyImage(0, blob.AsSpan(8 + p.Length + c.Length));
            return blob;
        }

        /// <summary>
        /// Unpack a blob from <see cref="EncodeBlob"/>.
        /// </summary>
        /// <param name="kind">Type.</param>
        /// <param name="blob">Blob.</param>
        /// <param name="settings">Settings, or null for the defaults.</param>
        /// <returns>Sketch.</returns>
        public static ProbabilisticSketch DecodeBlob(ValueTypeEnum kind, ReadOnlyMemory<byte> blob, ProbabilisticSettings? settings)
        {
            ReadOnlySpan<byte> s = blob.Span;
            if (s.Length < 8) throw new FormatException("Truncated sketch blob.");
            uint pLen = BinaryPrimitives.ReadUInt32LittleEndian(s);
            if (pLen > (uint)(s.Length - 8)) throw new FormatException("Truncated sketch blob.");
            string p = Encoding.UTF8.GetString(s.Slice(4, (int)pLen));
            uint cLen = BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(4 + (int)pLen));
            if (cLen > (uint)(s.Length - 8 - (int)pLen)) throw new FormatException("Truncated sketch blob.");
            string c = Encoding.UTF8.GetString(s.Slice(8 + (int)pLen, (int)cLen));
            ReadOnlyMemory<byte> image = blob.Slice(8 + (int)pLen + (int)cLen);
            ProbabilisticSketch sketch = Load(kind, p, c, SketchImageSource.FromBytes(image), SketchPageTracker.DefaultPageSizeBytes, settings);
            if (sketch.ImageLength != image.Length) throw new FormatException("The sketch image length does not match its header.");
            return sketch;
        }

        #endregion
    }
}
