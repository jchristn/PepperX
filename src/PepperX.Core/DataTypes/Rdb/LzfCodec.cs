namespace PepperX.Core.DataTypes.Rdb
{
    using System;

    /// <summary>
    /// LZF, as Redis builds it (<c>lzf_c.c</c>, <c>lzf_d.c</c> with <c>HLOG</c> 16, <c>VERY_FAST</c>, not
    /// <c>ULTRA_FAST</c>): the compression of RDB strings longer than 20 bytes and of compressed quicklist nodes. The
    /// compressor is a direct port, so the same input gives Redis's bytes. One difference: Redis leaves its hash table
    /// uninitialized (<c>INIT_HTAB</c> 0) and may, very rarely, find a match through a stale slot left by an earlier
    /// call; this port starts from an empty table every time, which is what Redis does on a fresh stack.
    /// </summary>
    public static class LzfCodec
    {
        #region Private-Members

        private static readonly int _HashLog = 16;
        [ThreadStatic]
        private static int[]? _Table;
        [ThreadStatic]
        private static int _TableBase;
        private static readonly int _MaxLiteral = 1 << 5;
        private static readonly int _MaxOffset = 1 << 13;
        private static readonly int _MaxReference = (1 << 8) + (1 << 3);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Compress into a buffer (<c>lzf_compress</c>).
        /// </summary>
        /// <param name="input">Input.</param>
        /// <param name="output">Output; its length is the most the compressed form may take.</param>
        /// <returns>Compressed length, or 0 when the input is empty or does not fit.</returns>
        public static int Compress(ReadOnlySpan<byte> input, Span<byte> output)
        {
            int inLen = input.Length;
            int outLen = output.Length;
            if (inLen == 0 || outLen == 0) return 0;

            int hashSize = 1 << _HashLog;
            // A new table for each of many short strings would cost far more than the strings. An entry of an earlier input is below
            // the base, and so counts as empty.
            int[] htab = _Table ??= new int[hashSize];
            if (_TableBase > Int32.MaxValue - inLen - 1)
            {
                Array.Clear(htab);
                _TableBase = 0;
            }
            int first = _TableBase;
            _TableBase += inLen + 1;
            byte[] op = new byte[outLen + 8];
            int ip = 0;
            int o = 0;
            int lit = 0;
            o++;

            uint hval = inLen >= 2 ? (uint)((input[0] << 8) | input[1]) : 0;
            while (ip < inLen - 2)
            {
                hval = unchecked((hval << 8) | input[ip + 2]);
                int slot = Index(hval, hashSize);
                int refPos = htab[slot] - first - 1;
                htab[slot] = first + ip + 1;

                long off = refPos >= 0 ? (long)ip - refPos - 1 : Int64.MaxValue;
                if (refPos >= 0
                    && off >= 0 && off < _MaxOffset
                    && refPos > 0
                    && input[refPos + 2] == input[ip + 2]
                    && input[refPos] == input[ip] && input[refPos + 1] == input[ip + 1])
                {
                    int len = 2;
                    int maxlen = inLen - ip - len;
                    if (maxlen > _MaxReference) maxlen = _MaxReference;

                    if (o + 3 + 1 >= outLen)
                    {
                        if (o - (lit == 0 ? 1 : 0) + 3 + 1 >= outLen) return 0;
                    }

                    op[o - lit - 1] = unchecked((byte)(lit - 1));
                    o -= lit == 0 ? 1 : 0;

                    if (maxlen > 16)
                    {
                        bool stop = false;
                        for (int u = 0; u < 16; u++)
                        {
                            len++;
                            if (input[refPos + len] != input[ip + len])
                            {
                                stop = true;
                                break;
                            }
                        }
                        if (!stop)
                        {
                            do
                            {
                                len++;
                            }
                            while (len < maxlen && input[refPos + len] == input[ip + len]);
                        }
                    }
                    else
                    {
                        do
                        {
                            len++;
                        }
                        while (len < maxlen && input[refPos + len] == input[ip + len]);
                    }

                    len -= 2;
                    ip++;

                    if (len < 7)
                    {
                        op[o++] = unchecked((byte)((off >> 8) + (len << 5)));
                    }
                    else
                    {
                        op[o++] = unchecked((byte)((off >> 8) + (7 << 5)));
                        op[o++] = unchecked((byte)(len - 7));
                    }
                    op[o++] = unchecked((byte)off);

                    lit = 0;
                    o++;

                    ip += len + 1;
                    if (ip >= inLen - 2) break;

                    ip -= 2;
                    hval = (uint)((input[ip] << 8) | input[ip + 1]);
                    hval = unchecked((hval << 8) | input[ip + 2]);
                    htab[Index(hval, hashSize)] = first + ip + 1;
                    ip++;
                    hval = unchecked((hval << 8) | input[ip + 2]);
                    htab[Index(hval, hashSize)] = first + ip + 1;
                    ip++;
                }
                else
                {
                    if (o >= outLen) return 0;
                    lit++;
                    op[o++] = input[ip++];
                    if (lit == _MaxLiteral)
                    {
                        op[o - lit - 1] = unchecked((byte)(lit - 1));
                        lit = 0;
                        o++;
                    }
                }
            }

            if (o + 3 > outLen) return 0;

            while (ip < inLen)
            {
                lit++;
                op[o++] = input[ip++];
                if (lit == _MaxLiteral)
                {
                    op[o - lit - 1] = unchecked((byte)(lit - 1));
                    lit = 0;
                    o++;
                }
            }

            op[o - lit - 1] = unchecked((byte)(lit - 1));
            o -= lit == 0 ? 1 : 0;
            if (o > outLen) return 0;
            op.AsSpan(0, o).CopyTo(output);
            return o;
        }

        /// <summary>
        /// Compress a string as Redis's RDB writer does (<c>rdbSaveLzfStringObject</c>): only inputs longer than 4
        /// bytes, and only when the result saves at least 4 bytes.
        /// </summary>
        /// <param name="input">Input.</param>
        /// <returns>The compressed bytes, or null when Redis would store the string verbatim.</returns>
        public static byte[]? CompressForRdb(ReadOnlySpan<byte> input)
        {
            if (input.Length <= 4) return null;
            byte[] output = new byte[input.Length - 4];
            int n = Compress(input, output);
            if (n == 0) return null;
            if (n == output.Length) return output;
            return output.AsSpan(0, n).ToArray();
        }

        /// <summary>
        /// Decompress (<c>lzf_decompress</c>).
        /// </summary>
        /// <param name="input">Compressed bytes.</param>
        /// <param name="output">Output buffer.</param>
        /// <returns>Bytes written, or 0 on corrupt input or a too small output.</returns>
        public static int Decompress(ReadOnlySpan<byte> input, Span<byte> output)
        {
            int ip = 0;
            int op = 0;
            int inEnd = input.Length;
            int outEnd = output.Length;
            while (ip < inEnd)
            {
                int ctrl = input[ip++];
                if (ctrl < (1 << 5))
                {
                    ctrl++;
                    if (op + ctrl > outEnd) return 0;
                    if (ip + ctrl > inEnd) return 0;
                    input.Slice(ip, ctrl).CopyTo(output.Slice(op));
                    ip += ctrl;
                    op += ctrl;
                }
                else
                {
                    int len = ctrl >> 5;
                    int reference = op - ((ctrl & 0x1f) << 8) - 1;
                    if (ip >= inEnd) return 0;
                    if (len == 7)
                    {
                        len += input[ip++];
                        if (ip >= inEnd) return 0;
                    }
                    reference -= input[ip++];
                    if (op + len + 2 > outEnd) return 0;
                    if (reference < 0) return 0;
                    len += 2;
                    for (int i = 0; i < len; i++) output[op++] = output[reference++];
                }
            }
            return op;
        }

        /// <summary>
        /// Decompress to exactly the expected length, as Redis's RDB loader requires.
        /// </summary>
        /// <param name="input">Compressed bytes.</param>
        /// <param name="expectedLength">Uncompressed length.</param>
        /// <returns>Bytes.</returns>
        /// <exception cref="RdbFormatException">Corrupt input or a length mismatch.</exception>
        public static byte[] Decompress(ReadOnlySpan<byte> input, int expectedLength)
        {
            if (expectedLength < 0) throw new RdbFormatException("Invalid LZF length.");
            byte[] output = new byte[expectedLength];
            if (expectedLength == 0) return output;
            int n = Decompress(input, output);
            if (n != expectedLength) throw new RdbFormatException("Invalid LZF compressed string.");
            return output;
        }

        #endregion

        #region Private-Methods

        private static int Index(uint h, int hashSize)
        {
            return (int)(unchecked((h >> (3 * 8 - _HashLog)) - h * 5) & (uint)(hashSize - 1));
        }

        #endregion
    }
}
