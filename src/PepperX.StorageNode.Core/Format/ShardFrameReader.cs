namespace PepperX.StorageNode.Core.Format
{
    using System;
    using System.Buffers;
    using System.Buffers.Binary;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.StorageNode.Core.Enums;

    /// <summary>
    /// Reads frames from a stream. After a read, <see cref="Content"/> holds the content until the next call. The checksum of
    /// a data frame is left to the caller, who needs it anyway; all others are checked here. Not thread-safe.
    /// </summary>
    internal sealed class ShardFrameReader : IDisposable
    {
        internal ShardFrameTypeEnum Type { get; private set; }

        internal uint Crc { get; private set; }

        internal ReadOnlyMemory<byte> Content => _Buffer.AsMemory(0, _Length);

        internal int Number { get; private set; } = 0;

        private readonly Stream _Stream;
        private readonly byte[] _Prefix = new byte[ShardFrame.PrefixLength];
        private byte[] _Buffer = Array.Empty<byte>();
        private int _Length = 0;

        internal ShardFrameReader(Stream stream)
        {
            _Stream = stream;
        }

        /// <exception cref="StorageNodeException">The frame is malformed or damaged.</exception>
        /// <exception cref="IOException">The stream failed or ended early.</exception>
        internal async Task ReadAsync(CancellationToken token)
        {
            Number++;
            await FillAsync(_Prefix.AsMemory(), token).ConfigureAwait(false);
            Type = (ShardFrameTypeEnum)_Prefix[0];
            int length = BinaryPrimitives.ReadInt32BigEndian(_Prefix.AsSpan(1));
            Crc = BinaryPrimitives.ReadUInt32BigEndian(_Prefix.AsSpan(5));
            if (!Enum.IsDefined(Type)) throw Invalid("its type is " + _Prefix[0]);
            if (length < 0 || length > ShardFrame.MaxContentOf(Type)) throw Invalid("its length is " + length);
            if (_Buffer.Length < length)
            {
                Return();
                _Buffer = ArrayPool<byte>.Shared.Rent(length);
            }
            _Length = length;
            if (length > 0) await FillAsync(_Buffer.AsMemory(0, length), token).ConfigureAwait(false);
            if (Type != ShardFrameTypeEnum.Data && Crc32C.Compute(_Buffer.AsSpan(0, length)) != Crc) throw Invalid("its content does not match its CRC32C");
        }

        internal async Task ReadAsync(ShardFrameTypeEnum expected, CancellationToken token)
        {
            await ReadAsync(token).ConfigureAwait(false);
            if (Type != expected) throw Invalid("it is of type " + Type + " instead of " + expected);
        }

        internal StorageNodeException Invalid(string reason)
        {
            return new StorageNodeException(StorageNodeErrorEnum.InvalidFrame, "Frame " + Number + " is not valid: " + reason + ". Send type, length, CRC32C, and content, in the order head, data, trailer, end.");
        }

        public void Dispose()
        {
            Return();
        }

        private async Task FillAsync(Memory<byte> target, CancellationToken token)
        {
            try
            {
                await _Stream.ReadExactlyAsync(target, token).ConfigureAwait(false);
            }
            catch (EndOfStreamException)
            {
                throw Invalid("the body ends before it does");
            }
        }

        private void Return()
        {
            if (_Buffer.Length > 0) ArrayPool<byte>.Shared.Return(_Buffer);
            _Buffer = Array.Empty<byte>();
            _Length = 0;
        }
    }
}
