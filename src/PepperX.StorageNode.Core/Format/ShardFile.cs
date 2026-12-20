namespace PepperX.StorageNode.Core.Format
{
    using System;
    using System.Buffers.Binary;
    using System.IO;
    using Microsoft.Win32.SafeHandles;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Models;

    /// <summary>
    /// Reads the metadata of a shard file. A file that is torn, cut short, or damaged outside its body is refused as corrupt.
    /// </summary>
    internal sealed class ShardFile
    {
        internal ShardDescription Description { get; }

        internal long BodyOffset { get; }

        internal uint[] Crcs { get; }

        private const int _SmallFileBytes = 16384;

        private ShardFile(ShardDescription description, long bodyOffset, uint[] crcs)
        {
            Description = description;
            BodyOffset = bodyOffset;
            Crcs = crcs;
        }

        /// <summary>
        /// Read the metadata of an open file.
        /// </summary>
        /// <exception cref="StorageNodeException">The file is no valid shard.</exception>
        internal static ShardFile Read(SafeFileHandle file, string name, string volumeId)
        {
            long length = RandomAccess.GetLength(file);
            if (length < ShardImage.PreambleLength + ShardTail.Length) throw Corrupt(name, "it has only " + length + " bytes");

            // One read is enough for a small shard, and for the end of most large ones.
            int lastLength = (int)Math.Min(length, _SmallFileBytes);
            byte[] last = new byte[lastLength];
            ReadExactly(file, last, length - lastLength, name);
            ShardTail tail = ShardTail.TryParse(last.AsSpan(lastLength - ShardTail.Length)) ?? throw Corrupt(name, "its end is missing");
            long endLength = (long)tail.ChunkCount * 4 + tail.TrailerLength + ShardTail.Length;
            long bodyOffset = length - endLength - tail.BodyLength;
            if (bodyOffset < ShardImage.PreambleLength || bodyOffset > ShardImage.PreambleLength + (long)StorageNodeConstants.MaxMetadataBytes) throw Corrupt(name, "its parts do not add up to its size");

            byte[] end = Part(file, last, length, length - endLength, (int)endLength, name);
            byte[] start = Part(file, last, length, 0, (int)bodyOffset, name);
            if (!start.AsSpan(0, 4).SequenceEqual(ShardImage.Magic)) throw Corrupt(name, "it is no shard file");
            int version = BinaryPrimitives.ReadInt32BigEndian(start.AsSpan(4));
            if (version != StorageNodeConstants.FormatVersion) throw new StorageNodeException(StorageNodeErrorEnum.ProtocolMismatch, "Shard " + name + " has format version " + version + ", and this storage node reads version " + StorageNodeConstants.FormatVersion + ".");
            uint crc = Crc32C.Append(Crc32C.Compute(start), end.AsSpan(0, end.Length - 8));
            if (crc != tail.MetadataCrc || BinaryPrimitives.ReadInt32BigEndian(start.AsSpan(8)) != start.Length - ShardImage.PreambleLength) throw Corrupt(name, "its metadata does not match its checksum");

            ShardHead head;
            try
            {
                head = StorageNodeJson.Deserialize<ShardHead>(start.AsSpan(ShardImage.PreambleLength));
                head.Validate();
            }
            catch (InvalidDataException e)
            {
                throw Corrupt(name, e.Message);
            }
            if (tail.ChunkCount != ChunksOf(tail.BodyLength, head.ChunkBytes)) throw Corrupt(name, "its chunks do not add up to its body");
            uint[] crcs = new uint[tail.ChunkCount];
            for (int i = 0; i < crcs.Length; i++) crcs[i] = BinaryPrimitives.ReadUInt32BigEndian(end.AsSpan(i * 4));
            ShardDescription description = new ShardDescription(head, end.AsMemory(crcs.Length * 4, tail.TrailerLength), volumeId, tail.BodyLength, Convert.ToHexStringLower(tail.BodySha256));
            return new ShardFile(description, bodyOffset, crcs);
        }

        internal static long ChunksOf(long bodyBytes, int chunkBytes)
        {
            return (bodyBytes + chunkBytes - 1) / chunkBytes;
        }

        internal static void ReadExactly(SafeFileHandle file, Span<byte> target, long offset, string name)
        {
            while (target.Length > 0)
            {
                int read = RandomAccess.Read(file, target, offset);
                if (read == 0) throw Corrupt(name, "it ends early");
                target = target.Slice(read);
                offset += read;
            }
        }

        internal static StorageNodeException Corrupt(string name, string reason)
        {
            return new StorageNodeException(StorageNodeErrorEnum.ShardCorrupt, "Shard " + name + " is damaged: " + reason + ".");
        }

        private static byte[] Part(SafeFileHandle file, byte[] last, long length, long offset, int count, string name)
        {
            long lastOffset = length - last.Length;
            byte[] part = new byte[count];
            if (offset >= lastOffset) last.AsSpan((int)(offset - lastOffset), count).CopyTo(part);
            else ReadExactly(file, part, offset, name);
            return part;
        }
    }
}
