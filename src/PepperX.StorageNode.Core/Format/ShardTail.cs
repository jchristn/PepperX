namespace PepperX.StorageNode.Core.Format
{
    using System;
    using System.Buffers.Binary;

    /// <summary>
    /// The last 56 bytes of a shard file: where everything else is, the digest of the body, and a checksum over all that is not body.
    /// </summary>
    internal sealed class ShardTail
    {
        internal const int Length = 56;
        internal static ReadOnlySpan<byte> Magic => "HSXP"u8;

        internal int ChunkCount { get; init; }

        internal int TrailerLength { get; init; }

        internal long BodyLength { get; init; }

        internal byte[] BodySha256 { get; init; } = new byte[32];

        internal uint MetadataCrc { get; init; }

        /// <summary>
        /// Write everything but the checksum and the magic, which cover it.
        /// </summary>
        internal void WriteFields(Span<byte> target)
        {
            BinaryPrimitives.WriteInt32BigEndian(target, ChunkCount);
            BinaryPrimitives.WriteInt32BigEndian(target.Slice(4), TrailerLength);
            BinaryPrimitives.WriteInt64BigEndian(target.Slice(8), BodyLength);
            BodySha256.CopyTo(target.Slice(16));
        }

        internal static void WriteEnd(Span<byte> target, uint metadataCrc)
        {
            BinaryPrimitives.WriteUInt32BigEndian(target.Slice(48), metadataCrc);
            Magic.CopyTo(target.Slice(52));
        }

        /// <summary>
        /// Parse a tail, or return null when the bytes are none.
        /// </summary>
        internal static ShardTail? TryParse(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length != Length || !bytes.Slice(52).SequenceEqual(Magic)) return null;
            ShardTail tail = new ShardTail
            {
                ChunkCount = BinaryPrimitives.ReadInt32BigEndian(bytes),
                TrailerLength = BinaryPrimitives.ReadInt32BigEndian(bytes.Slice(4)),
                BodyLength = BinaryPrimitives.ReadInt64BigEndian(bytes.Slice(8)),
                BodySha256 = bytes.Slice(16, 32).ToArray(),
                MetadataCrc = BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(48))
            };
            if (tail.ChunkCount < 0 || tail.TrailerLength < 0 || tail.TrailerLength > StorageNodeConstants.MaxMetadataBytes || tail.BodyLength < 0) return null;
            return tail;
        }
    }
}
