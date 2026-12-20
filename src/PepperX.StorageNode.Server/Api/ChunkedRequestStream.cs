namespace PepperX.StorageNode.Server.Api
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using WatsonWebserver.Core;

    /// <summary>
    /// The body of a request with chunked transfer encoding as a stream, so that a large shard is never held in memory. Not thread-safe.
    /// </summary>
    internal sealed class ChunkedRequestStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        private readonly HttpRequestBase _Request;
        private ReadOnlyMemory<byte> _Current = ReadOnlyMemory<byte>.Empty;
        private bool _IsEnded = false;

        internal ChunkedRequestStream(HttpRequestBase request)
        {
            _Request = request;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.Length == 0) return 0;
            while (_Current.Length == 0)
            {
                if (_IsEnded) return 0;
                Chunk chunk = await _Request.ReadChunk(cancellationToken).ConfigureAwait(false);
                if (chunk.Data != null && chunk.Length > 0) _Current = chunk.Data.AsMemory(0, chunk.Length);
                _IsEnded = chunk.IsFinal;
            }
            int count = Math.Min(buffer.Length, _Current.Length);
            _Current.Slice(0, count).CopyTo(buffer);
            _Current = _Current.Slice(count);
            return count;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }
    }
}
