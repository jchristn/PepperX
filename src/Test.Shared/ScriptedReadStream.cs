namespace Test.Shared
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A non-seekable source stream of deterministic bytes that records how it is read and can fail or run a
    /// callback part way through. Used to test how a driver consumes a body.
    /// </summary>
    public sealed class ScriptedReadStream : Stream
    {
        #region Public-Members

        /// <inheritdoc />
        public override bool CanRead => true;

        /// <inheritdoc />
        public override bool CanSeek => false;

        /// <inheritdoc />
        public override bool CanWrite => false;

        /// <inheritdoc />
        public override long Length => throw new NotSupportedException();

        /// <inheritdoc />
        public override long Position
        {
            get { return _Position; }
            set { throw new NotSupportedException(); }
        }

        /// <summary>
        /// Total bytes handed out.
        /// </summary>
        public long TotalRead
        {
            get { return _Position; }
        }

        /// <summary>
        /// Largest buffer a caller passed to a read.
        /// </summary>
        public int MaxRequested
        {
            get { return _MaxRequested; }
        }

        /// <summary>
        /// Bytes after which reads throw <see cref="IOException"/>; negative for never.
        /// </summary>
        public long FailAfterBytes { get; set; } = -1;

        /// <summary>
        /// Callback run before each read with the number of reads so far.
        /// </summary>
        public Action<int>? BeforeRead { get; set; } = null;

        #endregion

        #region Private-Members

        private readonly long _Length;
        private long _Position = 0;
        private int _MaxRequested = 0;
        private int _Reads = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a stream of a given length.
        /// </summary>
        /// <param name="length">Bytes the stream yields.</param>
        public ScriptedReadStream(long length)
        {
            _Length = length;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The byte at a position of the stream's content.
        /// </summary>
        /// <param name="position">Position.</param>
        /// <returns>Byte.</returns>
        public static byte ByteAt(long position)
        {
            return (byte)((position * 31 + 7) % 251);
        }

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count)
        {
            return Read(buffer.AsSpan(offset, count));
        }

        /// <inheritdoc />
        public override int Read(Span<byte> buffer)
        {
            BeforeRead?.Invoke(_Reads);
            _Reads++;
            if (buffer.Length > _MaxRequested) _MaxRequested = buffer.Length;
            if (FailAfterBytes >= 0 && _Position >= FailAfterBytes) throw new IOException("Scripted failure.");

            long remaining = _Length - _Position;
            int take = (int)Math.Min(buffer.Length, remaining);
            for (int i = 0; i < take; i++) buffer[i] = ByteAt(_Position + i);
            _Position += take;
            return take;
        }

        /// <inheritdoc />
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            return new ValueTask<int>(Read(buffer.Span));
        }

        /// <inheritdoc />
        public override void Flush()
        {
        }

        /// <inheritdoc />
        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }

        #endregion
    }
}
