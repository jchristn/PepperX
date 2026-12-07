namespace PepperX.Core.DataTypes.Vectors
{
    using System;
    using System.Buffers.Binary;
    using System.Numerics;
    using System.Runtime.InteropServices;

    /// <summary>
    /// Redis's vector set arithmetic (<c>modules/vector-sets/hnsw.c</c>, 8.12.1), bit for bit: L2 normalization,
    /// <c>Q8</c> and <c>BIN</c> quantization, the cosine distance of each representation, and the reverse
    /// (dequantization and de-normalization) that <c>VEMB</c> reports. Vectors are normalized on insert, so the
    /// distance is <c>1 - dot product</c> in [0, 2] and the similarity score Redis replies is
    /// <c>1 - distance / 2</c>.
    /// <para>
    /// Stored vectors use Redis's raw layout, the bytes <c>VEMB ... RAW</c> returns: <c>NOQUANT</c> is the
    /// normalized vector as little-endian 32-bit floats, <c>Q8</c> one signed byte per component (the per-vector
    /// range is kept beside it), and <c>BIN</c> little-endian 64-bit words with bit <c>j % 64</c> of word
    /// <c>j / 64</c> set when component <c>j</c> is positive.
    /// </para>
    /// <para>
    /// Float arithmetic is single precision and evaluated in Redis's order. The reference Redis runs on x86-64 with
    /// AVX2 and FMA, where Redis computes <c>NOQUANT</c> dot products of 16 or more components with two 8-lane fused
    /// multiply-add accumulators; <see cref="EmulateAvx2"/> reproduces that order so scores match it exactly.
    /// Quantized distances are integer sums and match on every platform.
    /// </para>
    /// </summary>
    public static class VectorQuantizer
    {
        #region Public-Members

        /// <summary>
        /// Whether <c>NOQUANT</c> distances of 16 or more components follow Redis's AVX2 kernel (two 8-lane fused
        /// multiply-add accumulators, then a horizontal add) rather than its scalar fallback. Default true, which
        /// matches Redis on any x86-64 CPU with AVX2 and FMA (and so the reference Redis). Set false to match a Redis
        /// built for a CPU without them (for example arm64). Changing it affects only the last bits of scores.
        /// </summary>
        public static bool EmulateAvx2
        {
            get
            {
                return _EmulateAvx2;
            }
            set
            {
                _EmulateAvx2 = value;
            }
        }

        #endregion

        #region Private-Members

        private static bool _EmulateAvx2 = true;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Bytes of one stored vector (Redis <c>hnsw_quants_bytes</c>).
        /// </summary>
        /// <param name="quantization">Quantization.</param>
        /// <param name="dimension">Vector dimension.</param>
        /// <returns>Bytes.</returns>
        public static int QuantBytes(VectorQuantizationEnum quantization, int dimension)
        {
            switch (quantization)
            {
                case VectorQuantizationEnum.NoQuant:
                    return dimension * 4;
                case VectorQuantizationEnum.Q8:
                    return dimension;
                case VectorQuantizationEnum.Bin:
                    return (dimension + 63) / 64 * 8;
                default:
                    throw new ArgumentOutOfRangeException(nameof(quantization));
            }
        }

        /// <summary>
        /// The quantization name <c>VINFO</c> and <c>VEMB ... RAW</c> report: <c>f32</c>, <c>int8</c>, or
        /// <c>bin</c>.
        /// </summary>
        /// <param name="quantization">Quantization.</param>
        /// <returns>Name.</returns>
        public static string RedisName(VectorQuantizationEnum quantization)
        {
            switch (quantization)
            {
                case VectorQuantizationEnum.NoQuant:
                    return "f32";
                case VectorQuantizationEnum.Q8:
                    return "int8";
                case VectorQuantizationEnum.Bin:
                    return "bin";
                default:
                    return "unknown";
            }
        }

        /// <summary>
        /// The option name of a quantization as <c>VADD</c> takes it and the envelope writes it: <c>NOQUANT</c>,
        /// <c>Q8</c>, or <c>BIN</c>.
        /// </summary>
        /// <param name="quantization">Quantization.</param>
        /// <returns>Name.</returns>
        public static string OptionName(VectorQuantizationEnum quantization)
        {
            switch (quantization)
            {
                case VectorQuantizationEnum.NoQuant:
                    return "NOQUANT";
                case VectorQuantizationEnum.Bin:
                    return "BIN";
                default:
                    return "Q8";
            }
        }

        /// <summary>
        /// Parse an option name (<c>NOQUANT</c>, <c>Q8</c>, <c>BIN</c>, any case).
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="quantization">Quantization.</param>
        /// <returns>True when known.</returns>
        public static bool TryParseOptionName(string? name, out VectorQuantizationEnum quantization)
        {
            quantization = VectorQuantizationEnum.Q8;
            if (String.Equals(name, "NOQUANT", StringComparison.OrdinalIgnoreCase)) quantization = VectorQuantizationEnum.NoQuant;
            else if (String.Equals(name, "BIN", StringComparison.OrdinalIgnoreCase)) quantization = VectorQuantizationEnum.Bin;
            else if (!String.Equals(name, "Q8", StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        /// <summary>
        /// L2-normalize a vector in place (Redis <c>hnsw_normalize_vector</c>). An all-zero vector is left alone and
        /// its L2 is reported as 1, the value Redis keeps for it.
        /// </summary>
        /// <param name="vector">Vector, normalized in place.</param>
        /// <returns>The L2 norm before normalization (1 for an all-zero vector).</returns>
        public static float Normalize(Span<float> vector)
        {
            float l2 = 0;
            int dim = vector.Length;
            int i;
            for (i = 0; i + 3 < dim; i += 4)
            {
                float group = vector[i] * vector[i] + vector[i + 1] * vector[i + 1];
                group = group + vector[i + 2] * vector[i + 2];
                group = group + vector[i + 3] * vector[i + 3];
                l2 = l2 + group;
            }
            for (; i < dim; i++) l2 = l2 + vector[i] * vector[i];
            if (l2 == 0) return 1f;

            l2 = MathF.Sqrt(l2);
            for (i = 0; i < dim; i++) vector[i] = vector[i] / l2;
            return l2;
        }

        /// <summary>
        /// Quantize a normalized vector into Redis's raw layout.
        /// </summary>
        /// <param name="quantization">Quantization.</param>
        /// <param name="normalized">Normalized vector.</param>
        /// <param name="range">The <c>Q8</c> range (largest absolute component), else 0.</param>
        /// <returns>Raw stored bytes.</returns>
        public static byte[] Quantize(VectorQuantizationEnum quantization, ReadOnlySpan<float> normalized, out float range)
        {
            range = 0;
            byte[] quants = new byte[QuantBytes(quantization, normalized.Length)];
            switch (quantization)
            {
                case VectorQuantizationEnum.NoQuant:
                    for (int j = 0; j < normalized.Length; j++) BinaryPrimitives.WriteSingleLittleEndian(quants.AsSpan(j * 4), normalized[j]);
                    break;
                case VectorQuantizationEnum.Q8:
                    range = QuantizeQ8(normalized, MemoryMarshal.Cast<byte, sbyte>(quants.AsSpan()));
                    break;
                case VectorQuantizationEnum.Bin:
                    QuantizeBin(normalized, quants);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(quantization));
            }
            return quants;
        }

        /// <summary>
        /// Redis <c>quantize_to_q8</c>: scale by <c>127 / max |x|</c> and round half away from zero.
        /// </summary>
        /// <param name="source">Normalized vector.</param>
        /// <param name="destination">One signed byte per component.</param>
        /// <returns>The range (largest absolute component; 0 for an all-zero vector).</returns>
        public static float QuantizeQ8(ReadOnlySpan<float> source, Span<sbyte> destination)
        {
            float maxAbs = 0;
            for (int j = 0; j < source.Length; j++)
            {
                if (source[j] > maxAbs) maxAbs = source[j];
                if (-source[j] > maxAbs) maxAbs = -source[j];
            }
            if (maxAbs == 0)
            {
                destination.Slice(0, source.Length).Clear();
                return 0;
            }

            float scale = 127.0f / maxAbs;
            for (int j = 0; j < source.Length; j++)
            {
                destination[j] = CToInt8(MathF.Round(source[j] * scale, MidpointRounding.AwayFromZero));
            }
            return maxAbs;
        }

        /// <summary>
        /// Redis <c>quantize_to_bin</c>: one bit per component, set when the component is positive.
        /// </summary>
        /// <param name="source">Vector.</param>
        /// <param name="destination">Little-endian 64-bit words, <c>(dim + 63) / 64 * 8</c> bytes.</param>
        public static void QuantizeBin(ReadOnlySpan<float> source, Span<byte> destination)
        {
            destination.Clear();
            for (int j = 0; j < source.Length; j++)
            {
                if (source[j] > 0) destination[(j / 64) * 8 + ((j & 63) >> 3)] |= (byte)(1 << (j & 7));
            }
        }

        /// <summary>
        /// The vector Redis reports for a stored node (<c>hnsw_get_node_vector</c>): dequantized and multiplied by
        /// the stored L2 (a <c>BIN</c> vector reports -1 and 1 without de-normalizing).
        /// </summary>
        /// <param name="quantization">Quantization.</param>
        /// <param name="dimension">Dimension.</param>
        /// <param name="quants">Raw stored bytes.</param>
        /// <param name="l2">Stored L2.</param>
        /// <param name="range">Stored <c>Q8</c> range.</param>
        /// <returns>Vector.</returns>
        public static float[] Dequantize(VectorQuantizationEnum quantization, int dimension, ReadOnlySpan<byte> quants, float l2, float range)
        {
            float[] vec = new float[dimension];
            switch (quantization)
            {
                case VectorQuantizationEnum.NoQuant:
                    for (int j = 0; j < dimension; j++) vec[j] = BinaryPrimitives.ReadSingleLittleEndian(quants.Slice(j * 4));
                    break;
                case VectorQuantizationEnum.Q8:
                    for (int j = 0; j < dimension; j++) vec[j] = ((sbyte)quants[j] * range) / 127;
                    break;
                case VectorQuantizationEnum.Bin:
                    for (int j = 0; j < dimension; j++)
                    {
                        bool set = (quants[(j / 64) * 8 + ((j & 63) >> 3)] & (1 << (j & 7))) != 0;
                        vec[j] = set ? 1.0f : -1.0f;
                    }
                    return vec;
            }
            for (int j = 0; j < dimension; j++) vec[j] = vec[j] * l2;
            return vec;
        }

        /// <summary>
        /// Cosine distance between two stored vectors of the same quantization (Redis <c>hnsw_distance</c>).
        /// </summary>
        /// <param name="quantization">Quantization.</param>
        /// <param name="dimension">Dimension.</param>
        /// <param name="a">First vector's raw bytes.</param>
        /// <param name="rangeA">First vector's <c>Q8</c> range.</param>
        /// <param name="b">Second vector's raw bytes.</param>
        /// <param name="rangeB">Second vector's <c>Q8</c> range.</param>
        /// <returns>Distance in [0, 2].</returns>
        public static float Distance(VectorQuantizationEnum quantization, int dimension, ReadOnlySpan<byte> a, float rangeA, ReadOnlySpan<byte> b, float rangeB)
        {
            switch (quantization)
            {
                case VectorQuantizationEnum.NoQuant:
                    return DistanceFloat(MemoryMarshal.Cast<byte, float>(a), MemoryMarshal.Cast<byte, float>(b), dimension);
                case VectorQuantizationEnum.Q8:
                    return DistanceQ8(MemoryMarshal.Cast<byte, sbyte>(a), MemoryMarshal.Cast<byte, sbyte>(b), dimension, rangeA, rangeB);
                case VectorQuantizationEnum.Bin:
                    return DistanceBin(MemoryMarshal.Cast<byte, ulong>(a), MemoryMarshal.Cast<byte, ulong>(b), dimension);
                default:
                    throw new ArgumentOutOfRangeException(nameof(quantization));
            }
        }

        /// <summary>
        /// <c>NOQUANT</c> distance, <c>1 - dot</c> (Redis <c>vectors_distance_float</c>, with the AVX2 kernel for 16
        /// or more components when <see cref="EmulateAvx2"/> is set).
        /// </summary>
        /// <param name="x">First normalized vector.</param>
        /// <param name="y">Second normalized vector.</param>
        /// <param name="dim">Dimension.</param>
        /// <returns>Distance.</returns>
        public static float DistanceFloat(ReadOnlySpan<float> x, ReadOnlySpan<float> y, int dim)
        {
            if (_EmulateAvx2 && dim >= 16) return DistanceFloatAvx2(x, y, dim);

            float dot0 = 0.0f;
            float dot1 = 0.0f;
            int i;
            for (i = 0; i + 7 < dim; i += 8)
            {
                float a = x[i] * y[i] + x[i + 1] * y[i + 1];
                a = a + x[i + 2] * y[i + 2];
                a = a + x[i + 3] * y[i + 3];
                dot0 = dot0 + a;

                float b = x[i + 4] * y[i + 4] + x[i + 5] * y[i + 5];
                b = b + x[i + 6] * y[i + 6];
                b = b + x[i + 7] * y[i + 7];
                dot1 = dot1 + b;
            }
            for (; i < dim; i++) dot0 = dot0 + x[i] * y[i];
            return 1.0f - (dot0 + dot1);
        }

        /// <summary>
        /// <c>Q8</c> distance (Redis <c>vectors_distance_q8</c>): an integer dot product scaled by both ranges,
        /// clamped to [0, 2]; 1 when either vector is all zero.
        /// </summary>
        /// <param name="x">First vector.</param>
        /// <param name="y">Second vector.</param>
        /// <param name="dim">Dimension.</param>
        /// <param name="rangeA">First range.</param>
        /// <param name="rangeB">Second range.</param>
        /// <returns>Distance.</returns>
        public static float DistanceQ8(ReadOnlySpan<sbyte> x, ReadOnlySpan<sbyte> y, int dim, float rangeA, float rangeB)
        {
            if (rangeA == 0 || rangeB == 0) return 1.0f;
            float scaleProduct = (rangeA / 127) * (rangeB / 127);

            int dot = 0;
            int i = 0;
            if (Vector.IsHardwareAccelerated && dim >= Vector<short>.Count)
            {
                Vector<int> acc = Vector<int>.Zero;
                int step = Vector<sbyte>.Count;
                for (; i + step <= dim; i += step)
                {
                    Vector<sbyte> vx = new Vector<sbyte>(x.Slice(i, step));
                    Vector<sbyte> vy = new Vector<sbyte>(y.Slice(i, step));
                    Vector<short> xl;
                    Vector<short> xh;
                    Vector<short> yl;
                    Vector<short> yh;
                    Vector.Widen(vx, out xl, out xh);
                    Vector.Widen(vy, out yl, out yh);
                    Vector<int> a0;
                    Vector<int> a1;
                    Vector<int> b0;
                    Vector<int> b1;
                    Vector.Widen(xl, out a0, out a1);
                    Vector.Widen(yl, out b0, out b1);
                    acc += a0 * b0 + a1 * b1;
                    Vector.Widen(xh, out a0, out a1);
                    Vector.Widen(yh, out b0, out b1);
                    acc += a0 * b0 + a1 * b1;
                }
                dot = Vector.Sum(acc);
            }
            for (; i < dim; i++) dot += x[i] * y[i];

            float distance = 1.0f - dot * scaleProduct;
            if (distance < 0) distance = 0;
            else if (distance > 2) distance = 2;
            return distance;
        }

        /// <summary>
        /// <c>BIN</c> distance (Redis <c>vectors_distance_bin</c>): <c>2 * differing bits / dim</c>.
        /// </summary>
        /// <param name="x">First vector's words.</param>
        /// <param name="y">Second vector's words.</param>
        /// <param name="dim">Dimension.</param>
        /// <returns>Distance.</returns>
        public static float DistanceBin(ReadOnlySpan<ulong> x, ReadOnlySpan<ulong> y, int dim)
        {
            int len = (dim + 63) / 64;
            uint opposite = 0;
            for (int j = 0; j < len; j++) opposite += (uint)BitOperations.PopCount(x[j] ^ y[j]);
            return (float)opposite * 2 / dim;
        }

        /// <summary>
        /// The similarity score Redis replies for a distance (<c>VSIM WITHSCORES</c>): <c>1 - distance / 2</c> in
        /// double precision.
        /// </summary>
        /// <param name="distance">Distance.</param>
        /// <returns>Score in [0, 1].</returns>
        public static double Similarity(float distance)
        {
            return 1.0 - distance / 2.0;
        }

        /// <summary>
        /// The score <c>VLINKS ... WITHSCORES</c> replies: the similarity rounded to single precision, as Redis
        /// stores it in a <c>float</c> before replying.
        /// </summary>
        /// <param name="distance">Distance.</param>
        /// <returns>Score.</returns>
        public static double LinkSimilarity(float distance)
        {
            return (float)(1.0 - distance / 2.0);
        }

        /// <summary>
        /// Read a <c>FP32</c> blob (little-endian 32-bit floats).
        /// </summary>
        /// <param name="blob">Blob; its length must be a positive multiple of 4.</param>
        /// <returns>Vector.</returns>
        public static float[] FromFp32(ReadOnlySpan<byte> blob)
        {
            float[] vec = new float[blob.Length / 4];
            for (int j = 0; j < vec.Length; j++) vec[j] = BinaryPrimitives.ReadSingleLittleEndian(blob.Slice(j * 4));
            return vec;
        }

        /// <summary>
        /// Write a vector as a <c>FP32</c> blob.
        /// </summary>
        /// <param name="vector">Vector.</param>
        /// <returns>Little-endian 32-bit floats.</returns>
        public static byte[] ToFp32(ReadOnlySpan<float> vector)
        {
            byte[] blob = new byte[vector.Length * 4];
            for (int j = 0; j < vector.Length; j++) BinaryPrimitives.WriteSingleLittleEndian(blob.AsSpan(j * 4), vector[j]);
            return blob;
        }

        #endregion

        #region Private-Methods

        private static float DistanceFloatAvx2(ReadOnlySpan<float> x, ReadOnlySpan<float> y, int dim)
        {
            // vectors_distance_float_avx2: two 8-wide FMA accumulators, Redis's horizontal sum, then the tail with a
            // separate multiply and add (the module builds with -std=c11, so GCC does not contract it). Verified
            // against Redis 8.12.1 for dimensions 16, 17, and 33.
            Span<float> sum1 = stackalloc float[8];
            Span<float> sum2 = stackalloc float[8];
            sum1.Clear();
            sum2.Clear();
            int i;
            for (i = 0; i + 15 < dim; i += 16)
            {
                for (int l = 0; l < 8; l++)
                {
                    sum1[l] = MathF.FusedMultiplyAdd(x[i + l], y[i + l], sum1[l]);
                    sum2[l] = MathF.FusedMultiplyAdd(x[i + 8 + l], y[i + 8 + l], sum2[l]);
                }
            }

            Span<float> half = stackalloc float[4];
            for (int l = 0; l < 4; l++) half[l] = (sum1[4 + l] + sum2[4 + l]) + (sum1[l] + sum2[l]);
            float dot = (half[0] + half[1]) + (half[2] + half[3]);

            for (; i < dim; i++) dot = dot + x[i] * y[i];
            return 1.0f - dot;
        }

        private static sbyte CToInt8(float rounded)
        {
            // C converts through int (cvttss2si) and keeps the low byte; NaN and out-of-range give 0x80000000.
            if (Single.IsNaN(rounded) || rounded >= 2147483648.0f || rounded < -2147483648.0f) return 0;
            return unchecked((sbyte)(int)rounded);
        }

        #endregion
    }
}
