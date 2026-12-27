namespace PepperX.Core.Storage
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A read-only, forward-only stream over a list of memory parts, read in order without copying them into one buffer
    /// (the dirty ranges of a write-back flush, archive/FILE_PROTOCOLS_PLAN.md FP2.1).
    /// </summary>
    public sealed class MemoryPartsStream : Stream
    {
        #region Public-Members

        /// <inheritdoc />
        public override bool CanRead => true;

        /// <inheritdoc />
        public override bool CanSeek => false;

        /// <inheritdoc />
        public override bool CanWrite => false;

        /// <inheritdoc />
        public override long Length
        {
            get
            {
                return _Length;
            }
        }

        /// <inheritdoc />
        public override long Position
        {
            get
            {
                return _Position;
            }
            set
            {
                throw new NotSupportedException();
            }
        }

        #endregion

        #region Private-Members

        private readonly IReadOnlyList<ReadOnlyMemory<byte>> _Parts;
        private readonly long _Length;
        private int _Index = 0;
        private int _Within = 0;
        private long _Position = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="parts">Parts, read in order.</param>
        public MemoryPartsStream(IReadOnlyList<ReadOnlyMemory<byte>> parts)
        {
            _Parts = parts ?? throw new ArgumentNullException(nameof(parts));
            long length = 0;
            foreach (ReadOnlyMemory<byte> part in parts) length += part.Length;
            _Length = length;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count)
        {
            return Read(buffer.AsSpan(offset, count));
        }

        /// <inheritdoc />
        public override int Read(Span<byte> buffer)
        {
            int total = 0;
            while (total < buffer.Length && _Index < _Parts.Count)
            {
                ReadOnlySpan<byte> part = _Parts[_Index].Span;
                int take = Math.Min(part.Length - _Within, buffer.Length - total);
                part.Slice(_Within, take).CopyTo(buffer.Slice(total));
                total += take;
                _Within += take;
                if (_Within >= part.Length)
                {
                    _Index++;
                    _Within = 0;
                }
            }
            _Position += total;
            return total;
        }

        /// <inheritdoc />
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Read(buffer.AsSpan(offset, count)));
        }

        /// <inheritdoc />
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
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
