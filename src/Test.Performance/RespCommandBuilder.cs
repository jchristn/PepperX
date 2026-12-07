namespace Test.Performance
{
    using System;
    using System.Buffers.Text;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// Encodes RESP commands into a reusable buffer without allocating per command, so the load generator's own
    /// allocations stay out of the server's per-operation numbers. Not thread-safe: one per connection.
    /// </summary>
    public sealed class RespCommandBuilder
    {
        #region Public-Members

        /// <summary>Encoded bytes waiting to be sent.</summary>
        public ReadOnlyMemory<byte> Written
        {
            get
            {
                if (_Remaining != 0) throw new InvalidOperationException("The last command declared " + _Remaining + " more arguments than it wrote.");
                return new ReadOnlyMemory<byte>(_Buffer, 0, _Length);
            }
        }

        /// <summary>Number of commands encoded since the last <see cref="Reset"/>.</summary>
        public int Commands { get; private set; } = 0;

        #endregion

        #region Private-Members

        private byte[] _Buffer = new byte[8192];
        private int _Length = 0;
        private int _Remaining = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the builder.
        /// </summary>
        public RespCommandBuilder()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Clear the buffer.
        /// </summary>
        public void Reset()
        {
            _Length = 0;
            _Remaining = 0;
            Commands = 0;
        }

        /// <summary>
        /// Start a command with a number of arguments (the command name included).
        /// </summary>
        /// <param name="argc">Argument count.</param>
        /// <returns>This builder.</returns>
        public RespCommandBuilder Begin(int argc)
        {
            if (_Remaining != 0) throw new InvalidOperationException("The previous command declared " + _Remaining + " more arguments than it wrote.");
            _Remaining = argc;
            Ensure(16);
            _Buffer[_Length++] = (byte)'*';
            WriteLong(argc);
            WriteCrlf();
            Commands++;
            return this;
        }

        /// <summary>
        /// Append an ASCII argument.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>This builder.</returns>
        public RespCommandBuilder Arg(string value)
        {
            int count = Encoding.UTF8.GetByteCount(value);
            BulkHeader(count);
            Ensure(count + 2);
            _Length += Encoding.UTF8.GetBytes(value, 0, value.Length, _Buffer, _Length);
            WriteCrlf();
            return this;
        }

        /// <summary>
        /// Append a binary argument.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>This builder.</returns>
        public RespCommandBuilder Arg(ReadOnlySpan<byte> value)
        {
            BulkHeader(value.Length);
            Ensure(value.Length + 2);
            value.CopyTo(new Span<byte>(_Buffer, _Length, value.Length));
            _Length += value.Length;
            WriteCrlf();
            return this;
        }

        /// <summary>
        /// Append an integer argument.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>This builder.</returns>
        public RespCommandBuilder Arg(long value)
        {
            Span<byte> digits = stackalloc byte[24];
            Utf8Formatter.TryFormat(value, digits, out int written);
            return Arg(digits.Slice(0, written));
        }

        /// <summary>
        /// Append a floating-point argument.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>This builder.</returns>
        public RespCommandBuilder Arg(double value)
        {
            Span<byte> digits = stackalloc byte[40];
            if (!Utf8Formatter.TryFormat(value, digits, out int written, new System.Buffers.StandardFormat('G', 17)))
            {
                return Arg(value.ToString("R", CultureInfo.InvariantCulture));
            }
            return Arg(digits.Slice(0, written));
        }

        /// <summary>
        /// Append a key made of a prefix and a number, without allocating.
        /// </summary>
        /// <param name="prefix">Prefix bytes.</param>
        /// <param name="id">Number appended to the prefix.</param>
        /// <returns>This builder.</returns>
        public RespCommandBuilder Key(byte[] prefix, long id)
        {
            Span<byte> digits = stackalloc byte[24];
            Utf8Formatter.TryFormat(id, digits, out int written);
            BulkHeader(prefix.Length + written);
            Ensure(prefix.Length + written + 2);
            Buffer.BlockCopy(prefix, 0, _Buffer, _Length, prefix.Length);
            _Length += prefix.Length;
            digits.Slice(0, written).CopyTo(new Span<byte>(_Buffer, _Length, written));
            _Length += written;
            WriteCrlf();
            return this;
        }

        /// <summary>
        /// Encode a whole command from string arguments into a new array (setup paths only).
        /// </summary>
        /// <param name="args">Arguments, the command name first.</param>
        /// <returns>Encoded bytes.</returns>
        public static byte[] Encode(params string[] args)
        {
            RespCommandBuilder builder = new RespCommandBuilder();
            builder.Begin(args.Length);
            foreach (string a in args) builder.Arg(a);
            return builder.Written.ToArray();
        }

        #endregion

        #region Private-Methods

        private void BulkHeader(int length)
        {
            if (--_Remaining < 0) throw new InvalidOperationException("A command wrote more arguments than it declared.");
            Ensure(16);
            _Buffer[_Length++] = (byte)'$';
            WriteLong(length);
            WriteCrlf();
        }

        private void WriteLong(long value)
        {
            Ensure(24);
            Utf8Formatter.TryFormat(value, new Span<byte>(_Buffer, _Length, 24), out int written);
            _Length += written;
        }

        private void WriteCrlf()
        {
            Ensure(2);
            _Buffer[_Length++] = (byte)'\r';
            _Buffer[_Length++] = (byte)'\n';
        }

        private void Ensure(int extra)
        {
            if (_Length + extra <= _Buffer.Length) return;
            int size = _Buffer.Length * 2;
            while (size < _Length + extra) size *= 2;
            Array.Resize(ref _Buffer, size);
        }

        #endregion
    }
}
