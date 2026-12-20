namespace PepperX.Core.Storage.Distributed
{
    using System;
    using System.Buffers;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;
    using PepperX.Core.Telemetry;
    using PepperX.StorageNode.Core;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Models;

    /// <summary>
    /// Bytes of an erasure-coded extent. While every data shard answers, only the data shards that hold the bytes are read and nothing
    /// is decoded. When one fails, the stripes from there on are decoded from any shards that are left.
    /// </summary>
    internal sealed class StripeReadStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        /// <summary>
        /// What the first shard says about the extent. Null when nothing was read, or that shard failed.
        /// </summary>
        internal ShardDescription? Description { get; private set; } = null;

        private readonly ExtentShardReader _Reader;
        private readonly long _End;
        private readonly Dictionary<int, ShardCursor> _Cursors = new Dictionary<int, ShardCursor>();
        private readonly HashSet<int> _Bad = new HashSet<int>();
        private readonly Dictionary<int, byte[]> _Buffers = new Dictionary<int, byte[]>();
        private StoredExtent _Extent;
        private ShardLayout _Layout;
        private long _Offset;
        private int _Stripe = -1;
        private int _IsDescribing = 0;
        private bool _IsReloaded = false;
        private Exception? _LastFailure = null;

        private StripeReadStream(ExtentShardReader reader, StoredExtent extent, long offset, long count)
        {
            _Reader = reader;
            _Extent = extent;
            _Layout = extent.Layout;
            _Offset = offset;
            _End = offset + count;
        }

        /// <summary>
        /// Open the stream and read its first stripe, so that an extent that cannot be read fails here.
        /// </summary>
        internal static async Task<StripeReadStream> OpenAsync(ExtentShardReader reader, StoredExtent extent, long offset, long count, CancellationToken token)
        {
            StripeReadStream stream = new StripeReadStream(reader, extent, offset, count);
            try
            {
                if (count > 0) await stream.LoadAsync((int)(offset / StripeMath.StripeBytesOf(extent.Layout)), token).ConfigureAwait(false);
                return stream;
            }
            catch (Exception)
            {
                await stream.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        /// <inheritdoc />
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_Offset >= _End || buffer.Length == 0) return 0;
            long stripeBytes = StripeMath.StripeBytesOf(_Layout);
            int stripe = (int)(_Offset / stripeBytes);
            if (stripe != _Stripe) await LoadAsync(stripe, cancellationToken).ConfigureAwait(false);
            long within = _Offset - stripe * stripeBytes;
            int index = (int)(within / _Layout.ChunkBytes);
            int start = (int)(within % _Layout.ChunkBytes);
            int count = (int)Math.Min(Math.Min(_Layout.ChunkBytes - start, buffer.Length), _End - _Offset);
            _Buffers[index].AsMemory(start, count).CopyTo(buffer);
            _Offset += count;
            return count;
        }

        /// <inheritdoc />
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count)
        {
            return ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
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

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                CloseCursors();
                foreach (byte[] rented in _Buffers.Values) ArrayPool<byte>.Shared.Return(rented);
                _Buffers.Clear();
                _Offset = _End;
            }
            base.Dispose(disposing);
        }

        private void CloseCursors()
        {
            foreach (ShardCursor cursor in _Cursors.Values) cursor.Dispose();
            _Cursors.Clear();
        }

        private async Task LoadAsync(int stripe, CancellationToken token)
        {
            long stripeBytes = StripeMath.StripeBytesOf(_Layout);
            long from = Math.Max(_Offset, stripe * stripeBytes) - stripe * stripeBytes;
            long to = Math.Min(_End, (stripe + 1) * stripeBytes) - stripe * stripeBytes;
            List<int> wanted = new List<int>();
            for (int index = (int)(from / _Layout.ChunkBytes); index <= (int)((to - 1) / _Layout.ChunkBytes); index++) wanted.Add(index);

            while (true)
            {
                HashSet<int> loaded = new HashSet<int>();
                await ReadChunksAsync(stripe, wanted.FindAll(index => IsUsable(index)), loaded, token).ConfigureAwait(false);
                List<int> lost = wanted.FindAll(index => !loaded.Contains(index));
                if (lost.Count == 0 || await DecodeAsync(stripe, lost, loaded, token).ConfigureAwait(false))
                {
                    _Stripe = stripe;
                    return;
                }

                // Repair may have replaced the shards since the rows were loaded.
                if (_IsReloaded) throw await _Reader.TooFewAsync(_Extent, loaded.Count, _LastFailure, token).ConfigureAwait(false);
                _IsReloaded = true;
                StoredExtent? fresh = await _Reader.LoadAsync(_Extent.ExtentId, true, token).ConfigureAwait(false);
                if (fresh == null || ExtentShardReader.IsSame(fresh, _Extent) || fresh.Layout.LayoutVersion != _Layout.LayoutVersion) throw await _Reader.TooFewAsync(_Extent, loaded.Count, _LastFailure, token).ConfigureAwait(false);
                _Extent = fresh;
                _Layout = fresh.Layout;
                _Bad.Clear();
                CloseCursors();
            }
        }

        private bool IsUsable(int index)
        {
            ExtentShard? shard = _Extent.Shards[index];
            return !_Bad.Contains(index) && shard != null && shard.State == PepperX.Core.Enums.ShardStateEnum.Durable;
        }

        private async Task<bool> DecodeAsync(int stripe, List<int> lost, HashSet<int> loaded, CancellationToken token)
        {
            long started = Stopwatch.GetTimestamp();
            int length = StripeMath.ChunkLengthOf(_Layout, _Extent.SizeBytes, stripe, _Layout.DataShards);
            // A data chunk that the last stripe does not reach is all zeros, and needs no storage node.
            for (int i = 0; i < _Layout.DataShards; i++)
            {
                if (StripeMath.ChunkLengthOf(_Layout, _Extent.SizeBytes, stripe, i) > 0) continue;
                BufferOf(i).AsSpan(0, length).Clear();
                loaded.Add(i);
            }
            List<int> others = _Reader.Rank(_Extent).ConvertAll(shard => shard.ShardIndex);
            while (loaded.Count < _Layout.DataShards)
            {
                List<int> next = others.FindAll(index => IsUsable(index) && !loaded.Contains(index)).Take(_Layout.DataShards - loaded.Count).ToList();
                if (next.Count == 0) return false;
                await ReadChunksAsync(stripe, next, loaded, token).ConfigureAwait(false);
            }

            List<int> sources = loaded.Take(_Layout.DataShards).ToList();
            foreach (int index in sources)
            {
                int stored = StripeMath.ChunkLengthOf(_Layout, _Extent.SizeBytes, stripe, index);
                if (stored < length) BufferOf(index).AsSpan(stored, length - stored).Clear();
            }
            List<ReadOnlyMemory<byte>> have = sources.ConvertAll(index => (ReadOnlyMemory<byte>)BufferOf(index).AsMemory(0, length));
            List<Memory<byte>> results = lost.ConvertAll(index => BufferOf(index).AsMemory(0, length));
            ExtentShardWriter.CoderOf(_Layout).Recover(sources, have, lost, results);
            DistributedStorageTelemetry.RecordDecode(Stopwatch.GetElapsedTime(started).TotalSeconds);
            return true;
        }

        private async Task ReadChunksAsync(int stripe, List<int> indexes, HashSet<int> loaded, CancellationToken token)
        {
            foreach (int index in indexes) BufferOf(index);
            bool[] read = await Task.WhenAll(indexes.ConvertAll(index => ReadChunkAsync(stripe, index, token))).ConfigureAwait(false);
            for (int i = 0; i < indexes.Count; i++)
            {
                if (read[i]) loaded.Add(indexes[i]);
                else _Bad.Add(indexes[i]);
            }
        }

        private async Task<bool> ReadChunkAsync(int stripe, int index, CancellationToken token)
        {
            int length = StripeMath.ChunkLengthOf(_Layout, _Extent.SizeBytes, stripe, index);
            if (length == 0) return true;
            ExtentShard shard = _Extent.Shards[index]!;
            ShardCursor? cursor;
            lock (_Cursors) _Cursors.TryGetValue(index, out cursor);
            try
            {
                if (cursor == null || cursor.NextChunk != stripe)
                {
                    cursor?.Dispose();
                    long stripeBytes = StripeMath.StripeBytesOf(_Layout);
                    int last = (int)((_End - 1) / stripeBytes);
                    // The last stripe of a range may stop before this shard.
                    if (last > stripe && index < _Layout.DataShards && _End - last * stripeBytes <= (long)index * _Layout.ChunkBytes) last--;
                    bool isFirst = Interlocked.Exchange(ref _IsDescribing, 1) == 0;
                    cursor = new ShardCursor(await _Reader.OpenAsync(shard, stripe, last - stripe + 1, isFirst, token).ConfigureAwait(false), stripe);
                    lock (_Cursors) _Cursors[index] = cursor;
                    if (isFirst) Description = cursor.Content.Description;
                }
                await cursor.Content.Body.ReadExactlyAsync(_Buffers[index].AsMemory(0, length), token).ConfigureAwait(false);
                cursor.NextChunk++;
                return true;
            }
            catch (Exception ex) when (ReplicaReadStream.IsFailure(ex, token))
            {
                lock (_Cursors)
                {
                    if (_Cursors.Remove(index, out ShardCursor? broken)) broken.Dispose();
                }
                _LastFailure = ex;
                // Not there: it may have been replaced since the rows were loaded. The rows as they are now decide.
                if (ex is StorageNodeException error && error.Error == StorageNodeErrorEnum.NotFound)
                {
                    StoredExtent? now = await _Reader.LoadAsync(_Extent.ExtentId, true, token).ConfigureAwait(false);
                    if (now == null || index >= now.Shards.Count || now.Shards[index]?.Generation != shard.Generation || now.Layout.LayoutVersion != _Layout.LayoutVersion) return false;
                }
                await _Reader.ReportAsync(shard, ex is EndOfStreamException ? new StorageNodeException(StorageNodeErrorEnum.ShardCorrupt, "The shard ends too early.", ex) : ex).ConfigureAwait(false);
                return false;
            }
        }

        private byte[] BufferOf(int index)
        {
            if (!_Buffers.TryGetValue(index, out byte[]? rented))
            {
                rented = ArrayPool<byte>.Shared.Rent(_Layout.ChunkBytes);
                _Buffers[index] = rented;
            }
            return rented;
        }
    }
}
