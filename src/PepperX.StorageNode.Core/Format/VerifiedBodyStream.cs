namespace PepperX.StorageNode.Core.Format
{
    using System;
    using System.Buffers;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.StorageNode.Core.Enums;

    /// <summary>
    /// A range of a shard's body, read chunk by chunk. A chunk is handed out only after its checksum matched. Not thread-safe.
    /// </summary>
    internal sealed class VerifiedBodyStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => _Length;

        public override long Position
        {
            get => _Length - _Remaining;
            set => throw new NotSupportedException();
        }

        /// <summary>
        /// Runs when a chunk is damaged or cannot be read, before the exception is thrown.
        /// </summary>
        internal Action<StorageNodeException>? Failed { get; set; } = null;

        private readonly ChunkSource _Source;
        private readonly uint[] _Crcs;
        private readonly int _ChunkBytes;
        private readonly long _BodyBytes;
        private readonly long _Length;
        private readonly string _Name;
        private long _Offset;
        private long _Remaining;
        private byte[]? _Buffer = null;
        private ReadOnlyMemory<byte> _Current = ReadOnlyMemory<byte>.Empty;
        private bool _IsDisposed = false;

        internal VerifiedBodyStream(ChunkSource source, uint[] crcs, int chunkBytes, long bodyBytes, long offset, long count, string name)
        {
            _Source = source;
            _Crcs = crcs;
            _ChunkBytes = chunkBytes;
            _BodyBytes = bodyBytes;
            _Offset = offset;
            _Length = count;
            _Remaining = count;
            _Name = name;
        }

        /// <summary>
        /// The next part of the range, up to the end of its chunk. Empty at the end. Valid until the next call.
        /// </summary>
        internal ReadOnlyMemory<byte> ReadPiece()
        {
            ObjectDisposedException.ThrowIf(_IsDisposed, this);
            if (_Current.Length == 0)
            {
                if (_Remaining == 0) return ReadOnlyMemory<byte>.Empty;
                Load();
            }
            ReadOnlyMemory<byte> piece = _Current;
            _Current = ReadOnlyMemory<byte>.Empty;
            return piece;
        }

        public override int Read(Span<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(_IsDisposed, this);
            if (buffer.Length == 0) return 0;
            if (_Current.Length == 0)
            {
                if (_Remaining == 0) return 0;
                Load();
            }
            int count = Math.Min(buffer.Length, _Current.Length);
            _Current.Span.Slice(0, count).CopyTo(buffer);
            _Current = _Current.Slice(count);
            return count;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return Read(buffer.AsSpan(offset, count));
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new ValueTask<int>(Read(buffer.Span));
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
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
                if (_Buffer != null) ArrayPool<byte>.Shared.Return(_Buffer);
                _Buffer = null;
                _Source.Dispose();
            }
            base.Dispose(disposing);
        }

        private void Load()
        {
            int index = (int)(_Offset / _ChunkBytes);
            long start = (long)index * _ChunkBytes;
            int length = (int)Math.Min(_ChunkBytes, _BodyBytes - start);
            if (_Source.NeedsBuffer && _Buffer == null) _Buffer = ArrayPool<byte>.Shared.Rent((int)Math.Min(_ChunkBytes, _BodyBytes));
            ReadOnlyMemory<byte> chunk;
            try
            {
                chunk = _Source.Read(index, length, _Buffer ?? Array.Empty<byte>());
                if (Crc32C.Compute(chunk.Span) != _Crcs[index]) throw ShardFile.Corrupt(_Name, "chunk " + index + " does not match its checksum");
            }
            catch (StorageNodeException e)
            {
                Failed?.Invoke(e);
                throw;
            }
            catch (IOException e)
            {
                StorageNodeException error = new StorageNodeException(StorageNodeErrorEnum.ShardCorrupt, "Shard " + _Name + " cannot be read at chunk " + index + ": " + e.Message, e);
                Failed?.Invoke(error);
                throw error;
            }
            int skip = (int)(_Offset - start);
            int count = (int)Math.Min(length - skip, _Remaining);
            _Current = chunk.Slice(skip, count);
            _Offset += count;
            _Remaining -= count;
        }
    }
}
