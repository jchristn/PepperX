namespace PepperX.StorageNode.Core.Clients
{
    using System;
    using System.IO;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Format;

    /// <summary>
    /// The chunks of a framed answer as one stream. Every chunk is checked again, since it has crossed the network. Not thread-safe.
    /// </summary>
    internal sealed class FramedBodyStream : Stream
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

        private readonly HttpResponseMessage _Response;
        private readonly ShardFrameReader _Reader;
        private readonly string _Name;
        private ReadOnlyMemory<byte> _Current = ReadOnlyMemory<byte>.Empty;
        private bool _IsEnded = false;
        private bool _IsDisposed = false;

        internal FramedBodyStream(HttpResponseMessage response, ShardFrameReader reader, string name)
        {
            _Response = response;
            _Reader = reader;
            _Name = name;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_IsDisposed, this);
            if (buffer.Length == 0) return 0;
            while (_Current.Length == 0)
            {
                if (_IsEnded) return 0;
                await HttpStorageNodeClient.ReadFrameAsync(_Reader, cancellationToken).ConfigureAwait(false);
                if (_Reader.Type == ShardFrameTypeEnum.End)
                {
                    _IsEnded = true;
                    return 0;
                }
                if (_Reader.Type != ShardFrameTypeEnum.Data) throw _Reader.Invalid("it is of type " + _Reader.Type + " instead of Data");
                if (Crc32C.Compute(_Reader.Content.Span) != _Reader.Crc) throw new StorageNodeException(StorageNodeErrorEnum.ChecksumMismatch, "A chunk of shard " + _Name + " was damaged on the way.");
                _Current = _Reader.Content;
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
            return ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();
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

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_IsDisposed)
            {
                _IsDisposed = true;
                _Current = ReadOnlyMemory<byte>.Empty;
                _Reader.Dispose();
                // Closes the connection when the answer was not read to its end.
                _Response.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
