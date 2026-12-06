namespace PepperX.Core.DataTypes
{
    using System;

    /// <summary>
    /// Redis's HyperLogLog string format and algorithms, byte for byte: the 16-byte <c>HYLL</c> header with
    /// the cached cardinality, the sparse (ZERO, XZERO, VAL opcodes) and dense (16,384 six-bit registers)
    /// encodings, promotion from sparse to dense, and the improved estimator. A PepperX HLL string can be
    /// copied to Redis with GET and SET and keeps working, and the reverse.
    /// <para>
    /// The value is a mutable byte buffer; every method that changes it may replace the buffer, so callers
    /// keep the returned or updated array.
    /// </para>
    /// </summary>
    public static class HyperLogLog
    {
        #region Public-Members

        /// <summary>
        /// Number of registers (2^14).
        /// </summary>
        public static int Registers
        {
            get
            {
                return _Registers;
            }
        }

        /// <summary>
        /// Size of the header in bytes.
        /// </summary>
        public static int HeaderSize
        {
            get
            {
                return _HeaderSize;
            }
        }

        /// <summary>
        /// Total size of a dense HLL string.
        /// </summary>
        public static int DenseSize
        {
            get
            {
                return _HeaderSize + ((_Registers * _Bits) + 7) / 8;
            }
        }

        /// <summary>
        /// Redis's <c>hll-sparse-max-bytes</c>: a sparse HLL that would grow beyond this is promoted to dense.
        /// Default 3000.
        /// </summary>
        public static int SparseMaxBytes { get; set; } = 3000;

        #endregion

        #region Private-Members

        private static readonly int _P = 14;
        private static readonly int _Q = 64 - 14;
        private static readonly int _Registers = 1 << 14;
        private static readonly int _Bits = 6;
        private static readonly int _RegisterMax = (1 << 6) - 1;
        private static readonly int _HeaderSize = 16;
        private static readonly byte _EncodingDense = 0;
        private static readonly byte _EncodingSparse = 1;
        private static readonly int _SparseValMaxValue = 32;
        private static readonly int _SparseValMaxLen = 4;
        private static readonly int _SparseZeroMaxLen = 64;
        private static readonly int _SparseXZeroMaxLen = 16384;
        private static readonly double _AlphaInf = 0.721347520444481703680;

        #endregion

        #region Public-Methods

        /// <summary>
        /// A new, empty HLL in the sparse encoding, exactly as Redis creates one.
        /// </summary>
        /// <returns>HLL bytes.</returns>
        public static byte[] Create()
        {
            int sparseLength = _HeaderSize + (((_Registers + (_SparseXZeroMaxLen - 1)) / _SparseXZeroMaxLen) * 2);
            byte[] buf = new byte[sparseLength];
            buf[0] = (byte)'H';
            buf[1] = (byte)'Y';
            buf[2] = (byte)'L';
            buf[3] = (byte)'L';
            buf[4] = _EncodingSparse;
            int p = _HeaderSize;
            int aux = _Registers;
            while (aux > 0)
            {
                int xzero = Math.Min(_SparseXZeroMaxLen, aux);
                SetXZero(buf, p, xzero);
                p += 2;
                aux -= xzero;
            }
            return buf;
        }

        /// <summary>
        /// Whether bytes are a structurally valid HLL (Redis's <c>isHLLObjectOrReply</c> checks).
        /// </summary>
        /// <param name="value">Value bytes.</param>
        /// <returns>True when valid.</returns>
        public static bool IsValid(ReadOnlySpan<byte> value)
        {
            if (value.Length < _HeaderSize) return false;
            if (value[0] != 'H' || value[1] != 'Y' || value[2] != 'L' || value[3] != 'L') return false;
            if (value[4] > _EncodingSparse) return false;
            if (value[4] == _EncodingDense && value.Length != DenseSize) return false;
            return true;
        }

        /// <summary>
        /// Add an element (Redis <c>hllAdd</c>).
        /// </summary>
        /// <param name="hll">HLL bytes; replaced when the representation grows or is promoted.</param>
        /// <param name="element">Element bytes.</param>
        /// <returns>1 when a register changed, 0 when not, -1 when the sparse representation is corrupt.</returns>
        public static int Add(ref byte[] hll, ReadOnlySpan<byte> element)
        {
            int index;
            int count = PatternLength(element, out index);
            if (hll[4] == _EncodingDense) return DenseSet(hll, index, count);
            return SparseSet(ref hll, index, count);
        }

        /// <summary>
        /// Mark the cached cardinality stale, as Redis does after a change.
        /// </summary>
        /// <param name="hll">HLL bytes.</param>
        public static void InvalidateCache(byte[] hll)
        {
            hll[15] |= 0x80;
        }

        /// <summary>
        /// Whether the cached cardinality is current.
        /// </summary>
        /// <param name="hll">HLL bytes.</param>
        /// <returns>True when valid.</returns>
        public static bool IsCacheValid(ReadOnlySpan<byte> hll)
        {
            return (hll[15] & 0x80) == 0;
        }

        /// <summary>
        /// Read the cached cardinality.
        /// </summary>
        /// <param name="hll">HLL bytes.</param>
        /// <returns>Cached value.</returns>
        public static ulong ReadCache(ReadOnlySpan<byte> hll)
        {
            ulong card = 0;
            for (int i = 0; i < 8; i++) card |= (ulong)hll[8 + i] << (8 * i);
            return card;
        }

        /// <summary>
        /// Store a cardinality in the header cache (Redis PFCOUNT writes it back to the key).
        /// </summary>
        /// <param name="hll">HLL bytes.</param>
        /// <param name="card">Cardinality.</param>
        public static void WriteCache(byte[] hll, ulong card)
        {
            for (int i = 0; i < 8; i++) hll[8 + i] = (byte)((card >> (8 * i)) & 0xff);
        }

        /// <summary>
        /// Estimate the cardinality of one HLL (Redis <c>hllCount</c>).
        /// </summary>
        /// <param name="hll">HLL bytes.</param>
        /// <param name="invalid">Set when the sparse representation is corrupt.</param>
        /// <returns>Estimated cardinality.</returns>
        public static ulong Count(ReadOnlySpan<byte> hll, out bool invalid)
        {
            int[] histogram = new int[_Q + 2];
            invalid = false;
            if (hll[4] == _EncodingDense)
            {
                ReadOnlySpan<byte> regs = hll.Slice(_HeaderSize);
                for (int j = 0; j < _Registers; j++) histogram[DenseGet(regs, j)]++;
            }
            else
            {
                invalid = !SparseHistogram(hll, histogram);
                if (invalid) return 0;
            }
            return Estimate(histogram);
        }

        /// <summary>
        /// Estimate the cardinality of raw registers (one byte per register), as PFCOUNT does for several keys.
        /// </summary>
        /// <param name="registers">16,384 register values.</param>
        /// <returns>Estimated cardinality.</returns>
        public static ulong CountRaw(ReadOnlySpan<byte> registers)
        {
            int[] histogram = new int[_Q + 2];
            for (int j = 0; j < _Registers; j++) histogram[registers[j]]++;
            return Estimate(histogram);
        }

        /// <summary>
        /// Merge an HLL into a raw register array, keeping the maximum per register (Redis <c>hllMerge</c>).
        /// </summary>
        /// <param name="max">16,384 register values, updated in place.</param>
        /// <param name="hll">HLL bytes.</param>
        /// <returns>False when the sparse representation is corrupt.</returns>
        public static bool Merge(byte[] max, ReadOnlySpan<byte> hll)
        {
            if (hll[4] == _EncodingDense)
            {
                ReadOnlySpan<byte> regs = hll.Slice(_HeaderSize);
                for (int i = 0; i < _Registers; i++)
                {
                    int val = DenseGet(regs, i);
                    if (val > max[i]) max[i] = (byte)val;
                }
                return true;
            }

            int p = _HeaderSize;
            int end = hll.Length;
            int idx = 0;
            while (p < end)
            {
                byte b = hll[p];
                if (IsZero(b))
                {
                    idx += (b & 0x3f) + 1;
                    p++;
                }
                else if (IsXZero(b))
                {
                    if (p + 1 >= end) return false;
                    idx += XZeroLen(hll[p], hll[p + 1]);
                    p += 2;
                }
                else
                {
                    int runlen = (b & 0x3) + 1;
                    int regval = ((b >> 2) & 0x1f) + 1;
                    if ((runlen + idx) > _Registers) break;
                    while (runlen-- > 0)
                    {
                        if (regval > max[idx]) max[idx] = (byte)regval;
                        idx++;
                    }
                    p++;
                }
            }
            return idx == _Registers;
        }

        /// <summary>
        /// Write merged registers into a destination HLL the way PFMERGE does: overwrite every register when
        /// <paramref name="useDense"/> (promoting first), otherwise set each non-zero register in turn.
        /// </summary>
        /// <param name="hll">Destination HLL bytes; replaced when it grows or is promoted.</param>
        /// <param name="max">Merged registers.</param>
        /// <param name="useDense">Whether any source was dense.</param>
        /// <returns>False when the destination is corrupt.</returns>
        public static bool StoreMerged(ref byte[] hll, byte[] max, bool useDense)
        {
            if (useDense)
            {
                if (!PromoteToDense(ref hll)) return false;
                for (int j = 0; j < _Registers; j++) DenseSetRaw(hll, j, max[j]);
            }
            else
            {
                for (int j = 0; j < _Registers; j++)
                {
                    if (max[j] == 0) continue;
                    if (hll[4] == _EncodingDense) DenseSet(hll, j, max[j]);
                    else if (SparseSet(ref hll, j, max[j]) < 0) return false;
                }
            }
            InvalidateCache(hll);
            return true;
        }

        /// <summary>
        /// Convert a sparse HLL to dense (Redis <c>hllSparseToDense</c>); a dense HLL is left as is.
        /// </summary>
        /// <param name="hll">HLL bytes; replaced.</param>
        /// <returns>False when the sparse representation is corrupt.</returns>
        public static bool PromoteToDense(ref byte[] hll)
        {
            if (hll[4] == _EncodingDense) return true;

            byte[] dense = new byte[DenseSize];
            Array.Copy(hll, 0, dense, 0, _HeaderSize);
            dense[4] = _EncodingDense;

            int idx = 0;
            int p = _HeaderSize;
            int end = hll.Length;
            while (p < end)
            {
                byte b = hll[p];
                if (IsZero(b))
                {
                    idx += (b & 0x3f) + 1;
                    p++;
                }
                else if (IsXZero(b))
                {
                    if (p + 1 >= end) return false;
                    idx += XZeroLen(hll[p], hll[p + 1]);
                    p += 2;
                }
                else
                {
                    int runlen = (b & 0x3) + 1;
                    int regval = ((b >> 2) & 0x1f) + 1;
                    if ((runlen + idx) > _Registers) break;
                    while (runlen-- > 0)
                    {
                        DenseSetRaw(dense, idx, regval);
                        idx++;
                    }
                    p++;
                }
            }

            if (idx != _Registers) return false;
            hll = dense;
            return true;
        }

        /// <summary>
        /// Register index and run length (Redis <c>hllPatLen</c>) for an element.
        /// </summary>
        /// <param name="element">Element bytes.</param>
        /// <param name="index">Register index.</param>
        /// <returns>Run length of zeros plus one.</returns>
        public static int PatternLength(ReadOnlySpan<byte> element, out int index)
        {
            ulong hash = MurmurHash64A.Hash(element, MurmurHash64A.HyperLogLogSeed);
            index = (int)(hash & (ulong)(_Registers - 1));
            hash >>= _P;
            hash |= 1UL << _Q;
            ulong bit = 1;
            int count = 1;
            while ((hash & bit) == 0)
            {
                count++;
                bit <<= 1;
            }
            return count;
        }

        #endregion

        #region Private-Methods

        private static ulong Estimate(int[] histogram)
        {
            double m = _Registers;
            double z = m * Tau((m - histogram[_Q + 1]) / m);
            for (int j = _Q; j >= 1; --j)
            {
                z += histogram[j];
                z *= 0.5;
            }
            z += m * Sigma(histogram[0] / m);
            double e = Math.Round(_AlphaInf * m * m / z, MidpointRounding.AwayFromZero);
            return (ulong)e;
        }

        private static double Tau(double x)
        {
            if (x == 0.0 || x == 1.0) return 0.0;
            double zPrime;
            double y = 1.0;
            double z = 1 - x;
            do
            {
                x = Math.Sqrt(x);
                zPrime = z;
                y *= 0.5;
                z -= Math.Pow(1 - x, 2) * y;
            }
            while (zPrime != z);
            return z / 3;
        }

        private static double Sigma(double x)
        {
            if (x == 1.0) return Double.PositiveInfinity;
            double zPrime;
            double y = 1;
            double z = x;
            do
            {
                x *= x;
                zPrime = z;
                z += x * y;
                y += y;
            }
            while (zPrime != z);
            return z;
        }

        private static bool SparseHistogram(ReadOnlySpan<byte> hll, int[] histogram)
        {
            int idx = 0;
            int p = _HeaderSize;
            int end = hll.Length;
            while (p < end)
            {
                byte b = hll[p];
                if (IsZero(b))
                {
                    int runlen = (b & 0x3f) + 1;
                    idx += runlen;
                    histogram[0] += runlen;
                    p++;
                }
                else if (IsXZero(b))
                {
                    if (p + 1 >= end) return false;
                    int runlen = XZeroLen(hll[p], hll[p + 1]);
                    idx += runlen;
                    histogram[0] += runlen;
                    p += 2;
                }
                else
                {
                    int runlen = (b & 0x3) + 1;
                    int regval = ((b >> 2) & 0x1f) + 1;
                    idx += runlen;
                    histogram[regval] += runlen;
                    p++;
                }
            }
            return idx == _Registers;
        }

        private static int DenseGet(ReadOnlySpan<byte> regs, int regnum)
        {
            int bytePos = regnum * _Bits / 8;
            int fb = regnum * _Bits & 7;
            int fb8 = 8 - fb;
            int b0 = regs[bytePos];
            int b1 = bytePos + 1 < regs.Length ? regs[bytePos + 1] : 0;
            return ((b0 >> fb) | (b1 << fb8)) & _RegisterMax;
        }

        private static int DenseSet(byte[] hll, int index, int count)
        {
            ReadOnlySpan<byte> regs = new ReadOnlySpan<byte>(hll, _HeaderSize, hll.Length - _HeaderSize);
            int oldcount = DenseGet(regs, index);
            if (count > oldcount)
            {
                DenseSetRaw(hll, index, count);
                return 1;
            }
            return 0;
        }

        private static void DenseSetRaw(byte[] hll, int regnum, int val)
        {
            int bytePos = _HeaderSize + (regnum * _Bits / 8);
            int fb = regnum * _Bits & 7;
            int fb8 = 8 - fb;
            hll[bytePos] = (byte)((hll[bytePos] & ~(_RegisterMax << fb)) | (val << fb));
            if (bytePos + 1 < hll.Length)
            {
                hll[bytePos + 1] = (byte)((hll[bytePos + 1] & ~(_RegisterMax >> fb8)) | (val >> fb8));
            }
        }

        private static bool IsZero(byte b)
        {
            return (b & 0xc0) == 0;
        }

        private static bool IsXZero(byte b)
        {
            return (b & 0xc0) == 0x40;
        }

        private static bool IsVal(byte b)
        {
            return (b & 0x80) != 0;
        }

        private static int XZeroLen(byte b0, byte b1)
        {
            return (((b0 & 0x3f) << 8) | b1) + 1;
        }

        private static byte ValByte(int val, int len)
        {
            return (byte)((((val - 1) << 2) | (len - 1)) | 0x80);
        }

        private static void SetXZero(byte[] buf, int p, int len)
        {
            int l = len - 1;
            buf[p] = (byte)((l >> 8) | 0x40);
            buf[p + 1] = (byte)(l & 0xff);
        }

        private static int SparseSet(ref byte[] hll, int index, int count)
        {
            if (count > _SparseValMaxValue) return PromoteAndSet(ref hll, index, count);

            int sparse = _HeaderSize;
            int p = sparse;
            int end = hll.Length;
            int first = 0;
            int prev = -1;
            int span = 0;

            while (p < end)
            {
                int oplen = 1;
                byte b = hll[p];
                if (IsZero(b))
                {
                    span = (b & 0x3f) + 1;
                }
                else if (IsVal(b))
                {
                    span = (b & 0x3) + 1;
                }
                else
                {
                    if (p + 1 >= end) return -1;
                    span = XZeroLen(hll[p], hll[p + 1]);
                    oplen = 2;
                }
                if (index <= first + span - 1) break;
                prev = p;
                p += oplen;
                first += span;
            }
            if (span == 0 || p >= end) return -1;

            byte op = hll[p];
            bool isZero = IsZero(op);
            bool isXZero = IsXZero(op);
            bool isVal = IsVal(op);
            int next = isXZero ? p + 2 : p + 1;
            if (next >= end) next = -1;

            if (isVal)
            {
                int oldcount = ((op >> 2) & 0x1f) + 1;
                if (oldcount >= count) return 0;
                int runlenVal = (op & 0x3) + 1;
                if (runlenVal == 1)
                {
                    hll[p] = ValByte(count, 1);
                    return Merged(hll, prev, sparse, ref end, out hll);
                }
            }

            if (isZero && ((op & 0x3f) + 1) == 1)
            {
                hll[p] = ValByte(count, 1);
                return Merged(hll, prev, sparse, ref end, out hll);
            }

            byte[] seq = new byte[5];
            int n = 0;
            int last = first + span - 1;
            int len;

            if (isZero || isXZero)
            {
                if (index != first)
                {
                    len = index - first;
                    if (len > _SparseZeroMaxLen)
                    {
                        int l = len - 1;
                        seq[n] = (byte)((l >> 8) | 0x40);
                        seq[n + 1] = (byte)(l & 0xff);
                        n += 2;
                    }
                    else
                    {
                        seq[n] = (byte)(len - 1);
                        n++;
                    }
                }
                seq[n] = ValByte(count, 1);
                n++;
                if (index != last)
                {
                    len = last - index;
                    if (len > _SparseZeroMaxLen)
                    {
                        int l = len - 1;
                        seq[n] = (byte)((l >> 8) | 0x40);
                        seq[n + 1] = (byte)(l & 0xff);
                        n += 2;
                    }
                    else
                    {
                        seq[n] = (byte)(len - 1);
                        n++;
                    }
                }
            }
            else
            {
                int curval = ((op >> 2) & 0x1f) + 1;
                if (index != first)
                {
                    len = index - first;
                    seq[n] = ValByte(curval, len);
                    n++;
                }
                seq[n] = ValByte(count, 1);
                n++;
                if (index != last)
                {
                    len = last - index;
                    seq[n] = ValByte(curval, len);
                    n++;
                }
            }

            int seqlen = n;
            int oldlen = isXZero ? 2 : 1;
            int deltalen = seqlen - oldlen;
            if (deltalen > 0 && hll.Length + deltalen > SparseMaxBytes) return PromoteAndSet(ref hll, index, count);

            byte[] grown = hll;
            if (deltalen != 0)
            {
                grown = new byte[hll.Length + deltalen];
                Array.Copy(hll, 0, grown, 0, p);
                int tailStart = p + oldlen;
                Array.Copy(hll, tailStart, grown, p + seqlen, hll.Length - tailStart);
            }
            Array.Copy(seq, 0, grown, p, seqlen);
            end = grown.Length;
            return Merged(grown, prev, sparse, ref end, out hll);
        }

        private static int Merged(byte[] buf, int prev, int sparse, ref int end, out byte[] result)
        {
            int p = prev >= 0 ? prev : sparse;
            int scanlen = 5;
            byte[] work = buf;
            while (p < end && scanlen-- > 0)
            {
                byte b = work[p];
                if (IsXZero(b))
                {
                    p += 2;
                    continue;
                }
                else if (IsZero(b))
                {
                    p++;
                    continue;
                }

                if (p + 1 < end && IsVal(work[p + 1]))
                {
                    int v1 = ((work[p] >> 2) & 0x1f) + 1;
                    int v2 = ((work[p + 1] >> 2) & 0x1f) + 1;
                    if (v1 == v2)
                    {
                        int len = ((work[p] & 0x3) + 1) + ((work[p + 1] & 0x3) + 1);
                        if (len <= _SparseValMaxLen)
                        {
                            work[p + 1] = ValByte(v1, len);
                            Array.Copy(work, p + 1, work, p, end - (p + 1));
                            end--;
                            continue;
                        }
                    }
                }
                p++;
            }

            if (end != work.Length)
            {
                byte[] shrunk = new byte[end];
                Array.Copy(work, 0, shrunk, 0, end);
                work = shrunk;
            }

            InvalidateCache(work);
            result = work;
            return 1;
        }

        private static int PromoteAndSet(ref byte[] hll, int index, int count)
        {
            if (!PromoteToDense(ref hll)) return -1;
            return DenseSet(hll, index, count);
        }

        #endregion
    }
}
