namespace PepperX.Server.Api.S3
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A read-through view of a request's connection stream that ignores disposal (S05). For a request sent with HTTP
    /// <c>Transfer-Encoding: chunked</c>, Watson 8 sets <c>Request.Data</c> to the connection stream itself. S3Server
    /// (through 8.1.5) disposes <c>Request.Data</c> when its <c>S3Context</c> is disposed, which happens before it sends the error
    /// response of a callback that threw: the connection closed and the client got no answer at all. The S3 listener
    /// puts this stream in front of the connection stream before any callback runs, so the connection outlives the
    /// context and the error reaches the client. Reads, including Watson's own <c>ReadChunk</c>, pass straight through.
    /// </summary>
    public sealed class ConnectionBodyStream : Stream
    {
        #region Public-Members

        /// <summary>
        /// The connection stream this view reads from.
        /// </summary>
        public Stream Inner { get; }

        /// <summary>True while the connection stream can be read.</summary>
        public override bool CanRead => Inner.CanRead;

        /// <summary>Always false.</summary>
        public override bool CanSeek => false;

        /// <summary>Always false.</summary>
        public override bool CanWrite => false;

        /// <summary>Not supported.</summary>
        public override long Length => throw new NotSupportedException();

        /// <summary>Not supported.</summary>
        public override long Position
        {
            get { throw new NotSupportedException(); }
            set { throw new NotSupportedException(); }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the view.
        /// </summary>
        /// <param name="inner">The connection stream. It is never disposed by this view.</param>
        /// <exception cref="ArgumentNullException"><paramref name="inner"/> is null.</exception>
        public ConnectionBodyStream(Stream inner)
        {
            Inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read from the connection stream.
        /// </summary>
        /// <param name="buffer">Destination buffer.</param>
        /// <param name="offset">Offset into the buffer.</param>
        /// <param name="count">Maximum bytes to read.</param>
        /// <returns>Bytes read.</returns>
        public override int Read(byte[] buffer, int offset, int count) => Inner.Read(buffer, offset, count);

        /// <summary>
        /// Asynchronously read from the connection stream.
        /// </summary>
        /// <param name="buffer">Destination buffer.</param>
        /// <param name="offset">Offset into the buffer.</param>
        /// <param name="count">Maximum bytes to read.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Bytes read.</returns>
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => Inner.ReadAsync(buffer, offset, count, cancellationToken);

        /// <summary>
        /// Asynchronously read from the connection stream.
        /// </summary>
        /// <param name="buffer">Destination memory.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Bytes read.</returns>
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => Inner.ReadAsync(buffer, cancellationToken);

        /// <summary>Does nothing.</summary>
        public override void Flush()
        {
        }

        /// <summary>Not supported.</summary>
        /// <param name="offset">Ignored.</param>
        /// <param name="origin">Ignored.</param>
        /// <returns>Never returns.</returns>
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        /// <summary>Not supported.</summary>
        /// <param name="value">Ignored.</param>
        public override void SetLength(long value) => throw new NotSupportedException();

        /// <summary>Not supported.</summary>
        /// <param name="buffer">Ignored.</param>
        /// <param name="offset">Ignored.</param>
        /// <param name="count">Ignored.</param>
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Leaves the connection stream open: the webserver owns it.
        /// </summary>
        /// <param name="disposing">Ignored.</param>
        protected override void Dispose(bool disposing)
        {
        }

        #endregion
    }
}
