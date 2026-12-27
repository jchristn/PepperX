namespace PepperX.Server.Api.Rest
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using WatsonWebserver.Core;

    /// <summary>
    /// Writes a response body whose length nobody knows yet, in chunks. The body ends only when <see cref="EndAsync"/> says so: a
    /// caller that fails before it must break the connection, so the client sees a body that was cut short.
    /// </summary>
    internal sealed class ChunkedResponseStream : Stream
    {
        #region Public-Members

        /// <inheritdoc />
        public override bool CanRead => false;

        /// <inheritdoc />
        public override bool CanSeek => false;

        /// <inheritdoc />
        public override bool CanWrite => true;

        /// <inheritdoc />
        public override long Length => throw new NotSupportedException();

        /// <inheritdoc />
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        #endregion

        #region Private-Members

        private const int _ChunkBytes = 64 * 1024;
        private readonly HttpResponseBase _Response;
        private readonly byte[] _Buffer = new byte[_ChunkBytes];
        private int _Filled = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate, and make the response a chunked one.
        /// </summary>
        /// <param name="response">Response.</param>
        internal ChunkedResponseStream(HttpResponseBase response)
        {
            _Response = response ?? throw new ArgumentNullException(nameof(response));
            _Response.ChunkedTransfer = true;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Send what is left and end the body.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="IOException">The client is gone.</exception>
        public async Task EndAsync(CancellationToken token)
        {
            if (!await _Response.SendChunk(_Buffer.AsSpan(0, _Filled).ToArray(), true, token).ConfigureAwait(false)) throw Gone();
        }

        /// <inheritdoc />
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            while (buffer.Length > 0)
            {
                int part = Math.Min(buffer.Length, _ChunkBytes - _Filled);
                buffer.Slice(0, part).CopyTo(_Buffer.AsMemory(_Filled));
                buffer = buffer.Slice(part);
                _Filled += part;
                if (_Filled < _ChunkBytes) return;
                // The server may still hold the bytes of a chunk when the call returns, so each has its own.
                byte[] chunk = _Buffer.AsSpan(0, _Filled).ToArray();
                _Filled = 0;
                if (!await _Response.SendChunk(chunk, false, cancellationToken).ConfigureAwait(false)) throw Gone();
            }
        }

        /// <inheritdoc />
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        /// <inheritdoc />
        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException("The response is written asynchronously.");
        }

        /// <inheritdoc />
        public override void Flush()
        {
        }

        /// <inheritdoc />
        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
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

        #endregion

        #region Private-Methods

        private static IOException Gone()
        {
            return new IOException("The client closed the connection.");
        }

        #endregion
    }
}
