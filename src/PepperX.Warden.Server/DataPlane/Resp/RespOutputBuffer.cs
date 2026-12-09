namespace PepperX.Warden.Server.DataPlane.Resp
{
    using System;
    using System.Buffers.Text;
    using System.Text;

    /// <summary>
    /// A growable byte buffer that RESP frames are written into before one socket write, reused for the life of a
    /// connection so the common path allocates nothing. Not thread-safe: the owner serializes access.
    /// </summary>
    public sealed class RespOutputBuffer
    {
        /// <summary>
        /// Bytes written and not yet taken.
        /// </summary>
        public int Count
        {
            get
            {
                return _Count;
            }
        }

        /// <summary>
        /// The bytes written so far. Valid until the next write or <see cref="Reset"/>.
        /// </summary>
        public ReadOnlyMemory<byte> Memory
        {
            get
            {
                return new ReadOnlyMemory<byte>(_Buffer, 0, _Count);
            }
        }

        private const int _InitialBytes = 4096;
        private const int _RetainBytes = 1024 * 1024;
        private static readonly byte[] _Crlf = new byte[] { 13, 10 };
        private byte[] _Buffer = new byte[_InitialBytes];
        private int _Count = 0;

        /// <summary>
        /// Forget the written bytes. A buffer that grew past 1 MiB is shrunk back so one large reply does not pin memory.
        /// </summary>
        public void Reset()
        {
            _Count = 0;
            if (_Buffer.Length > _RetainBytes) _Buffer = new byte[_InitialBytes];
        }

        /// <summary>
        /// Append raw bytes.
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        public void Append(ReadOnlySpan<byte> bytes)
        {
            Ensure(bytes.Length);
            bytes.CopyTo(new Span<byte>(_Buffer, _Count, bytes.Length));
            _Count += bytes.Length;
        }

        /// <summary>
        /// Append ASCII or UTF-8 text without framing.
        /// </summary>
        /// <param name="text">Text.</param>
        public void AppendText(string text)
        {
            int max = Encoding.UTF8.GetMaxByteCount(text.Length);
            Ensure(max);
            _Count += Encoding.UTF8.GetBytes(text, 0, text.Length, _Buffer, _Count);
        }

        /// <summary>
        /// Append a frame header: the type byte, a decimal number, and CRLF (for example <c>*3\r\n</c>).
        /// </summary>
        /// <param name="type">Type byte.</param>
        /// <param name="value">Number.</param>
        public void AppendHeader(byte type, long value)
        {
            Ensure(24);
            _Buffer[_Count++] = type;
            int written;
            Utf8Formatter.TryFormat(value, new Span<byte>(_Buffer, _Count, 21), out written);
            _Count += written;
            _Buffer[_Count++] = 13;
            _Buffer[_Count++] = 10;
        }

        /// <summary>
        /// Append a bulk string frame.
        /// </summary>
        /// <param name="bytes">Payload.</param>
        public void AppendBulk(ReadOnlySpan<byte> bytes)
        {
            AppendHeader((byte)'$', bytes.Length);
            Append(bytes);
            Append(_Crlf);
        }

        /// <summary>
        /// Append a bulk string frame from text (UTF-8).
        /// </summary>
        /// <param name="text">Text.</param>
        public void AppendBulk(string text)
        {
            AppendBulk(Encoding.UTF8.GetBytes(text));
        }

        /// <summary>
        /// Append a bulk string frame made of a prefix and a payload, without joining them first.
        /// </summary>
        /// <param name="prefix">Prefix.</param>
        /// <param name="bytes">Payload.</param>
        public void AppendBulk(ReadOnlySpan<byte> prefix, ReadOnlySpan<byte> bytes)
        {
            AppendHeader((byte)'$', prefix.Length + bytes.Length);
            Append(prefix);
            Append(bytes);
            Append(_Crlf);
        }

        /// <summary>
        /// Append a simple line frame (simple string or error): the type byte, the text with any CR or LF replaced by
        /// a space, and CRLF.
        /// </summary>
        /// <param name="type">Type byte (<c>+</c> or <c>-</c>).</param>
        /// <param name="text">Text.</param>
        public void AppendLine(byte type, string text)
        {
            Ensure(1);
            _Buffer[_Count++] = type;
            int start = _Count;
            AppendText(text);
            for (int i = start; i < _Count; i++)
            {
                if (_Buffer[i] == 13 || _Buffer[i] == 10) _Buffer[i] = 32;
            }

            Append(_Crlf);
        }

        /// <summary>
        /// Append CRLF.
        /// </summary>
        public void AppendCrlf()
        {
            Append(_Crlf);
        }

        private void Ensure(int more)
        {
            long needed = (long)_Count + more;
            if (needed <= _Buffer.Length) return;
            long size = Math.Max(needed, (long)_Buffer.Length * 2);
            if (size > Array.MaxLength) size = Math.Max(needed, Array.MaxLength);
            byte[] grown = new byte[size];
            Buffer.BlockCopy(_Buffer, 0, grown, 0, _Count);
            _Buffer = grown;
        }
    }
}
