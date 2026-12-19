namespace PepperX.Core.DataTypes.Rdb
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Decoders for the encodings Redis wrote before listpacks, which <c>RESTORE</c> still accepts: the ziplist
    /// (<c>ziplist.c</c>; list, hash, and sorted set values of RDB versions before 10, and quicklist version 1 nodes)
    /// and the zipmap (<c>zipmap.c</c>; hashes from Redis 2.4 and older). PepperX never writes them.
    /// </summary>
    public static class ZiplistCodec
    {
        #region Private-Members

        // An entry with its array of bytes, and the element that it becomes.
        private const int _EntrySize = 128;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Decode and validate a ziplist.
        /// </summary>
        /// <param name="zl">Ziplist bytes.</param>
        /// <returns>Elements.</returns>
        /// <exception cref="RdbFormatException">Malformed ziplist.</exception>
        public static List<ListpackEntry> Decode(ReadOnlySpan<byte> zl)
        {
            if (zl.Length < 11) throw new RdbFormatException("Ziplist too short.");
            uint total = ReadUInt32(zl, 0);
            if (total != (uint)zl.Length) throw new RdbFormatException("Ziplist total bytes mismatch.");
            uint tail = ReadUInt32(zl, 4);
            int count = zl[8] | (zl[9] << 8);
            if (zl[zl.Length - 1] != 0xFF) throw new RdbFormatException("Ziplist terminator missing.");
            List<ListpackEntry> entries = new List<ListpackEntry>();
            int p = 10;
            int end = zl.Length - 1;
            int prevLen = 0;
            int lastStart = -1;
            while (p < end)
            {
                int start = p;
                int prev;
                if (zl[p] < 254)
                {
                    prev = zl[p];
                    p += 1;
                }
                else if (zl[p] == 254)
                {
                    Need(p + 5, end);
                    prev = (int)ReadUInt32(zl, p + 1);
                    p += 5;
                }
                else
                {
                    throw new RdbFormatException("Invalid ziplist entry.");
                }
                if (prev != prevLen) throw new RdbFormatException("Ziplist previous length mismatch.");
                Need(p + 1, end);
                byte b = zl[p];
                ListpackEntry entry;
                switch (b >> 6)
                {
                    case 0:
                        {
                            int len = b & 0x3F;
                            Need(p + 1 + len, end);
                            entry = new ListpackEntry(zl.Slice(p + 1, len).ToArray());
                            p += 1 + len;
                            break;
                        }
                    case 1:
                        {
                            Need(p + 2, end);
                            int len = ((b & 0x3F) << 8) | zl[p + 1];
                            Need(p + 2 + len, end);
                            entry = new ListpackEntry(zl.Slice(p + 2, len).ToArray());
                            p += 2 + len;
                            break;
                        }
                    case 2:
                        {
                            Need(p + 5, end);
                            long len = ((long)zl[p + 1] << 24) | ((long)zl[p + 2] << 16) | ((long)zl[p + 3] << 8) | zl[p + 4];
                            if (len > end - p - 5) throw new RdbFormatException("Ziplist string exceeds the ziplist.");
                            entry = new ListpackEntry(zl.Slice(p + 5, (int)len).ToArray());
                            p += 5 + (int)len;
                            break;
                        }
                    default:
                        {
                            if (b == 0xC0)
                            {
                                Need(p + 3, end);
                                entry = new ListpackEntry((short)(zl[p + 1] | (zl[p + 2] << 8)));
                                p += 3;
                            }
                            else if (b == 0xD0)
                            {
                                Need(p + 5, end);
                                entry = new ListpackEntry((int)ReadUInt32(zl, p + 1));
                                p += 5;
                            }
                            else if (b == 0xE0)
                            {
                                Need(p + 9, end);
                                ulong u = 0;
                                for (int i = 0; i < 8; i++) u |= (ulong)zl[p + 1 + i] << (8 * i);
                                entry = new ListpackEntry(unchecked((long)u));
                                p += 9;
                            }
                            else if (b == 0xF0)
                            {
                                Need(p + 4, end);
                                int u = zl[p + 1] | (zl[p + 2] << 8) | (zl[p + 3] << 16);
                                entry = new ListpackEntry(u >= 1 << 23 ? u - (1 << 24) : u);
                                p += 4;
                            }
                            else if (b == 0xFE)
                            {
                                Need(p + 2, end);
                                entry = new ListpackEntry((sbyte)zl[p + 1]);
                                p += 2;
                            }
                            else if (b >= 0xF1 && b <= 0xFD)
                            {
                                entry = new ListpackEntry((b & 0x0F) - 1);
                                p += 1;
                            }
                            else
                            {
                                throw new RdbFormatException("Invalid ziplist encoding.");
                            }
                            break;
                        }
                }
                prevLen = p - start;
                lastStart = start;
                CommandBudget.Hold(_EntrySize + (entry.Bytes?.Length ?? 0));
                entries.Add(entry);
            }
            if (p != end) throw new RdbFormatException("Ziplist overruns its terminator.");
            if (count != 65535 && count != entries.Count) throw new RdbFormatException("Ziplist element count mismatch.");
            if (entries.Count > 0 && tail != (uint)lastStart) throw new RdbFormatException("Ziplist tail offset mismatch.");
            return entries;
        }

        /// <summary>
        /// Decode and validate a zipmap (field, value, field, value, ...).
        /// </summary>
        /// <param name="zm">Zipmap bytes.</param>
        /// <returns>Fields and values, alternating.</returns>
        /// <exception cref="RdbFormatException">Malformed zipmap.</exception>
        public static List<byte[]> DecodeZipmap(ReadOnlySpan<byte> zm)
        {
            if (zm.Length < 2) throw new RdbFormatException("Zipmap too short.");
            List<byte[]> items = new List<byte[]>();
            int p = 1;
            while (true)
            {
                if (p >= zm.Length) throw new RdbFormatException("Zipmap terminator missing.");
                if (zm[p] == 0xFF)
                {
                    p++;
                    break;
                }
                int klen = ReadZipmapLength(zm, ref p);
                if (p + klen > zm.Length) throw new RdbFormatException("Zipmap field exceeds the zipmap.");
                CommandBudget.Hold(_EntrySize + klen);
                items.Add(zm.Slice(p, klen).ToArray());
                p += klen;
                int vlen = ReadZipmapLength(zm, ref p);
                if (p >= zm.Length) throw new RdbFormatException("Zipmap value exceeds the zipmap.");
                int free = zm[p++];
                if ((long)p + vlen + free > zm.Length) throw new RdbFormatException("Zipmap value exceeds the zipmap.");
                CommandBudget.Hold(_EntrySize + vlen);
                items.Add(zm.Slice(p, vlen).ToArray());
                p += vlen + free;
            }
            if (p != zm.Length) throw new RdbFormatException("Zipmap has trailing bytes.");
            return items;
        }

        #endregion

        #region Private-Methods

        private static int ReadZipmapLength(ReadOnlySpan<byte> zm, ref int p)
        {
            if (p >= zm.Length) throw new RdbFormatException("Zipmap truncated.");
            int b = zm[p];
            if (b < 254)
            {
                p++;
                return b;
            }
            if (b == 254)
            {
                if (p + 5 > zm.Length) throw new RdbFormatException("Zipmap truncated.");
                uint len = ReadUInt32(zm, p + 1);
                p += 5;
                if (len > Int32.MaxValue) throw new RdbFormatException("Zipmap length too large.");
                return (int)len;
            }
            throw new RdbFormatException("Invalid zipmap length.");
        }

        private static void Need(long position, int end)
        {
            if (position > end) throw new RdbFormatException("Ziplist entry exceeds the ziplist.");
        }

        private static uint ReadUInt32(ReadOnlySpan<byte> b, int at)
        {
            return (uint)(b[at] | (b[at + 1] << 8) | (b[at + 2] << 16) | (b[at + 3] << 24));
        }

        #endregion
    }
}
