namespace PepperX.Core.Storage.Distributed
{
    using System;
    using System.Buffers;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using ParityKit;
    using PepperX.Core.Models;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Format;

    /// <summary>
    /// Memory for one stripe of an extent while it is written.
    /// </summary>
    internal sealed class StripeBuffer : IDisposable
    {
        internal int Length { get; private set; } = 0;

        internal bool IsFull => Length == _Capacity;

        internal ReadOnlyMemory<byte> Data => _Data.AsMemory(0, Length);

        private const int _FirstBytes = 65536;
        private readonly ShardLayout _Layout;
        private readonly int _Capacity;
        private readonly uint[] _Crcs;
        private byte[] _Data;
        private byte[]? _Parity = null;
        private bool _IsHeld = false;

        internal StripeBuffer(ShardLayout layout)
        {
            _Layout = layout;
            _Capacity = checked((int)StripeMath.StripeBytesOf(layout));
            _Data = ArrayPool<byte>.Shared.Rent(Math.Min(_Capacity, _FirstBytes));
            _Crcs = new uint[layout.ShardCount];
        }

        /// <summary>
        /// Read until the stripe is full or the payload ends. A verifying stream checks its digest on the read that reports the end, so
        /// that read happens here too unless the stripe is full.
        /// </summary>
        internal async Task FillAsync(Stream payload, CancellationToken token)
        {
            Length = 0;
            while (Length < _Capacity)
            {
                int room = Math.Min(_Data.Length, _Capacity);
                if (Length == room)
                {
                    // Most payloads are small, so the rest of a large stripe is rented only when it is needed.
                    byte[] larger = ArrayPool<byte>.Shared.Rent(_Capacity);
                    _Data.AsSpan(0, Length).CopyTo(larger);
                    ArrayPool<byte>.Shared.Return(_Data);
                    _Data = larger;
                    continue;
                }
                int read = await payload.ReadAsync(_Data.AsMemory(Length, room - Length), token).ConfigureAwait(false);
                if (read == 0) return;
                Length += read;
            }
        }

        /// <summary>
        /// Compute the parity and the checksums of the stripe.
        /// </summary>
        internal void Encode(ErasureCoder? coder)
        {
            if (coder != null && Length > 0)
            {
                int length = StripeMath.ChunkLengthOf(_Layout, Length, 0);
                int needed = checked((int)StripeMath.StripeBytesOf(_Layout));
                if (Length < needed)
                {
                    if (_Data.Length < needed)
                    {
                        byte[] larger = ArrayPool<byte>.Shared.Rent(needed);
                        _Data.AsSpan(0, Length).CopyTo(larger);
                        ArrayPool<byte>.Shared.Return(_Data);
                        _Data = larger;
                    }
                    _Data.AsSpan(Length, needed - Length).Clear();
                }
                _Parity ??= ArrayPool<byte>.Shared.Rent(_Layout.ParityShards * _Layout.ChunkBytes);
                List<ReadOnlyMemory<byte>> data = new List<ReadOnlyMemory<byte>>(_Layout.DataShards);
                List<Memory<byte>> parity = new List<Memory<byte>>(_Layout.ParityShards);
                for (int i = 0; i < _Layout.DataShards; i++) data.Add(_Data.AsMemory(i * _Layout.ChunkBytes, length));
                for (int i = 0; i < _Layout.ParityShards; i++) parity.Add(_Parity.AsMemory(i * _Layout.ChunkBytes, length));
                coder.Encode(data, parity);
            }
            if (_Layout.Scheme != ShardSchemeEnum.ErasureCoding) Array.Fill(_Crcs, Crc32C.Compute(Data.Span));
            else
            {
                for (int i = 0; i < _Crcs.Length; i++) _Crcs[i] = Crc32C.Compute(ChunkOf(i).Span);
            }
        }

        internal ReadOnlyMemory<byte> ChunkOf(int shardIndex)
        {
            if (_Layout.Scheme != ShardSchemeEnum.ErasureCoding) return Data;
            int length = StripeMath.ChunkLengthOf(_Layout, Length, shardIndex);
            if (length == 0) return ReadOnlyMemory<byte>.Empty;
            return shardIndex < _Layout.DataShards
                ? _Data.AsMemory(shardIndex * _Layout.ChunkBytes, length)
                : _Parity.AsMemory((shardIndex - _Layout.DataShards) * _Layout.ChunkBytes, length);
        }

        internal uint Crc32COf(int shardIndex)
        {
            return _Crcs[shardIndex];
        }

        /// <summary>
        /// Keep the memory out of the pool: a storage node that hangs may still be reading it.
        /// </summary>
        internal void Hold()
        {
            _IsHeld = true;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_IsHeld) return;
            _IsHeld = true;
            ArrayPool<byte>.Shared.Return(_Data);
            if (_Parity != null) ArrayPool<byte>.Shared.Return(_Parity);
        }
    }
}
