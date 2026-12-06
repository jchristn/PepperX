namespace PepperX.Core.DataTypes.Rdb
{
    using System;
    using System.IO;

    /// <summary>
    /// Builds a listpack element by element, exactly as Redis's <c>lpAppend</c> and <c>lpAppendInteger</c> lay it
    /// out: a 6-byte header (total bytes, element count), the elements with their back-lengths, and the
    /// <c>0xFF</c> terminator. A string that is a strict decimal 64-bit integer is stored as an integer, as Redis
    /// stores it.
    /// </summary>
    public sealed class ListpackBuilder
    {
        #region Public-Members

        /// <summary>
        /// Elements appended.
        /// </summary>
        public int Count
        {
            get
            {
                return _Count;
            }
        }

        /// <summary>
        /// Total bytes the listpack has now (Redis <c>lpBytes</c>): header, elements, and terminator.
        /// </summary>
        public long ByteCount
        {
            get
            {
                return 6 + _Body.Length + 1;
            }
        }

        #endregion

        #region Private-Members

        private readonly MemoryStream _Body = new MemoryStream();
        private int _Count = 0;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Append a string element (stored as an integer when it is one).
        /// </summary>
        /// <param name="value">Bytes.</param>
        public void AppendString(ReadOnlySpan<byte> value)
        {
            long v;
            if (ListpackCodec.TryParseInteger(value, out v))
            {
                AppendInteger(v);
                return;
            }
            int len = value.Length;
            int header;
            if (len < 64)
            {
                _Body.WriteByte((byte)(len | 0x80));
                header = 1;
            }
            else if (len < 4096)
            {
                _Body.WriteByte((byte)((len >> 8) | 0xE0));
                _Body.WriteByte((byte)(len & 0xff));
                header = 2;
            }
            else
            {
                _Body.WriteByte(0xF0);
                _Body.WriteByte((byte)(len & 0xff));
                _Body.WriteByte((byte)((len >> 8) & 0xff));
                _Body.WriteByte((byte)((len >> 16) & 0xff));
                _Body.WriteByte((byte)((len >> 24) & 0xff));
                header = 5;
            }
            _Body.Write(value);
            WriteBacklen(header + (long)len);
            _Count++;
        }

        /// <summary>
        /// Append an integer element.
        /// </summary>
        /// <param name="value">Value.</param>
        public void AppendInteger(long value)
        {
            byte[] enc = ListpackCodec.EncodeInteger(value);
            _Body.Write(enc, 0, enc.Length);
            WriteBacklen(enc.Length);
            _Count++;
        }

        /// <summary>
        /// The listpack bytes.
        /// </summary>
        /// <returns>Bytes.</returns>
        public byte[] ToArray()
        {
            long total = ByteCount;
            if (total > UInt32.MaxValue) throw new InvalidOperationException("A listpack cannot exceed 4 GiB.");
            byte[] lp = new byte[total];
            uint t = (uint)total;
            lp[0] = (byte)t;
            lp[1] = (byte)(t >> 8);
            lp[2] = (byte)(t >> 16);
            lp[3] = (byte)(t >> 24);
            int n = _Count < 65535 ? _Count : 65535;
            lp[4] = (byte)n;
            lp[5] = (byte)(n >> 8);
            _Body.GetBuffer().AsSpan(0, (int)_Body.Length).CopyTo(lp.AsSpan(6));
            lp[lp.Length - 1] = 0xFF;
            return lp;
        }

        #endregion

        #region Private-Methods

        private void WriteBacklen(long l)
        {
            Span<byte> buf = stackalloc byte[5];
            int n = ListpackCodec.EncodeBacklen(l, buf);
            _Body.Write(buf.Slice(0, n));
        }

        #endregion
    }
}
