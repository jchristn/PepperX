namespace PepperX.Core.DataTypes.Rdb
{
    using System;

    /// <summary>
    /// CRC-64 with the Jones polynomial (<c>0xad93d23594c935a9</c>), reflected, initial value 0 and no final XOR: the
    /// checksum Redis appends to every <c>DUMP</c> payload and RDB file (<c>crc64.c</c>). The check value of
    /// <c>"123456789"</c> is <c>0xe9c6d914c4b8d9ca</c>. The 8-byte footer of a payload stores it little-endian.
    /// </summary>
    public static class Crc64
    {
        #region Private-Members

        private static readonly ulong _ReflectedPolynomial = 0x95ac9329ac4bc9b5UL;
        private static readonly ulong[] _Table = BuildTable();

        #endregion

        #region Public-Methods

        /// <summary>
        /// Compute or continue a checksum.
        /// </summary>
        /// <param name="data">Bytes.</param>
        /// <param name="crc">Running checksum (0 to start).</param>
        /// <returns>Checksum.</returns>
        public static ulong Compute(ReadOnlySpan<byte> data, ulong crc = 0)
        {
            ulong c = crc;
            for (int i = 0; i < data.Length; i++)
            {
                c = _Table[(byte)(c ^ data[i])] ^ (c >> 8);
            }
            return c;
        }

        #endregion

        #region Private-Methods

        private static ulong[] BuildTable()
        {
            ulong[] table = new ulong[256];
            for (int i = 0; i < 256; i++)
            {
                ulong c = (ulong)i;
                for (int k = 0; k < 8; k++)
                {
                    c = (c & 1) != 0 ? (c >> 1) ^ _ReflectedPolynomial : c >> 1;
                }
                table[i] = c;
            }
            return table;
        }

        #endregion
    }
}
