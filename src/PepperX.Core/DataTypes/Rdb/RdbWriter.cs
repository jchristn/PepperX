namespace PepperX.Core.DataTypes.Rdb
{
    using System;
    using System.IO;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Writes RDB primitives exactly as Redis's save side does (<c>rdbSaveLen</c>, <c>rdbSaveRawString</c> with its
    /// integer and LZF forms, <c>rdbSaveMillisecondTime</c>, <c>rdbSaveBinaryDoubleValue</c>).
    /// </summary>
    internal sealed class RdbWriter
    {
        #region Public-Members

        /// <summary>
        /// Whether strings longer than 20 bytes are LZF-compressed when that saves space (<c>rdbcompression</c>).
        /// </summary>
        public bool Compression { get; set; } = true;

        /// <summary>
        /// Bytes written.
        /// </summary>
        public long Length
        {
            get
            {
                return _Buffer.Length;
            }
        }

        #endregion

        #region Private-Members

        // In a buffer that doubles when it is full, and in the payload.
        private const int _CopiesOfText = 3;

        private readonly MemoryStream _Buffer = new MemoryStream();

        #endregion

        #region Public-Methods

        /// <summary>
        /// One byte.
        /// </summary>
        /// <param name="b">Byte.</param>
        public void WriteByte(byte b)
        {
            _Buffer.WriteByte(b);
        }

        /// <summary>
        /// Raw bytes.
        /// </summary>
        /// <param name="b">Bytes.</param>
        public void WriteRaw(ReadOnlySpan<byte> b)
        {
            _Buffer.Write(b);
        }

        /// <summary>
        /// A length (<c>rdbSaveLen</c>).
        /// </summary>
        /// <param name="len">Length.</param>
        public void WriteLength(ulong len)
        {
            if (len < (1 << 6))
            {
                _Buffer.WriteByte((byte)len);
            }
            else if (len < (1 << 14))
            {
                _Buffer.WriteByte((byte)(((len >> 8) & 0xFF) | 0x40));
                _Buffer.WriteByte((byte)(len & 0xFF));
            }
            else if (len <= UInt32.MaxValue)
            {
                _Buffer.WriteByte(0x80);
                _Buffer.WriteByte((byte)(len >> 24));
                _Buffer.WriteByte((byte)(len >> 16));
                _Buffer.WriteByte((byte)(len >> 8));
                _Buffer.WriteByte((byte)len);
            }
            else
            {
                _Buffer.WriteByte(0x81);
                for (int i = 7; i >= 0; i--) _Buffer.WriteByte((byte)(len >> (8 * i)));
            }
        }

        /// <summary>
        /// A signed value written as a length, as Redis writes <c>long long</c> fields with <c>rdbSaveLen</c>
        /// (two's complement).
        /// </summary>
        /// <param name="value">Value.</param>
        public void WriteLength(long value)
        {
            WriteLength(unchecked((ulong)value));
        }

        /// <summary>
        /// A string (<c>rdbSaveRawString</c>): the 8-, 16-, or 32-bit integer form for short decimal integers, LZF for
        /// compressible strings longer than 20 bytes, otherwise verbatim.
        /// </summary>
        /// <param name="s">Bytes.</param>
        public void WriteString(ReadOnlySpan<byte> s)
        {
            if (s.Length <= 11)
            {
                long v;
                if (RedisString2ll(s, out v) && TryWriteEncodedInteger(v)) return;
            }
            if (Compression && s.Length > 20)
            {
                CommandBudget.Hold(2L * s.Length);
                CommandBudget.Work(2L * s.Length);
                byte[]? c = LzfCodec.CompressForRdb(s);
                CommandBudget.Release(2L * s.Length);
                if (c != null)
                {
                    CommandBudget.Hold(_CopiesOfText * (long)c.Length);
                    _Buffer.WriteByte(0xC3);
                    WriteLength((ulong)c.Length);
                    WriteLength((ulong)s.Length);
                    _Buffer.Write(c, 0, c.Length);
                    return;
                }
            }
            CommandBudget.Hold(_CopiesOfText * (long)s.Length);
            WriteLength((ulong)s.Length);
            _Buffer.Write(s);
        }

        /// <summary>
        /// An 8-byte little-endian signed integer (<c>rdbSaveMillisecondTime</c>).
        /// </summary>
        /// <param name="value">Value.</param>
        public void WriteInt64(long value)
        {
            ulong u = unchecked((ulong)value);
            for (int i = 0; i < 8; i++) _Buffer.WriteByte((byte)(u >> (8 * i)));
        }

        /// <summary>
        /// An 8-byte little-endian IEEE double.
        /// </summary>
        /// <param name="value">Value.</param>
        public void WriteBinaryDouble(double value)
        {
            WriteInt64(BitConverter.DoubleToInt64Bits(value));
        }

        /// <summary>
        /// A 4-byte little-endian IEEE float.
        /// </summary>
        /// <param name="value">Value.</param>
        public void WriteBinaryFloat(float value)
        {
            int bits = BitConverter.SingleToInt32Bits(value);
            for (int i = 0; i < 4; i++) _Buffer.WriteByte((byte)(bits >> (8 * i)));
        }

        /// <summary>
        /// A 16-byte big-endian stream id.
        /// </summary>
        /// <param name="id">Id.</param>
        public void WriteRawStreamId(StreamId id)
        {
            _Buffer.Write(EncodeStreamId(id));
        }

        /// <summary>
        /// Encode a stream id as 16 big-endian bytes (<c>streamEncodeID</c>).
        /// </summary>
        /// <param name="id">Id.</param>
        /// <returns>Bytes.</returns>
        public static byte[] EncodeStreamId(StreamId id)
        {
            byte[] b = new byte[16];
            for (int i = 0; i < 8; i++)
            {
                b[i] = (byte)(id.Ms >> (8 * (7 - i)));
                b[8 + i] = (byte)(id.Seq >> (8 * (7 - i)));
            }
            return b;
        }

        /// <summary>
        /// The bytes written.
        /// </summary>
        /// <returns>Bytes.</returns>
        public byte[] ToArray()
        {
            return _Buffer.ToArray();
        }

        /// <summary>
        /// Redis <c>string2ll</c>: a strict decimal 64-bit integer (no leading zeros, no plus sign, no spaces).
        /// </summary>
        /// <param name="s">Bytes.</param>
        /// <param name="value">Value.</param>
        /// <returns>True when an integer.</returns>
        public static bool RedisString2ll(ReadOnlySpan<byte> s, out long value)
        {
            return ListpackCodec.TryParseInteger(s, out value);
        }

        #endregion

        #region Private-Methods

        private bool TryWriteEncodedInteger(long value)
        {
            if (value >= -(1 << 7) && value <= (1 << 7) - 1)
            {
                _Buffer.WriteByte(0xC0);
                _Buffer.WriteByte((byte)(value & 0xFF));
                return true;
            }
            if (value >= -(1 << 15) && value <= (1 << 15) - 1)
            {
                _Buffer.WriteByte(0xC1);
                _Buffer.WriteByte((byte)(value & 0xFF));
                _Buffer.WriteByte((byte)((value >> 8) & 0xFF));
                return true;
            }
            if (value >= -(1L << 31) && value <= (1L << 31) - 1)
            {
                _Buffer.WriteByte(0xC2);
                _Buffer.WriteByte((byte)(value & 0xFF));
                _Buffer.WriteByte((byte)((value >> 8) & 0xFF));
                _Buffer.WriteByte((byte)((value >> 16) & 0xFF));
                _Buffer.WriteByte((byte)((value >> 24) & 0xFF));
                return true;
            }
            return false;
        }

        #endregion
    }
}
