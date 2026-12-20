namespace PepperX.StorageNode.Core.Volumes
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.Text;
    using PepperX.StorageNode.Core.Format;
    using PepperX.StorageNode.Core.Models;

    /// <summary>
    /// Layout of a journal file. Block 0 is a header: magic, epoch, CRC32C. Batches follow, each from the start of a block: magic, epoch, sequence, length, CRC32C of those three
    /// and the content, and the content. A batch holds shards (type 1, ID, whole file) and deleted shards (type 2, ID). Numbers are little-endian. A batch with
    /// another epoch than the header is from before the file was last emptied. Because a batch never shares a block with an older one, a write that a power failure cuts short
    /// cannot damage what was confirmed before.
    /// </summary>
    internal static class JournalFormat
    {
        /// <summary>
        /// Size of a block.
        /// </summary>
        internal const int Block = 4096;

        private const uint _HeaderMagic = 0x314A5850;
        private const uint _BatchMagic = 0x424A5850;
        private const int _BatchHead = 28;
        private const byte _Put = 1;
        private const byte _Delete = 2;

        /// <summary>
        /// The header block.
        /// </summary>
        /// <param name="epoch">Epoch.</param>
        /// <returns>Block.</returns>
        internal static byte[] Header(long epoch)
        {
            byte[] block = new byte[Block];
            BinaryPrimitives.WriteUInt32LittleEndian(block, _HeaderMagic);
            BinaryPrimitives.WriteInt64LittleEndian(block.AsSpan(4), epoch);
            BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(12), Crc32C.Compute(block.AsSpan(0, 12)));
            return block;
        }

        /// <summary>
        /// Bytes that a ticket takes in a batch.
        /// </summary>
        /// <param name="ticket">Ticket.</param>
        /// <returns>Bytes.</returns>
        internal static int SizeOf(JournalTicket ticket)
        {
            return 7 + Encoding.UTF8.GetByteCount(ticket.Id.ToString()) + (ticket.Image?.Length ?? 0);
        }

        /// <summary>
        /// Bytes that a batch takes in the file.
        /// </summary>
        /// <param name="content">Sum of <see cref="SizeOf"/>.</param>
        /// <returns>Whole blocks.</returns>
        internal static int BlocksFor(int content)
        {
            return (_BatchHead + content + Block - 1) / Block * Block;
        }

        /// <summary>
        /// Write a batch.
        /// </summary>
        /// <param name="tickets">What is in it, in order.</param>
        /// <param name="epoch">Epoch of the file.</param>
        /// <param name="sequence">Sequence, over both files.</param>
        /// <param name="target">At least <see cref="BlocksFor"/> bytes.</param>
        internal static void WriteBatch(List<JournalTicket> tickets, long epoch, long sequence, Span<byte> target)
        {
            int position = _BatchHead;
            foreach (JournalTicket ticket in tickets)
            {
                byte[] id = Encoding.UTF8.GetBytes(ticket.Id.ToString());
                target[position] = ticket.Image == null ? _Delete : _Put;
                BinaryPrimitives.WriteUInt16LittleEndian(target.Slice(position + 1), (ushort)id.Length);
                BinaryPrimitives.WriteInt32LittleEndian(target.Slice(position + 3), ticket.Image?.Length ?? 0);
                id.CopyTo(target.Slice(position + 7));
                position += 7 + id.Length;
                if (ticket.Image == null) continue;
                ticket.Image.CopyTo(target.Slice(position));
                position += ticket.Image.Length;
            }
            target.Slice(position).Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(target, _BatchMagic);
            BinaryPrimitives.WriteInt64LittleEndian(target.Slice(4), epoch);
            BinaryPrimitives.WriteInt64LittleEndian(target.Slice(12), sequence);
            BinaryPrimitives.WriteInt32LittleEndian(target.Slice(20), position - _BatchHead);
            BinaryPrimitives.WriteUInt32LittleEndian(target.Slice(24), CrcOf(target.Slice(0, position)));
        }

        /// <summary>
        /// Read a file.
        /// </summary>
        /// <param name="file">Its bytes.</param>
        /// <param name="batches">Gets the valid batches by sequence: for each shard its file, or null when it was deleted.</param>
        /// <param name="isDamaged">Gets whether a batch is followed by others and cannot be read.</param>
        /// <returns>Highest epoch that is in the file.</returns>
        internal static long Read(ReadOnlySpan<byte> file, SortedDictionary<long, List<KeyValuePair<ShardId, byte[]?>>> batches, out bool isDamaged)
        {
            isDamaged = false;
            if (file.Length < Block) return 0;
            long epoch = BinaryPrimitives.ReadInt64LittleEndian(file.Slice(4));
            // An unreadable header is one that was being written, which begins only when nothing in the file is needed any more.
            bool isValid = BinaryPrimitives.ReadUInt32LittleEndian(file) == _HeaderMagic && BinaryPrimitives.ReadUInt32LittleEndian(file.Slice(12)) == Crc32C.Compute(file.Slice(0, 12));
            long highest = isValid ? epoch : 0;
            bool isGap = false;
            int position = Block;
            while (position + Block <= file.Length)
            {
                int length = LengthOf(file.Slice(position), out long found);
                if (length < 0)
                {
                    isGap = true;
                    position += Block;
                    continue;
                }
                highest = Math.Max(highest, found);
                if (isValid && found == epoch)
                {
                    isDamaged |= isGap;
                    batches[BinaryPrimitives.ReadInt64LittleEndian(file.Slice(position + 12))] = Records(file.Slice(position + _BatchHead, length));
                }
                position += BlocksFor(length);
            }
            return highest;
        }

        private static int LengthOf(ReadOnlySpan<byte> batch, out long epoch)
        {
            epoch = BinaryPrimitives.ReadInt64LittleEndian(batch.Slice(4));
            if (BinaryPrimitives.ReadUInt32LittleEndian(batch) != _BatchMagic) return -1;
            int length = BinaryPrimitives.ReadInt32LittleEndian(batch.Slice(20));
            if (length < 0 || length > batch.Length - _BatchHead) return -1;
            return BinaryPrimitives.ReadUInt32LittleEndian(batch.Slice(24)) == CrcOf(batch.Slice(0, _BatchHead + length)) ? length : -1;
        }

        private static uint CrcOf(ReadOnlySpan<byte> batch)
        {
            return Crc32C.Append(Crc32C.Compute(batch.Slice(0, 24)), batch.Slice(_BatchHead));
        }

        private static List<KeyValuePair<ShardId, byte[]?>> Records(ReadOnlySpan<byte> content)
        {
            List<KeyValuePair<ShardId, byte[]?>> records = new List<KeyValuePair<ShardId, byte[]?>>();
            while (content.Length > 0)
            {
                int name = BinaryPrimitives.ReadUInt16LittleEndian(content.Slice(1));
                int length = BinaryPrimitives.ReadInt32LittleEndian(content.Slice(3));
                ShardId? id = ShardId.TryParse(Encoding.UTF8.GetString(content.Slice(7, name)));
                if (id != null) records.Add(new KeyValuePair<ShardId, byte[]?>(id, content[0] == _Put ? content.Slice(7 + name, length).ToArray() : null));
                content = content.Slice(7 + name + length);
            }
            return records;
        }
    }
}
