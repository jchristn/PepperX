namespace PepperX.Core.DataTypes.Rdb
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Redis's intset (<c>intset.c</c>): a sorted array of distinct integers in the narrowest width (2, 4, or 8
    /// bytes) that holds them all, after an 8-byte header (encoding and length, little-endian). The encoding of a
    /// small all-integer set in RDB values. A set built from scratch uses the narrowest width, as Redis does; Redis
    /// keeps a wider width after the member that needed it is removed, which a rebuilt set does not reproduce.
    /// </summary>
    public static class IntsetCodec
    {
        #region Public-Methods

        /// <summary>
        /// Encode distinct integers (in any order) as an intset.
        /// </summary>
        /// <param name="values">Values.</param>
        /// <returns>Intset bytes.</returns>
        /// <exception cref="ArgumentException">Duplicate values.</exception>
        public static byte[] Encode(IEnumerable<long> values)
        {
            if (values == null) throw new ArgumentNullException(nameof(values));
            List<long> sorted = new List<long>(values);
            sorted.Sort();
            int width = 2;
            for (int i = 0; i < sorted.Count; i++)
            {
                if (i > 0 && sorted[i] == sorted[i - 1]) throw new ArgumentException("An intset cannot hold duplicates.", nameof(values));
                int w = WidthOf(sorted[i]);
                if (w > width) width = w;
            }
            byte[] blob = new byte[8 + sorted.Count * width];
            WriteUInt32(blob, 0, (uint)width);
            WriteUInt32(blob, 4, (uint)sorted.Count);
            for (int i = 0; i < sorted.Count; i++)
            {
                ulong u = unchecked((ulong)sorted[i]);
                int at = 8 + i * width;
                for (int b = 0; b < width; b++) blob[at + b] = (byte)(u >> (8 * b));
            }
            return blob;
        }

        /// <summary>
        /// Decode and validate an intset (known encoding, exact size, strictly ascending values).
        /// </summary>
        /// <param name="blob">Intset bytes.</param>
        /// <returns>Values, ascending.</returns>
        /// <exception cref="RdbFormatException">Malformed intset.</exception>
        public static List<long> Decode(ReadOnlySpan<byte> blob)
        {
            if (blob.Length < 8) throw new RdbFormatException("Intset too short.");
            uint width = ReadUInt32(blob, 0);
            uint count = ReadUInt32(blob, 4);
            if (width != 2 && width != 4 && width != 8) throw new RdbFormatException("Invalid intset encoding.");
            if ((ulong)blob.Length != 8 + (ulong)count * width) throw new RdbFormatException("Intset size mismatch.");
            // The numbers, and the members that they become.
            CommandBudget.Hold(count * 80L);
            List<long> values = new List<long>((int)count);
            for (int i = 0; i < count; i++)
            {
                int at = 8 + i * (int)width;
                long v;
                if (width == 2) v = (short)(blob[at] | (blob[at + 1] << 8));
                else if (width == 4) v = (int)ReadUInt32(blob, at);
                else
                {
                    ulong u = 0;
                    for (int b = 0; b < 8; b++) u |= (ulong)blob[at + b] << (8 * b);
                    v = unchecked((long)u);
                }
                if (values.Count > 0 && v <= values[values.Count - 1]) throw new RdbFormatException("Intset is not sorted or has duplicates.");
                values.Add(v);
            }
            return values;
        }

        #endregion

        #region Private-Methods

        private static int WidthOf(long v)
        {
            if (v < Int32.MinValue || v > Int32.MaxValue) return 8;
            if (v < Int16.MinValue || v > Int16.MaxValue) return 4;
            return 2;
        }

        private static void WriteUInt32(byte[] b, int at, uint v)
        {
            b[at] = (byte)v;
            b[at + 1] = (byte)(v >> 8);
            b[at + 2] = (byte)(v >> 16);
            b[at + 3] = (byte)(v >> 24);
        }

        private static uint ReadUInt32(ReadOnlySpan<byte> b, int at)
        {
            return (uint)(b[at] | (b[at + 1] << 8) | (b[at + 2] << 16) | (b[at + 3] << 24));
        }

        #endregion
    }
}
