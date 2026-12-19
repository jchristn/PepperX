namespace PepperX.Core.DataTypes.Rdb
{
    using System;
    using System.Globalization;
    using System.Text;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Reads RDB primitives from a payload body (<c>rdb.c</c> load side): lengths, strings with their integer and
    /// LZF forms, doubles, and millisecond times. Every short read raises <see cref="RdbFormatException"/>.
    /// </summary>
    internal sealed class RdbReader
    {
        #region Public-Members

        /// <summary>
        /// Read position.
        /// </summary>
        public int Position
        {
            get
            {
                return _Position;
            }
        }

        /// <summary>
        /// Bytes left.
        /// </summary>
        public int Remaining
        {
            get
            {
                return _Data.Length - _Position;
            }
        }

        #endregion

        #region Private-Members

        // An array of bytes without its content, and what a collection needs for it.
        private const int _StringSize = 80;

        private readonly byte[] _Data;
        private int _Position = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate over a body (the payload without its 10-byte footer).
        /// </summary>
        /// <param name="data">Bytes.</param>
        public RdbReader(byte[] data)
        {
            _Data = data ?? throw new ArgumentNullException(nameof(data));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// One byte.
        /// </summary>
        /// <returns>Byte.</returns>
        public byte ReadByte()
        {
            if (_Position >= _Data.Length) throw new RdbFormatException("Unexpected end of payload.");
            return _Data[_Position++];
        }

        /// <summary>
        /// Raw bytes.
        /// </summary>
        /// <param name="count">Count.</param>
        /// <returns>Bytes.</returns>
        public byte[] ReadRaw(long count)
        {
            if (count < 0 || count > Remaining) throw new RdbFormatException("Unexpected end of payload.");
            byte[] b = new byte[count];
            Buffer.BlockCopy(_Data, _Position, b, 0, (int)count);
            _Position += (int)count;
            return b;
        }

        /// <summary>
        /// A length (<c>rdbLoadLenByRef</c>); <paramref name="isEncoded"/> reports the special string encodings.
        /// </summary>
        /// <param name="isEncoded">Whether the value is an encoding type rather than a length.</param>
        /// <returns>Length, or encoding type.</returns>
        public ulong ReadLength(out bool isEncoded)
        {
            isEncoded = false;
            byte b = ReadByte();
            int type = (b & 0xC0) >> 6;
            if (type == 3)
            {
                isEncoded = true;
                return (ulong)(b & 0x3F);
            }
            if (type == 0) return (ulong)(b & 0x3F);
            if (type == 1) return (ulong)(((b & 0x3F) << 8) | ReadByte());
            if (b == 0x80)
            {
                byte[] r = ReadRaw(4);
                return ((ulong)r[0] << 24) | ((ulong)r[1] << 16) | ((ulong)r[2] << 8) | r[3];
            }
            if (b == 0x81)
            {
                byte[] r = ReadRaw(8);
                ulong v = 0;
                for (int i = 0; i < 8; i++) v = (v << 8) | r[i];
                return v;
            }
            throw new RdbFormatException("Unknown length encoding.");
        }

        /// <summary>
        /// A plain length; an encoded value is an error.
        /// </summary>
        /// <returns>Length.</returns>
        public ulong ReadLength()
        {
            bool encoded;
            ulong len = ReadLength(out encoded);
            if (encoded) throw new RdbFormatException("Unexpected encoded length.");
            return len;
        }

        /// <summary>
        /// A count of items that must fit in memory (guards against absurd lengths in a corrupt payload).
        /// </summary>
        /// <returns>Count.</returns>
        public int ReadCount()
        {
            ulong len = ReadLength();
            if (len > (ulong)Remaining) throw new RdbFormatException("Count larger than the payload.");
            return (int)len;
        }

        /// <summary>
        /// A string (<c>rdbGenericLoadStringObject</c>): verbatim, an 8-, 16-, or 32-bit integer, or LZF.
        /// </summary>
        /// <returns>Bytes (an integer as its decimal text).</returns>
        public byte[] ReadString()
        {
            return ReadString(Int64.MaxValue, out long _)!;
        }

        /// <summary>
        /// Read a string, unless it is longer than the caller wants. A compressed one is checked before it takes memory.
        /// </summary>
        /// <param name="maxLength">Most bytes.</param>
        /// <param name="length">Length that the payload gives.</param>
        /// <returns>Value, or null when it is longer.</returns>
        internal byte[]? ReadString(long maxLength, out long length)
        {
            bool encoded;
            ulong len = ReadLength(out encoded);
            length = encoded ? 0 : (long)Math.Min(len, Int64.MaxValue);
            if (length > maxLength) return null;
            if (!encoded)
            {
                CommandBudget.Hold(Math.Min(length, Remaining) + _StringSize);
                return ReadRaw((long)Math.Min(len, (ulong)Int32.MaxValue + 1));
            }
            long v;
            switch (len)
            {
                case 0:
                    v = (sbyte)ReadByte();
                    break;
                case 1:
                    {
                        byte[] r = ReadRaw(2);
                        v = (short)(r[0] | (r[1] << 8));
                        break;
                    }
                case 2:
                    {
                        byte[] r = ReadRaw(4);
                        v = (int)(r[0] | (r[1] << 8) | (r[2] << 16) | (r[3] << 24));
                        break;
                    }
                case 3:
                    {
                        ulong clen = ReadLength();
                        ulong ulen = ReadLength();
                        if (clen > (ulong)Remaining) throw new RdbFormatException("LZF block larger than the payload.");
                        if (ulen > Int32.MaxValue) throw new RdbFormatException("LZF string too large.");
                        // Three bytes give at most 264, so a length beyond that is wrong, and no memory is needed to find out.
                        if (ulen > clen * 88) throw new RdbFormatException("Invalid LZF compressed string.");
                        length = (long)ulen;
                        if (length > maxLength) return null;
                        CommandBudget.Hold(length + _StringSize);
                        CommandBudget.Work(length);
                        byte[] c = ReadRaw((long)clen);
                        return LzfCodec.Decompress(c, (int)ulen);
                    }
                default:
                    throw new RdbFormatException("Unknown string encoding.");
            }
            CommandBudget.Hold(_StringSize);
            return Encoding.ASCII.GetBytes(v.ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// An 8-byte little-endian signed integer (<c>rdbLoadMillisecondTime</c>).
        /// </summary>
        /// <returns>Value.</returns>
        public long ReadInt64()
        {
            byte[] r = ReadRaw(8);
            ulong v = 0;
            for (int i = 7; i >= 0; i--) v = (v << 8) | r[i];
            return unchecked((long)v);
        }

        /// <summary>
        /// An 8-byte little-endian IEEE double (<c>rdbLoadBinaryDoubleValue</c>).
        /// </summary>
        /// <returns>Value.</returns>
        public double ReadBinaryDouble()
        {
            return BitConverter.Int64BitsToDouble(ReadInt64());
        }

        /// <summary>
        /// A 4-byte little-endian IEEE float (<c>rdbLoadBinaryFloatValue</c>).
        /// </summary>
        /// <returns>Value.</returns>
        public float ReadBinaryFloat()
        {
            byte[] r = ReadRaw(4);
            return BitConverter.Int32BitsToSingle(r[0] | (r[1] << 8) | (r[2] << 16) | (r[3] << 24));
        }

        /// <summary>
        /// A text double (<c>rdbLoadDoubleValue</c>, sorted sets before RDB 8): a length byte with 253, 254, and 255
        /// meaning NaN, +inf, and -inf, then the <c>%lg</c> text.
        /// </summary>
        /// <returns>Value.</returns>
        public double ReadTextDouble()
        {
            byte len = ReadByte();
            if (len == 255) return Double.NegativeInfinity;
            if (len == 254) return Double.PositiveInfinity;
            if (len == 253) return Double.NaN;
            byte[] text = ReadRaw(len);
            int consumed;
            bool erange;
            double v = RedisDouble.Strtod(text, out consumed, out erange);
            if (consumed == 0) throw new RdbFormatException("Invalid double text.");
            return v;
        }

        /// <summary>
        /// A 16-byte big-endian stream id (as in the radix tree keys and PELs).
        /// </summary>
        /// <returns>Id.</returns>
        public StreamId ReadRawStreamId()
        {
            byte[] r = ReadRaw(16);
            return DecodeStreamId(r, 0);
        }

        /// <summary>
        /// Decode a 16-byte big-endian stream id.
        /// </summary>
        /// <param name="b">Bytes.</param>
        /// <param name="at">Offset.</param>
        /// <returns>Id.</returns>
        public static StreamId DecodeStreamId(byte[] b, int at)
        {
            ulong ms = 0;
            ulong seq = 0;
            for (int i = 0; i < 8; i++) ms = (ms << 8) | b[at + i];
            for (int i = 8; i < 16; i++) seq = (seq << 8) | b[at + i];
            return new StreamId(ms, seq);
        }

        #endregion
    }
}
