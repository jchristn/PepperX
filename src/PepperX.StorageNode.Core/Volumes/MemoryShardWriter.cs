namespace PepperX.StorageNode.Core.Volumes
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Format;
    using PepperX.StorageNode.Core.Models;

    /// <summary>
    /// Writes a shard to memory.
    /// </summary>
    internal sealed class MemoryShardWriter : IShardWriter
    {
        // What a shard takes beside its chunks: the dictionary entry, the description, and the arrays.
        private const int _OverheadBytes = 512;
        private readonly MemoryShardVolume _Volume;
        private readonly ShardHead _Head;
        private readonly ShardImage _Image;
        private readonly Action<ShardInventoryEntry> _Published;
        private readonly Action<bool> _Ended;
        private readonly List<byte[]> _Chunks = new List<byte[]>();
        private long _Reserved = 0;
        private bool _IsComplete = false;
        private bool _IsDisposed = false;

        internal MemoryShardWriter(MemoryShardVolume volume, ShardHead head, Action<ShardInventoryEntry> published, Action<bool> ended)
        {
            _Volume = volume;
            _Head = head;
            _Image = new ShardImage(head);
            _Published = published;
            _Ended = ended;
        }

        public Task WriteChunkAsync(ReadOnlyMemory<byte> chunk, uint crc32c, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            if (chunk.Length == 0) return Task.CompletedTask;
            try
            {
                _Image.AddChunk(chunk.Span, crc32c);
            }
            catch (InvalidDataException e)
            {
                throw new StorageNodeException(StorageNodeErrorEnum.ChecksumMismatch, "Shard " + _Head.ToId() + ": " + e.Message, e);
            }
            _Volume.Reserve(chunk.Length);
            _Reserved += chunk.Length;
            _Chunks.Add(chunk.ToArray());
            return Task.CompletedTask;
        }

        public Task<ShardWriteResult> CompleteAsync(ReadOnlyMemory<byte> trailerJson, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            _Image.Finish(trailerJson.Span, out byte[] sha);
            long rest = _OverheadBytes + _Image.Start.Length + trailerJson.Length;
            _Volume.Reserve(rest);
            _Reserved += rest;
            string hex = Convert.ToHexStringLower(sha);
            ShardId id = _Head.ToId();
            MemoryShard shard = new MemoryShard(new ShardDescription(_Head, trailerJson.ToArray(), _Volume.VolumeId, _Image.BodyLength, hex), _Chunks, _Image.Crcs.ToArray(), _Reserved);
            _Volume.Publish(id, shard);
            _IsComplete = true;
            _Published(_Volume.EntryOf(id, shard));
            return Task.FromResult(new ShardWriteResult { ExtentId = _Head.ExtentId, ShardIndex = _Head.ShardIndex, Generation = _Head.Generation, VolumeId = _Volume.VolumeId, BodySizeBytes = _Image.BodyLength, BodySha256 = hex, ChunkCount = _Image.Crcs.Count, Flushed = true });
        }

        public ValueTask DisposeAsync()
        {
            if (_IsDisposed) return ValueTask.CompletedTask;
            _IsDisposed = true;
            _Image.Dispose();
            if (!_IsComplete) _Volume.Release(_Reserved);
            _Ended(_IsComplete);
            return ValueTask.CompletedTask;
        }
    }
}
