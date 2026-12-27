namespace PepperX.Core.Storage
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.S3;

    /// <summary>
    /// A read-only pass-through stream that computes the CRC-32C of each run of <c>pieceBytes</c> bytes read through it
    /// (archive/FILE_PROTOCOLS_PLAN.md FP2.6): a multipart part written as a data extent gets its piece checksums in the same pass that
    /// stores it.
    /// </summary>
    internal sealed class PieceCrcStream : Stream
    {
        #region Internal-Members

        /// <summary>
        /// The CRC-32C of each piece read so far; the last one is complete once the source is read to its end.
        /// </summary>
        internal List<uint> Crcs
        {
            get
            {
                List<uint> crcs = new List<uint>(_Crcs);
                if (_InPiece > 0) crcs.Add(_Crc.GetCurrentHashAsUInt32());
                return crcs;
            }
        }

        /// <summary>
        /// Bytes read.
        /// </summary>
        internal long BytesRead { get; private set; } = 0;

        #endregion

        #region Public-Members

        /// <inheritdoc/>
        public override bool CanRead => true;

        /// <inheritdoc/>
        public override bool CanSeek => false;

        /// <inheritdoc/>
        public override bool CanWrite => false;

        /// <inheritdoc/>
        public override long Length => throw new NotSupportedException();

        /// <inheritdoc/>
        public override long Position
        {
            get
            {
                return BytesRead;
            }
            set
            {
                throw new NotSupportedException();
            }
        }

        #endregion

        #region Private-Members

        private readonly Stream _Source;
        private readonly int _PieceBytes;
        private readonly List<uint> _Crcs = new List<uint>();
        private readonly Crc32c _Crc = new Crc32c();
        private long _InPiece = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="source">Stream to read; not disposed with this one.</param>
        /// <param name="pieceBytes">Piece size, 1 or more.</param>
        internal PieceCrcStream(Stream source, int pieceBytes)
        {
            _Source = source ?? throw new ArgumentNullException(nameof(source));
            if (pieceBytes < 1) throw new ArgumentOutOfRangeException(nameof(pieceBytes));
            _PieceBytes = pieceBytes;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = _Source.Read(buffer, offset, count);
            Absorb(buffer.AsSpan(offset, read));
            return read;
        }

        /// <inheritdoc/>
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read = await _Source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            Absorb(buffer.Span.Slice(0, read));
            return read;
        }

        /// <inheritdoc/>
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        /// <inheritdoc/>
        public override void Flush()
        {
        }

        /// <inheritdoc/>
        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc/>
        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc/>
        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }

        #endregion

        #region Private-Methods

        private void Absorb(ReadOnlySpan<byte> data)
        {
            BytesRead += data.Length;
            while (data.Length > 0)
            {
                int take = (int)Math.Min(data.Length, _PieceBytes - _InPiece);
                _Crc.Append(data.Slice(0, take));
                _InPiece += take;
                data = data.Slice(take);
                if (_InPiece == _PieceBytes)
                {
                    _Crcs.Add(_Crc.GetCurrentHashAsUInt32());
                    _Crc.Reset();
                    _InPiece = 0;
                }
            }
        }

        #endregion
    }
}
