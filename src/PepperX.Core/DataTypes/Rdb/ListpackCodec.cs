namespace PepperX.Core.DataTypes.Rdb
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Redis's listpack format (<c>listpack.c</c>): the compact encoding of small hashes, sets, sorted sets, list
    /// quicklist nodes, and stream nodes in RDB values. Encoding matches Redis byte for byte (integer detection,
    /// the 7-, 13-, 16-, 24-, 32-, and 64-bit integer forms, the 6-, 12-, and 32-bit string forms, and back-lengths);
    /// decoding validates the whole structure.
    /// </summary>
    public static class ListpackCodec
    {
        #region Private-Members

        // An entry with its array of bytes, and the element that it becomes.
        private const int _EntrySize = 128;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Redis <c>lpStringToInt64</c>: whether bytes are a strict decimal 64-bit integer (no sign other than a
        /// leading <c>-</c>, no leading zeros, at most 20 characters).
        /// </summary>
        /// <param name="s">Bytes.</param>
        /// <param name="value">Value.</param>
        /// <returns>True when an integer.</returns>
        public static bool TryParseInteger(ReadOnlySpan<byte> s, out long value)
        {
            value = 0;
            int slen = s.Length;
            if (slen == 0 || slen >= 21) return false;
            if (slen == 1 && s[0] == (byte)'0') return true;
            int p = 0;
            bool negative = false;
            if (s[0] == (byte)'-')
            {
                negative = true;
                p++;
                if (p == slen) return false;
            }
            if (s[p] < (byte)'1' || s[p] > (byte)'9') return false;
            ulong v = (ulong)(s[p] - '0');
            p++;
            while (p < slen && s[p] >= (byte)'0' && s[p] <= (byte)'9')
            {
                if (v > UInt64.MaxValue / 10) return false;
                v *= 10;
                ulong d = (ulong)(s[p] - '0');
                if (v > UInt64.MaxValue - d) return false;
                v += d;
                p++;
            }
            if (p < slen) return false;
            if (negative)
            {
                if (v > (ulong)Int64.MaxValue + 1) return false;
                value = unchecked(-(long)v);
            }
            else
            {
                if (v > Int64.MaxValue) return false;
                value = (long)v;
            }
            return true;
        }

        /// <summary>
        /// The encoded form of an integer element, without its back-length (<c>lpEncodeIntegerGetType</c>).
        /// </summary>
        /// <param name="v">Value.</param>
        /// <returns>Bytes.</returns>
        public static byte[] EncodeInteger(long v)
        {
            if (v >= 0 && v <= 127) return new byte[] { (byte)v };
            if (v >= -4096 && v <= 4095)
            {
                long u = v < 0 ? (1L << 13) + v : v;
                return new byte[] { (byte)((u >> 8) | 0xC0), (byte)(u & 0xff) };
            }
            if (v >= -32768 && v <= 32767)
            {
                long u = v < 0 ? (1L << 16) + v : v;
                return new byte[] { 0xF1, (byte)(u & 0xff), (byte)(u >> 8) };
            }
            if (v >= -8388608 && v <= 8388607)
            {
                long u = v < 0 ? (1L << 24) + v : v;
                return new byte[] { 0xF2, (byte)(u & 0xff), (byte)((u >> 8) & 0xff), (byte)(u >> 16) };
            }
            if (v >= -2147483648L && v <= 2147483647L)
            {
                long u = v < 0 ? (1L << 32) + v : v;
                return new byte[] { 0xF3, (byte)(u & 0xff), (byte)((u >> 8) & 0xff), (byte)((u >> 16) & 0xff), (byte)(u >> 24) };
            }
            ulong uv = unchecked((ulong)v);
            byte[] b = new byte[9];
            b[0] = 0xF4;
            for (int i = 0; i < 8; i++) b[i + 1] = (byte)(uv >> (8 * i));
            return b;
        }

        /// <summary>
        /// Write a back-length (<c>lpEncodeBacklen</c>).
        /// </summary>
        /// <param name="l">Encoded length of the element it follows.</param>
        /// <param name="buf">Buffer of at least 5 bytes.</param>
        /// <returns>Bytes written.</returns>
        public static int EncodeBacklen(long l, Span<byte> buf)
        {
            if (l <= 127)
            {
                buf[0] = (byte)l;
                return 1;
            }
            if (l < 16383)
            {
                buf[0] = (byte)(l >> 7);
                buf[1] = (byte)((l & 127) | 128);
                return 2;
            }
            if (l < 2097151)
            {
                buf[0] = (byte)(l >> 14);
                buf[1] = (byte)(((l >> 7) & 127) | 128);
                buf[2] = (byte)((l & 127) | 128);
                return 3;
            }
            if (l < 268435455)
            {
                buf[0] = (byte)(l >> 21);
                buf[1] = (byte)(((l >> 14) & 127) | 128);
                buf[2] = (byte)(((l >> 7) & 127) | 128);
                buf[3] = (byte)((l & 127) | 128);
                return 4;
            }
            buf[0] = (byte)(l >> 28);
            buf[1] = (byte)(((l >> 21) & 127) | 128);
            buf[2] = (byte)(((l >> 14) & 127) | 128);
            buf[3] = (byte)(((l >> 7) & 127) | 128);
            buf[4] = (byte)((l & 127) | 128);
            return 5;
        }

        /// <summary>
        /// Bytes a back-length takes (<c>lpEncodeBacklenBytes</c>).
        /// </summary>
        /// <param name="l">Encoded length.</param>
        /// <returns>1 to 5.</returns>
        public static int BacklenBytes(long l)
        {
            if (l <= 127) return 1;
            if (l < 16383) return 2;
            if (l < 2097151) return 3;
            if (l < 268435455) return 4;
            return 5;
        }

        /// <summary>
        /// Bytes an element takes in a listpack, back-length included.
        /// </summary>
        /// <param name="value">Element (an integer string is sized as an integer).</param>
        /// <returns>Bytes.</returns>
        public static long EntrySize(ReadOnlySpan<byte> value)
        {
            long v;
            if (TryParseInteger(value, out v)) return IntegerEntrySize(v);
            long len = value.Length;
            long enc = len < 64 ? 1 + len : len < 4096 ? 2 + len : 5 + len;
            return enc + BacklenBytes(enc);
        }

        /// <summary>
        /// Bytes an integer element takes in a listpack, back-length included.
        /// </summary>
        /// <param name="v">Value.</param>
        /// <returns>Bytes.</returns>
        public static long IntegerEntrySize(long v)
        {
            long enc = v >= 0 && v <= 127 ? 1 : v >= -4096 && v <= 4095 ? 2 : v >= -32768 && v <= 32767 ? 3 : v >= -8388608 && v <= 8388607 ? 4 : v >= -2147483648L && v <= 2147483647L ? 5 : 9;
            return enc + BacklenBytes(enc);
        }

        /// <summary>
        /// Encode string elements into a listpack.
        /// </summary>
        /// <param name="elements">Elements.</param>
        /// <returns>Listpack bytes.</returns>
        public static byte[] Encode(IEnumerable<byte[]> elements)
        {
            if (elements == null) throw new ArgumentNullException(nameof(elements));
            ListpackBuilder b = new ListpackBuilder();
            foreach (byte[] e in elements) b.AppendString(e);
            return b.ToArray();
        }

        /// <summary>
        /// Decode and validate a listpack: header length and element count, every element's encoding and
        /// back-length, and the terminator.
        /// </summary>
        /// <param name="lp">Listpack bytes.</param>
        /// <param name="allowCompactBacklen">Accept the one-byte-short back-length Redis 8.8 to 8.10 wrote at the
        /// boundary lengths 16383, 2097151, and 268435455 (RDB versions 14 and 15).</param>
        /// <returns>Elements.</returns>
        /// <exception cref="RdbFormatException">Malformed listpack.</exception>
        public static List<ListpackEntry> Decode(ReadOnlySpan<byte> lp, bool allowCompactBacklen = false)
        {
            if (lp.Length < 7) throw new RdbFormatException("Listpack too short.");
            uint total = (uint)(lp[0] | (lp[1] << 8) | (lp[2] << 16) | (lp[3] << 24));
            if (total != (uint)lp.Length) throw new RdbFormatException("Listpack total bytes mismatch.");
            int numele = lp[4] | (lp[5] << 8);
            if (lp[lp.Length - 1] != 0xFF) throw new RdbFormatException("Listpack terminator missing.");
            List<ListpackEntry> entries = new List<ListpackEntry>();
            int p = 6;
            int end = lp.Length - 1;
            Span<byte> expected = stackalloc byte[5];
            while (p < end)
            {
                int start = p;
                byte b = lp[p];
                ListpackEntry entry;
                if ((b & 0x80) == 0)
                {
                    entry = new ListpackEntry(b & 0x7f);
                    p += 1;
                }
                else if ((b & 0xC0) == 0x80)
                {
                    int len = b & 0x3F;
                    Need(lp, p + 1 + len, end);
                    entry = new ListpackEntry(lp.Slice(p + 1, len).ToArray());
                    p += 1 + len;
                }
                else if ((b & 0xE0) == 0xC0)
                {
                    Need(lp, p + 2, end);
                    int u = ((b & 0x1F) << 8) | lp[p + 1];
                    long v = u >= 1 << 12 ? u - (1 << 13) : u;
                    entry = new ListpackEntry(v);
                    p += 2;
                }
                else if ((b & 0xF0) == 0xE0)
                {
                    Need(lp, p + 2, end);
                    int len = ((b & 0x0F) << 8) | lp[p + 1];
                    Need(lp, p + 2 + len, end);
                    entry = new ListpackEntry(lp.Slice(p + 2, len).ToArray());
                    p += 2 + len;
                }
                else if (b == 0xF1)
                {
                    Need(lp, p + 3, end);
                    entry = new ListpackEntry((short)(lp[p + 1] | (lp[p + 2] << 8)));
                    p += 3;
                }
                else if (b == 0xF2)
                {
                    Need(lp, p + 4, end);
                    int u = lp[p + 1] | (lp[p + 2] << 8) | (lp[p + 3] << 16);
                    long v = u >= 1 << 23 ? u - (1 << 24) : u;
                    entry = new ListpackEntry(v);
                    p += 4;
                }
                else if (b == 0xF3)
                {
                    Need(lp, p + 5, end);
                    entry = new ListpackEntry(unchecked((int)((uint)lp[p + 1] | ((uint)lp[p + 2] << 8) | ((uint)lp[p + 3] << 16) | ((uint)lp[p + 4] << 24))));
                    p += 5;
                }
                else if (b == 0xF4)
                {
                    Need(lp, p + 9, end);
                    ulong u = 0;
                    for (int i = 0; i < 8; i++) u |= (ulong)lp[p + 1 + i] << (8 * i);
                    entry = new ListpackEntry(unchecked((long)u));
                    p += 9;
                }
                else if (b == 0xF0)
                {
                    Need(lp, p + 5, end);
                    long len = (long)lp[p + 1] | ((long)lp[p + 2] << 8) | ((long)lp[p + 3] << 16) | ((long)lp[p + 4] << 24);
                    if (len > end - p - 5) throw new RdbFormatException("Listpack string exceeds the listpack.");
                    entry = new ListpackEntry(lp.Slice(p + 5, (int)len).ToArray());
                    p += 5 + (int)len;
                }
                else
                {
                    throw new RdbFormatException("Invalid listpack encoding.");
                }

                long encoded = p - start;
                int backBytes = BacklenBytes(encoded);

                EncodeBacklen(encoded, expected);
                bool matched = p + backBytes <= end && lp.Slice(p, backBytes).SequenceEqual(expected.Slice(0, backBytes));
                if (!matched && allowCompactBacklen && (encoded == 16383 || encoded == 2097151 || encoded == 268435455))
                {
                    int compactBytes = backBytes - 1;
                    bool compact = p + compactBytes <= end && lp[p] == 0x7f;
                    for (int i = 1; compact && i < compactBytes; i++) compact = lp[p + i] == 0xff;
                    if (compact)
                    {
                        backBytes = compactBytes;
                        matched = true;
                    }
                }
                if (!matched) throw new RdbFormatException("Invalid listpack back-length.");
                p += backBytes;
                CommandBudget.Hold(_EntrySize + (entry.Bytes?.Length ?? 0));
                entries.Add(entry);
            }
            if (p != end) throw new RdbFormatException("Listpack overruns its terminator.");
            if (numele != 65535 && numele != entries.Count) throw new RdbFormatException("Listpack element count mismatch.");
            return entries;
        }

        #endregion

        #region Private-Methods

        private static void Need(ReadOnlySpan<byte> lp, long position, int end)
        {
            if (position > end) throw new RdbFormatException("Listpack element exceeds the listpack.");
        }

        #endregion
    }
}
