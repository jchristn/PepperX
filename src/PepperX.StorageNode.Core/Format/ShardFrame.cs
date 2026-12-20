namespace PepperX.StorageNode.Core.Format
{
    using System;
    using System.Buffers.Binary;
    using PepperX.StorageNode.Core.Enums;

    /// <summary>
    /// The envelope that every part of a shard travels in: one byte for the type, four for the length, four for the CRC32C of the content
    /// (both big-endian), and the content.
    /// </summary>
    internal static class ShardFrame
    {
        internal const int PrefixLength = 9;

        internal static void WritePrefix(Span<byte> target, ShardFrameTypeEnum type, int length, uint crc32c)
        {
            target[0] = (byte)type;
            BinaryPrimitives.WriteInt32BigEndian(target.Slice(1), length);
            BinaryPrimitives.WriteUInt32BigEndian(target.Slice(5), crc32c);
        }

        internal static byte[] Create(ShardFrameTypeEnum type, ReadOnlySpan<byte> content)
        {
            byte[] frame = new byte[PrefixLength + content.Length];
            WritePrefix(frame, type, content.Length, Crc32C.Compute(content));
            content.CopyTo(frame.AsSpan(PrefixLength));
            return frame;
        }

        internal static int MaxContentOf(ShardFrameTypeEnum type)
        {
            switch (type)
            {
                case ShardFrameTypeEnum.Data: return StorageNodeConstants.MaxChunkBytes;
                case ShardFrameTypeEnum.Trailer: return StorageNodeConstants.MaxMetadataBytes;
                case ShardFrameTypeEnum.End: return 0;
                default: return StorageNodeConstants.MaxHeadBytes;
            }
        }
    }
}
