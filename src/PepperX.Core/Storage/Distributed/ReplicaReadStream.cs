namespace PepperX.Core.Storage.Distributed
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;
    using PepperX.StorageNode.Core;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Models;

    /// <summary>
    /// Bytes of a replicated extent. When a replica fails, also in the middle, the rest comes from another one.
    /// </summary>
    internal sealed class ReplicaReadStream : Stream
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
        /// What the first shard says about the extent. Null when nothing was read.
        /// </summary>
        internal ShardDescription? Description { get; private set; } = null;

        private readonly ExtentShardReader _Reader;
        private readonly HashSet<string> _Failed = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<KeyValuePair<ExtentShard, Exception>> _NotFound = new List<KeyValuePair<ExtentShard, Exception>>();
        private readonly long _End;
        private StoredExtent _Extent;
        private long _Offset;
        private ExtentShard? _Shard = null;
        private ShardContent? _Content = null;
        private Exception? _LastFailure = null;
        private bool _IsReloaded = false;

        private ReplicaReadStream(ExtentShardReader reader, StoredExtent extent, long offset, long count)
        {
            _Reader = reader;
            _Extent = extent;
            _Offset = offset;
            _End = offset + count;
        }

        /// <summary>
        /// Open the stream at the first replica that answers.
        /// </summary>
        internal static async Task<ReplicaReadStream> OpenAsync(ExtentShardReader reader, StoredExtent extent, long offset, long count, CancellationToken token)
        {
            ReplicaReadStream stream = new ReplicaReadStream(reader, extent, offset, count);
            if (count > 0) await stream.MoveOnAsync(token).ConfigureAwait(false);
            return stream;
        }

        /// <inheritdoc />
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int wanted = (int)Math.Min(buffer.Length, _End - _Offset);
            if (wanted <= 0) return 0;
            while (true)
            {
                try
                {
                    int read = await _Content!.Body.ReadAsync(buffer.Slice(0, wanted), cancellationToken).ConfigureAwait(false);
                    if (read == 0) throw new StorageNodeException(StorageNodeErrorEnum.ShardCorrupt, "Shard " + _Shard!.ExtentId + "/" + _Shard.ShardIndex + " ends too early.");
                    _Offset += read;
                    return read;
                }
                catch (Exception ex) when (IsFailure(ex, cancellationToken))
                {
                    await FailAsync(_Shard!, ex).ConfigureAwait(false);
                    await MoveOnAsync(cancellationToken).ConfigureAwait(false);
                }
            }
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

        internal static bool IsFailure(Exception ex, CancellationToken token)
        {
            return !token.IsCancellationRequested && (ex is StorageNodeException || ex is IOException || ex is HttpRequestException || ex is OperationCanceledException || ex is ObjectDisposedException);
        }

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _Content?.Dispose();
                _Content = null;
            }
            base.Dispose(disposing);
        }

        private async Task FailAsync(ExtentShard shard, Exception failure)
        {
            _LastFailure = failure;
            _Failed.Add(KeyOf(shard));
            _Content?.Dispose();
            _Content = null;
            // A shard that is not there may have been replaced meanwhile: the rows tell, once they are loaded again.
            if (failure is StorageNodeException error && error.Error == StorageNodeErrorEnum.NotFound) _NotFound.Add(new KeyValuePair<ExtentShard, Exception>(shard, failure));
            else await _Reader.ReportAsync(shard, failure).ConfigureAwait(false);
        }

        private async Task MoveOnAsync(CancellationToken token)
        {
            while (true)
            {
                List<ExtentShard> candidates = _Reader.Rank(_Extent).FindAll(shard => !_Failed.Contains(KeyOf(shard)));
                while (candidates.Count > 0)
                {
                    ExtentShard first = candidates[0];
                    candidates.RemoveAt(0);
                    int chunkBytes = _Extent.Layout.ChunkBytes;
                    int firstChunk = (int)(_Offset / chunkBytes);
                    int chunkCount = (int)((_End - 1) / chunkBytes) - firstChunk + 1;
                    ShardContent? opened = null;
                    ExtentShard shard = first;
                    try
                    {
                        KeyValuePair<ExtentShard, ShardContent> answer = await _Reader.OpenHedgedAsync(first, candidates.FirstOrDefault(), firstChunk, chunkCount, Description == null, token).ConfigureAwait(false);
                        shard = answer.Key;
                        opened = answer.Value;
                        await SkipAsync(opened.Body, _Offset % chunkBytes, token).ConfigureAwait(false);
                        _Shard = shard;
                        _Content = opened;
                        Description ??= opened.Description;
                        await SettleNotFoundAsync(token).ConfigureAwait(false);
                        return;
                    }
                    catch (Exception ex) when (IsFailure(ex, token))
                    {
                        opened?.Dispose();
                        await FailAsync(shard, ex).ConfigureAwait(false);
                    }
                }

                if (_IsReloaded) throw await _Reader.TooFewAsync(_Extent, 0, _LastFailure, token).ConfigureAwait(false);
                _IsReloaded = true;
                StoredExtent before = _Extent;
                await SettleNotFoundAsync(token).ConfigureAwait(false);
                if (ReferenceEquals(before, _Extent)) await ReloadAsync(token).ConfigureAwait(false);
                if (ExtentShardReader.IsSame(before, _Extent)) throw await _Reader.TooFewAsync(_Extent, 0, _LastFailure, token).ConfigureAwait(false);
            }
        }

        private async Task ReloadAsync(CancellationToken token)
        {
            StoredExtent? fresh = await _Reader.LoadAsync(_Extent.ExtentId, true, token).ConfigureAwait(false);
            if (fresh != null && fresh.Layout.Scheme == ShardSchemeEnum.Replication) _Extent = fresh;
        }

        private async Task SettleNotFoundAsync(CancellationToken token)
        {
            if (_NotFound.Count == 0) return;
            await ReloadAsync(token).ConfigureAwait(false);
            foreach (KeyValuePair<ExtentShard, Exception> item in _NotFound)
            {
                if (_Extent.Shards.Any(shard => shard != null && KeyOf(shard) == KeyOf(item.Key))) await _Reader.ReportAsync(item.Key, item.Value).ConfigureAwait(false);
            }
            _NotFound.Clear();
        }

        private static async Task SkipAsync(Stream body, long count, CancellationToken token)
        {
            if (count == 0) return;
            byte[] waste = new byte[Math.Min(count, 65536)];
            while (count > 0)
            {
                int read = await body.ReadAsync(waste.AsMemory(0, (int)Math.Min(count, waste.Length)), token).ConfigureAwait(false);
                if (read == 0) throw new StorageNodeException(StorageNodeErrorEnum.ShardCorrupt, "The shard ends too early.");
                count -= read;
            }
        }

        private static string KeyOf(ExtentShard shard)
        {
            return shard.Layout.LayoutVersion + "/" + shard.ShardIndex + "/" + shard.Generation;
        }
    }
}
