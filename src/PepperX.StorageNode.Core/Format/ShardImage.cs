namespace PepperX.StorageNode.Core.Format
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.IO;
    using System.Security.Cryptography;
    using PepperX.StorageNode.Core.Models;

    /// <summary>
    /// Builds the parts of a shard file around its body, and keeps the running checksums. The body goes through <see cref="AddChunk"/> in
    /// order. Used by both backends, so that a shard has the same checks wherever it is.
    /// </summary>
    internal sealed class ShardImage : IDisposable
    {
        internal const int PreambleLength = 12;
        internal static ReadOnlySpan<byte> Magic => "PXSH"u8;

        internal byte[] Start { get; }

        internal long BodyLength { get; private set; }

        internal List<uint> Crcs { get; } = new List<uint>();

        private readonly ShardHead _Head;
        private readonly IncrementalHash _Sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private bool _IsLastChunkSeen = false;

        internal ShardImage(ShardHead head)
        {
            _Head = head;
            byte[] json = StorageNodeJson.Serialize(head);
            Start = new byte[PreambleLength + json.Length];
            Magic.CopyTo(Start);
            BinaryPrimitives.WriteInt32BigEndian(Start.AsSpan(4), StorageNodeConstants.FormatVersion);
            BinaryPrimitives.WriteInt32BigEndian(Start.AsSpan(8), json.Length);
            json.CopyTo(Start.AsSpan(PreambleLength));
        }

        /// <summary>
        /// Check a chunk and add it to the checksums.
        /// </summary>
        internal void AddChunk(ReadOnlySpan<byte> chunk, uint crc32c)
        {
            if (chunk.Length == 0) return;
            if (chunk.Length > _Head.ChunkBytes || _IsLastChunkSeen) throw new InvalidDataException("Every chunk but the last has " + _Head.ChunkBytes + " bytes, and none has more.");
            if (Crc32C.Compute(chunk) != crc32c) throw new InvalidDataException("A chunk does not match its CRC32C. It was damaged on the way.");
            _IsLastChunkSeen = chunk.Length < _Head.ChunkBytes;
            _Sha.AppendData(chunk);
            Crcs.Add(crc32c);
            BodyLength += chunk.Length;
        }

        /// <summary>
        /// Build what follows the body.
        /// </summary>
        internal byte[] Finish(ReadOnlySpan<byte> trailerJson, out byte[] bodySha256)
        {
            bodySha256 = _Sha.GetHashAndReset();
            int crcBytes = Crcs.Count * 4;
            byte[] end = new byte[crcBytes + trailerJson.Length + ShardTail.Length];
            for (int i = 0; i < Crcs.Count; i++) BinaryPrimitives.WriteUInt32BigEndian(end.AsSpan(i * 4), Crcs[i]);
            trailerJson.CopyTo(end.AsSpan(crcBytes));
            Span<byte> tail = end.AsSpan(crcBytes + trailerJson.Length);
            new ShardTail { ChunkCount = Crcs.Count, TrailerLength = trailerJson.Length, BodyLength = BodyLength, BodySha256 = bodySha256 }.WriteFields(tail);
            uint crc = Crc32C.Append(Crc32C.Compute(Start), end.AsSpan(0, end.Length - 8));
            ShardTail.WriteEnd(tail, crc);
            return end;
        }

        public void Dispose()
        {
            _Sha.Dispose();
        }
    }
}
