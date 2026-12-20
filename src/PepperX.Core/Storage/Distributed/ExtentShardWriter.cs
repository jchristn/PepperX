namespace PepperX.Core.Storage.Distributed
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Security.Cryptography;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using ParityKit;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Serialization;
    using PepperX.Core.Storage.Format;
    using PepperX.Core.Telemetry;
    using PepperX.StorageNode.Core;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Models;
    using SyslogLogging;

    /// <summary>
    /// Writes extents as shards: chooses storage nodes, names every shard in the database, sends all shards at once, and counts how
    /// many are safe.
    /// </summary>
    internal sealed class ExtentShardWriter
    {
        internal const string SystemContainerId = "_system";

        private static readonly TimeSpan _CancelGrace = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan _AvoidedGrace = TimeSpan.FromMilliseconds(50);
        private static readonly TimeSpan _TouchInterval = TimeSpan.FromMinutes(1);
        private static readonly PepperXSerializer _Serializer = new PepperXSerializer();
        private static readonly ConcurrentDictionary<int, ErasureCoder> _Coders = new ConcurrentDictionary<int, ErasureCoder>();
        private readonly StorageCluster _Cluster;
        private readonly IExtentShardMethods _Shards;
        private readonly LoggingModule? _Logging;

        internal ExtentShardWriter(StorageCluster cluster, IExtentShardMethods shards, LoggingModule? logging)
        {
            _Cluster = cluster;
            _Shards = shards;
            _Logging = logging;
        }

        internal static ErasureCoder CoderOf(ShardLayout layout)
        {
            return _Coders.GetOrAdd(layout.DataShards * 1000 + layout.ParityShards, key => new ErasureCoder(key / 1000, key % 1000));
        }

        /// <summary>
        /// Send the shards of an extent. Their rows stay Pending: the caller confirms or swaps them.
        /// </summary>
        /// <exception cref="StorageUnavailableException">Fewer shards than the layout asks for are safe. What landed is given up.</exception>
        internal async Task<ShardWriteOutcome> WriteAsync(ShardWriteRequest request, CancellationToken token)
        {
            ShardLayout layout = request.Layout;
            ErasureCoder? coder = layout.Scheme == ShardSchemeEnum.ErasureCoding ? CoderOf(layout) : null;
            StripeBuffer first = new StripeBuffer(layout);
            StripeBuffer? second = null;
            List<ShardUpload> uploads = new List<ShardUpload>(layout.ShardCount);
            List<Task> naming = new List<Task>();
            bool succeeded = false;
            long started = Stopwatch.GetTimestamp();
            TimeSpan encoding = TimeSpan.Zero;
            TimeSpan sending = TimeSpan.Zero;
            try
            {
                await first.FillAsync(request.Payload, token).ConfigureAwait(false);
                long shardBytes = first.IsFull ? layout.ChunkBytes : first.Length / StripeMath.DataShardsOf(layout) + 1;
                List<TopologyVolume> ranked = ShardPlacement.Rank(request.IsVolatile ? _Cluster.Topology.Writable : _Cluster.Topology.WritableOnDisk, request.ExtentId, request.Level, shardBytes);
                if (ranked.Count < request.Needed) throw TooFew(request, ranked.Count, null);
                Queue<TopologyVolume> candidates = new Queue<TopologyVolume>(ranked.Skip(layout.ShardCount));

                for (int i = 0; i < layout.ShardCount; i++)
                {
                    ShardUpload upload = new ShardUpload(i, coder != null, token);
                    uploads.Add(upload);
                    upload.Volume = i < ranked.Count ? ranked[i] : null;
                    upload.Row = RowOf(request, i, 1, upload.Volume);
                    upload.IsAlive = upload.Volume != null;
                    if (request.IsReplacement) await NameReplacementAsync(request, upload.Row, token).ConfigureAwait(false);
                }
                if (!request.IsReplacement) naming.Add(_Shards.InsertPendingAsync(uploads.ConvertAll(upload => upload.Row), token));

                DistributedStorageTelemetry.RecordWriteStage("plan", Stopwatch.GetElapsedTime(started).TotalSeconds);
                ShardWriteOutcome outcome;
                using (IncrementalHash sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                using (IncrementalHash md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5))
                {
                    long size = 0;
                    int stripes = 0;
                    StripeBuffer current = first;
                    Stopwatch sinceTouch = Stopwatch.StartNew();
                    while (current.Length > 0)
                    {
                        // The next stripe is read while this one is sent. The first one stays in memory until the second is sent, so
                        // that a shard can start over on another storage node.
                        StripeBuffer? next = null;
                        Task reading = Task.CompletedTask;
                        if (current.IsFull)
                        {
                            next = ReferenceEquals(current, first) ? second ??= new StripeBuffer(layout) : first;
                            reading = next.FillAsync(request.Payload, token);
                        }
                        try
                        {
                            if (request.Limiter != null) await request.Limiter.WaitAsync((long)current.Length * layout.ShardCount / StripeMath.DataShardsOf(layout), token).ConfigureAwait(false);
                            long mark = Stopwatch.GetTimestamp();
                            current.Encode(coder);
                            encoding += Stopwatch.GetElapsedTime(mark);
                            foreach (ShardUpload upload in uploads)
                            {
                                if (upload.IsAlive) upload.Current = SendAsync(request, upload, current, stripes == 0, candidates, naming, token);
                            }
                            sha256.AppendData(current.Data.Span);
                            md5.AppendData(current.Data.Span);
                            foreach (ShardUpload upload in uploads)
                            {
                                ReadOnlyMemory<byte> chunk = current.ChunkOf(upload.Index);
                                upload.BodyBytes += chunk.Length;
                                upload.Hash?.AppendData(chunk.Span);
                            }
                            mark = Stopwatch.GetTimestamp();
                            await SettleAsync(request, uploads, current, token).ConfigureAwait(false);
                            sending += Stopwatch.GetElapsedTime(mark);
                        }
                        finally
                        {
                            await reading.ConfigureAwait(false);
                        }
                        size += current.Length;
                        stripes++;
                        if (next == null || next.Length == 0) break;
                        current = next;
                        if (sinceTouch.Elapsed > _TouchInterval)
                        {
                            sinceTouch.Restart();
                            await _Shards.TouchAsync(request.ExtentId, token).ConfigureAwait(false);
                        }
                    }

                    request.Header.SizeBytes = size;
                    request.Header.Sha256 = Convert.ToHexStringLower(sha256.GetHashAndReset());
                    request.Header.Md5 = Convert.ToHexStringLower(md5.GetHashAndReset());
                    long finishing = Stopwatch.GetTimestamp();
                    outcome = await FinishAsync(request, uploads, first, stripes, candidates, naming, token).ConfigureAwait(false);
                    DistributedStorageTelemetry.RecordWriteStage("encode", encoding.TotalSeconds);
                    DistributedStorageTelemetry.RecordWriteStage("shards", sending.TotalSeconds);
                    DistributedStorageTelemetry.RecordWriteStage("finish", Stopwatch.GetElapsedTime(finishing).TotalSeconds);
                }
                DistributedStorageTelemetry.CountWrite(layout.Scheme.ToString(), uploads.TrueForAll(upload => upload.IsComplete) ? "full" : "degraded");
                succeeded = true;
                return outcome;
            }
            catch (StorageUnavailableException)
            {
                DistributedStorageTelemetry.CountWrite(layout.Scheme.ToString(), "refused");
                throw;
            }
            finally
            {
                foreach (ShardUpload upload in uploads)
                {
                    if (!upload.IsComplete) await upload.Stop.CancelAsync().ConfigureAwait(false);
                    await upload.CloseAsync().ConfigureAwait(false);
                    upload.Dispose();
                }
                first.Dispose();
                second?.Dispose();
                if (!succeeded) await GiveUpAsync(uploads, naming).ConfigureAwait(false);
            }
        }

        private async Task<ShardWriteOutcome> FinishAsync(ShardWriteRequest request, List<ShardUpload> uploads, StripeBuffer first, int stripes, Queue<TopologyVolume> candidates, List<Task> naming, CancellationToken token)
        {
            ExtentHeader header = request.Header;
            header.FormatVersion = header.ValueType == ValueTypeEnum.String ? ExtentFormatConstants.StringFormatVersion : ExtentFormatConstants.FormatVersion;
            ShardTrailer trailer = new ShardTrailer { ExtentSizeBytes = header.SizeBytes, ExtentSha256 = header.Sha256, ExtentMd5 = header.Md5 ?? String.Empty };
            using (JsonDocument json = JsonDocument.Parse(_Serializer.SerializeJson(header, false) ?? "{}"))
            {
                trailer.Header = json.RootElement.Clone();
            }
            byte[] trailerJson = StorageNodeJson.Serialize(trailer);

            foreach (ShardUpload upload in uploads)
            {
                upload.BodySha256 = upload.Hash == null ? header.Sha256 : Convert.ToHexStringLower(upload.Hash.GetHashAndReset());
                if (upload.IsAlive) upload.Current = CompleteAsync(request, upload, first, stripes, trailerJson, candidates, naming, token);
            }
            await SettleAsync(request, uploads, first, token).ConfigureAwait(false);
            await Task.WhenAll(naming).ConfigureAwait(false);

            int safe = uploads.Count(upload => upload.IsComplete);
            if (safe < request.Needed) throw TooFew(request, safe, uploads);

            ShardWriteOutcome outcome = new ShardWriteOutcome { Layout = request.Layout, Md5 = header.Md5 ?? String.Empty };
            outcome.Confirmation.ExtentId = request.ExtentId;
            outcome.Confirmation.ExtentSizeBytes = header.SizeBytes;
            outcome.Confirmation.ExtentSha256 = header.Sha256;
            foreach (ShardUpload upload in uploads)
            {
                ShardResult result = upload.ToResult();
                outcome.Confirmation.Shards.Add(result);
                upload.Row.State = result.State;
                upload.Row.SizeBytes = result.SizeBytes;
                upload.Row.BodySha256 = result.BodySha256;
                upload.Row.ExtentSizeBytes = header.SizeBytes;
                upload.Row.ExtentSha256 = header.Sha256;
                outcome.Rows.Add(upload.Row);
                foreach (ExtentShard abandoned in upload.Abandoned)
                {
                    outcome.Confirmation.Shards.Add(new ShardResult { ShardIndex = abandoned.ShardIndex, Generation = abandoned.Generation, State = ShardStateEnum.Deleting });
                }
            }
            return outcome;
        }

        internal static StorageUnavailableException TooFew(ShardWriteRequest request, int count, List<ShardUpload>? uploads)
        {
            string level = request.Level == FailureDomainLevelEnum.Zone ? "zones" : request.Level == FailureDomainLevelEnum.Rack ? "racks" : "hosts";
            string? reason = uploads?.Find(upload => upload.Error != null)?.Error;
            return new StorageUnavailableException("Cannot write: policy '" + request.PolicyName + "' needs " + request.Needed + " " + level + " to accept the write, and only " + count
                + (count == 1 ? " is" : " are") + " available. Nothing was stored. Retry, and check GET /v1.0/admin/storage/health." + (reason == null ? String.Empty : " The first failure: " + reason));
        }

        private async Task GiveUpAsync(List<ShardUpload> uploads, List<Task> naming)
        {
            try
            {
                await Task.WhenAll(naming).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Rows that were never written need no cleaning up, and the others are found below or by the janitor.
                _Logging?.Debug("[ExtentShardWriter] naming shards failed: " + ex.Message);
            }
            List<ExtentShard> rows = new List<ExtentShard>();
            foreach (ShardUpload upload in uploads)
            {
                rows.AddRange(upload.Abandoned);
                rows.Add(upload.Row);
            }
            try
            {
                await _Shards.ReleasePendingAsync(rows, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _Logging?.Debug("[ExtentShardWriter] could not give up the shards of a failed write, the janitor will: " + ex.Message);
            }
        }

        private static ExtentShard RowOf(ShardWriteRequest request, int index, int generation, TopologyVolume? volume)
        {
            ExtentShard row = new ExtentShard { ExtentId = request.ExtentId, ShardIndex = index, Generation = generation, StorageNodeId = volume?.Node.Id, VolumeId = volume?.Id, Layout = request.Layout };
            if (request.IsReplacement)
            {
                // Known before the first byte, and not written again when the rows are swapped.
                row.ExtentSizeBytes = request.Header.SizeBytes;
                row.ExtentSha256 = request.Header.Sha256;
            }
            return row;
        }

        private async Task NameReplacementAsync(ShardWriteRequest request, ExtentShard row, CancellationToken token)
        {
            if (!await _Shards.InsertReplacementAsync(row, token).ConfigureAwait(false))
                throw new StorageUnavailableException("Extent '" + request.ExtentId + "' was deleted while it was rewritten.");
        }

        private static ShardHead HeadOf(ShardWriteRequest request, ShardUpload upload, string writerNodeId)
        {
            return new ShardHead
            {
                ExtentId = request.ExtentId,
                ContainerId = request.ContainerId,
                ShardIndex = upload.Index,
                ShardCount = request.Layout.ShardCount,
                Generation = upload.Row.Generation,
                LayoutVersion = request.Layout.LayoutVersion,
                PolicyId = request.Layout.PolicyId,
                Scheme = request.Layout.Scheme,
                DataShards = request.Layout.DataShards,
                ParityShards = request.Layout.ParityShards,
                MinWriteShards = request.Layout.MinWriteShards,
                ChunkBytes = request.Layout.ChunkBytes,
                WriterNodeId = writerNodeId,
                SystemKind = request.System?.Kind.ToString(),
                SystemName = request.System == null ? null : request.System.Scope + "/" + request.System.Name,
                SystemVersion = request.System?.Version ?? 0
            };
        }

        // Sends one chunk. The shard goes to another storage node when this one fails and the first chunk is all that it has.
        private async Task SendAsync(ShardWriteRequest request, ShardUpload upload, StripeBuffer stripe, bool isFirst, Queue<TopologyVolume> candidates, List<Task> naming, CancellationToken token)
        {
            while (upload.IsAlive)
            {
                try
                {
                    upload.Writer ??= await upload.Volume!.Node.Link!.Client.OpenWriteAsync(HeadOf(request, upload, _Cluster.ControllerId), upload.Volume.Id, request.DeferFlush, upload.Stop.Token).ConfigureAwait(false);
                    await upload.Writer.WriteChunkAsync(stripe.ChunkOf(upload.Index), stripe.Crc32COf(upload.Index), upload.Stop.Token).ConfigureAwait(false);
                    return;
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    if (!await MoveOnAsync(request, upload, ex, isFirst, candidates, naming, token).ConfigureAwait(false)) return;
                }
            }
        }

        private async Task CompleteAsync(ShardWriteRequest request, ShardUpload upload, StripeBuffer first, int stripes, ReadOnlyMemory<byte> trailer, Queue<TopologyVolume> candidates, List<Task> naming, CancellationToken token)
        {
            while (upload.IsAlive)
            {
                try
                {
                    if (upload.Writer == null)
                    {
                        upload.Writer = await upload.Volume!.Node.Link!.Client.OpenWriteAsync(HeadOf(request, upload, _Cluster.ControllerId), upload.Volume.Id, request.DeferFlush, upload.Stop.Token).ConfigureAwait(false);
                        if (stripes > 0) await upload.Writer.WriteChunkAsync(first.ChunkOf(upload.Index), first.Crc32COf(upload.Index), upload.Stop.Token).ConfigureAwait(false);
                    }
                    ShardWriteResult result = await upload.Writer.CompleteAsync(trailer, upload.Stop.Token).ConfigureAwait(false);
                    if (result.BodySizeBytes != upload.BodyBytes || !String.Equals(result.BodySha256, upload.BodySha256, StringComparison.OrdinalIgnoreCase))
                        throw new StorageNodeException(StorageNodeErrorEnum.ChecksumMismatch, "Storage node " + upload.Volume!.Node.Id + " stored other bytes than it was sent.");
                    upload.IsComplete = true;
                    upload.Volume!.Node.Link!.Succeeded(null);
                    return;
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    if (!await MoveOnAsync(request, upload, ex, stripes <= 1, candidates, naming, token).ConfigureAwait(false)) return;
                }
            }
        }

        private async Task<bool> MoveOnAsync(ShardWriteRequest request, ShardUpload upload, Exception failure, bool canStartOver, Queue<TopologyVolume> candidates, List<Task> naming, CancellationToken token)
        {
            string nodeId = upload.Volume!.Node.Id;
            upload.Error = failure is OperationCanceledException ? "Storage node " + nodeId + " took too long." : failure.Message;
            if ((failure is OperationCanceledException && !upload.IsCutShort) || (failure is StorageNodeException error && error.Error == StorageNodeErrorEnum.Unavailable)) upload.Volume.Node.Link!.Failed();
            _Logging?.Debug("[ExtentShardWriter] shard " + upload.Index + " of " + request.ExtentId + " did not land on " + nodeId + ": " + upload.Error);
            await upload.CloseAsync().ConfigureAwait(false);

            TopologyVolume? next = null;
            if (canStartOver && !upload.Stop.IsCancellationRequested)
            {
                lock (candidates)
                {
                    if (candidates.Count > 0) next = candidates.Dequeue();
                }
            }
            if (next == null)
            {
                upload.IsAlive = false;
                return false;
            }

            DistributedStorageTelemetry.CountWriteRetry();
            upload.Abandoned.Add(upload.Row);
            upload.Volume = next;
            upload.Row = RowOf(request, upload.Index, upload.Row.Generation + 1, next);
            if (request.IsReplacement) await NameReplacementAsync(request, upload.Row, token).ConfigureAwait(false);
            else
            {
                Task named = _Shards.InsertPendingAsync(new ExtentShard[] { upload.Row }, token);
                lock (naming) naming.Add(named);
            }
            return true;
        }

        // Waits for every shard while the write makes progress, and only a little longer once enough of them are through.
        private async Task SettleAsync(ShardWriteRequest request, List<ShardUpload> uploads, StripeBuffer stripe, CancellationToken token)
        {
            Task all = Task.WhenAll(uploads.ConvertAll(upload => upload.Current));
            if (!all.IsCompleted) await WaitAsync(request, uploads, all, token).ConfigureAwait(false);
            if (!all.IsCompleted)
            {
                foreach (ShardUpload upload in uploads)
                {
                    if (!upload.Current.IsCompleted) await upload.Stop.CancelAsync().ConfigureAwait(false);
                }
                try
                {
                    await all.WaitAsync(_CancelGrace, token).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    stripe.Hold();
                    foreach (ShardUpload upload in uploads)
                    {
                        if (upload.Current.IsCompleted) continue;
                        upload.IsAlive = false;
                        upload.Error ??= "Storage node " + upload.Volume?.Node.Id + " took too long.";
                    }
                }
            }
            token.ThrowIfCancellationRequested();
            if (all.IsCompleted) await all.ConfigureAwait(false);
            int alive = uploads.Count(upload => upload.IsAlive);
            if (alive < request.Needed) throw TooFew(request, alive, uploads);
        }

        private async Task WaitAsync(ShardWriteRequest request, List<ShardUpload> uploads, Task all, CancellationToken token)
        {
            TimeSpan limit = TimeSpan.FromMilliseconds(_Cluster.Settings.WriteTimeoutMs);
            TimeSpan grace = TimeSpan.FromMilliseconds(Math.Clamp(_Cluster.Settings.WriteTimeoutMs / 10, 200, 3000));
            long started = Stopwatch.GetTimestamp();
            using (CancellationTokenSource timer = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                try
                {
                    while (!all.IsCompleted)
                    {
                        // Listed before anything is counted: an upload that finishes in between is still in the list and
                        // ends the wait at once. Listed afterwards it would be in neither, and only the time limit would end it.
                        List<Task> open = uploads.ConvertAll(upload => upload.Current).FindAll(task => !task.IsCompleted);
                        if (uploads.Count(upload => upload.IsAlive && upload.Current.IsCompletedSuccessfully) >= request.Needed)
                        {
                            // Nothing more is expected of a storage node that just failed to answer. Without this, every write waits for it
                            // until the controllers agree that it is down. It still gets its chance, and being late does not count against it.
                            List<ShardUpload> late = uploads.FindAll(upload => upload.IsAlive && !upload.Current.IsCompleted);
                            if (late.Count > 0 && late.TrueForAll(upload => upload.Volume?.Node.Link?.IsAvoided == true))
                            {
                                foreach (ShardUpload upload in late) upload.IsCutShort = true;
                                if (grace > _AvoidedGrace) grace = _AvoidedGrace;
                            }
                            TimeSpan left = limit - Stopwatch.GetElapsedTime(started);
                            await Task.WhenAny(all, Task.Delay(left < grace ? left < TimeSpan.Zero ? TimeSpan.Zero : left : grace, timer.Token)).ConfigureAwait(false);
                            return;
                        }
                        TimeSpan remaining = limit - Stopwatch.GetElapsedTime(started);
                        if (remaining <= TimeSpan.Zero) return;
                        open.Add(Task.Delay(remaining, timer.Token));
                        await Task.WhenAny(open).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                    }
                }
                finally
                {
                    await timer.CancelAsync().ConfigureAwait(false);
                }
            }
        }
    }
}
