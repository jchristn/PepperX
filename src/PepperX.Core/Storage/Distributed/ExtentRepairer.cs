namespace PepperX.Core.Storage.Distributed
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.StorageNode.Core;
    using PepperX.StorageNode.Core.Clients;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Format;
    using PepperX.StorageNode.Core.Models;
    using SyslogLogging;

    /// <summary>
    /// Brings the shards of one extent to where they should be: rebuilds lost ones, and moves those that have to leave a volume.
    /// The old shard stays readable until the new one is complete and the rows name it.
    /// </summary>
    internal sealed class ExtentRepairer
    {
        private static readonly TimeSpan _TouchInterval = TimeSpan.FromMinutes(1);
        private readonly StorageCluster _Cluster;
        private readonly IExtentShardMethods _Shards;
        private readonly ExtentShardReader _Reader;
        private readonly LoggingModule? _Logging;

        internal ExtentRepairer(StorageCluster cluster, IExtentShardMethods shards, ExtentShardReader reader, LoggingModule? logging)
        {
            _Cluster = cluster;
            _Shards = shards;
            _Reader = reader;
            _Logging = logging;
        }

        /// <summary>
        /// Put back every shard that is lost, and move every shard that is on a volume being drained.
        /// </summary>
        /// <exception cref="StorageUnavailableException">Not everything could be done now. What could be, is done.</exception>
        internal async Task RestoreAsync(string extentId, ByteRateLimiter limiter, CancellationToken token, bool? isVolatile = null)
        {
            StoredExtent? extent = await _Reader.LoadAsync(extentId, true, token).ConfigureAwait(false);
            if (extent == null) return;
            StorageTopology topology = _Cluster.Topology;
            FailureDomainLevelEnum level = LevelOf(topology, extent.Layout);

            // Only an extent that may live in RAM was ever put there.
            bool mayUseRam = isVolatile ?? extent.Shards.Any(shard => shard != null && topology.Volumes.TryGetValue(shard.VolumeId ?? String.Empty, out TopologyVolume? place) && place.IsInRam);
            HashSet<string> used = new HashSet<string>(StringComparer.Ordinal);
            List<int> lost = new List<int>();
            List<int> leaving = new List<int>();
            List<int> crowded = new List<int>();
            for (int i = 0; i < extent.Shards.Count; i++)
            {
                TopologyVolume? volume = null;
                ExtentShard? shard = extent.Shards[i];
                if (shard != null && shard.State == ShardStateEnum.Durable) topology.Volumes.TryGetValue(shard.VolumeId ?? String.Empty, out volume);
                if (volume == null || IsLost(volume)) lost.Add(i);
                else if (IsLeaving(volume) || (volume.IsInRam && !mayUseRam)) leaving.Add(i);
                else if (!used.Add(volume.Node.DomainOf(level))) crowded.Add(i);
            }
            if (lost.Count + leaving.Count + crowded.Count == 0) return;

            long bytes = StripeMath.BodyLengthOf(extent.Layout, extent.SizeBytes, 0);
            Queue<TopologyVolume> places = new Queue<TopologyVolume>(ShardPlacement.Rank(mayUseRam ? topology.Writable : topology.WritableOnDisk, extentId, level, bytes, used));
            int wanted = lost.Count + leaving.Count;
            int found = places.Count;

            Dictionary<int, TopologyVolume> rebuilt = new Dictionary<int, TopologyVolume>();
            foreach (int index in lost)
            {
                if (places.Count > 0) rebuilt[index] = places.Dequeue();
            }
            if (rebuilt.Count > 0)
            {
                if (extent.Layout.Scheme == ShardSchemeEnum.ErasureCoding) await RebuildAsync(extent, rebuilt, limiter, token).ConfigureAwait(false);
                else
                {
                    foreach (KeyValuePair<int, TopologyVolume> item in rebuilt) await CopyAsync(extent, item.Key, null, item.Value, limiter, token).ConfigureAwait(false);
                }
            }
            foreach (int index in leaving.Concat(crowded))
            {
                if (places.Count > 0) await CopyAsync(extent, index, extent.Shards[index], places.Dequeue(), limiter, token).ConfigureAwait(false);
            }

            if (found >= wanted) return;
            string name = topology.Policies.TryGetValue(extent.Layout.PolicyId, out ProtectionPolicy? policy) ? policy.Name : extent.Layout.PolicyId;
            int available = topology.CountDomains(level, null, !mayUseRam);
            if (available >= extent.Layout.ShardCount)
                throw new InsufficientStorageException("Extent '" + extentId + "' needs " + bytes + " bytes on each of " + wanted + " more " + NameOf(level) + ", and only " + found + " have them free. Add storage nodes or free space.");
            throw new PolicyUnsatisfiableException("Policy '" + name + "' keeps " + extent.Layout.ShardCount + " shards on different " + NameOf(level) + ", but only " + available + (available == 1 ? " is" : " are") + " healthy and active. Add "
                + (extent.Layout.ShardCount - available) + " storage node(s) on other " + NameOf(level) + ".", PolicyUnsatisfiableException.ContextOf(name, level, extent.Layout.ShardCount, available));
        }

        /// <summary>
        /// Move one shard from a volume to another.
        /// </summary>
        /// <returns>False when the shard is no longer there, or its place is taken by another shard of the extent.</returns>
        internal async Task<bool> MoveAsync(string extentId, int index, string sourceVolumeId, string destinationVolumeId, ByteRateLimiter limiter, CancellationToken token)
        {
            StoredExtent? extent = await _Reader.LoadAsync(extentId, true, token).ConfigureAwait(false);
            ExtentShard? shard = extent != null && index < extent.Shards.Count ? extent.Shards[index] : null;
            if (extent == null || shard == null || shard.State != ShardStateEnum.Durable || shard.VolumeId != sourceVolumeId) return false;
            StorageTopology topology = _Cluster.Topology;
            if (!topology.Volumes.TryGetValue(destinationVolumeId, out TopologyVolume? destination) || !destination.IsWritable)
                throw new StorageUnavailableException("Volume " + destinationVolumeId + " takes no shards now.");
            FailureDomainLevelEnum level = LevelOf(topology, extent.Layout);
            foreach (ExtentShard? other in extent.Shards)
            {
                if (other == null || other.ShardIndex == index || other.State != ShardStateEnum.Durable) continue;
                if (topology.Volumes.TryGetValue(other.VolumeId ?? String.Empty, out TopologyVolume? volume) && volume.Node.DomainOf(level) == destination.Node.DomainOf(level)) return false;
            }
            await CopyAsync(extent, index, shard, destination, limiter, token).ConfigureAwait(false);
            return true;
        }

        internal static FailureDomainLevelEnum LevelOf(StorageTopology topology, ShardLayout layout)
        {
            return topology.Policies.TryGetValue(layout.PolicyId, out ProtectionPolicy? policy) ? policy.FailureDomainLevel : FailureDomainLevelEnum.Host;
        }

        internal static string NameOf(FailureDomainLevelEnum level)
        {
            return level == FailureDomainLevelEnum.Zone ? "zones" : level == FailureDomainLevelEnum.Rack ? "racks" : "hosts";
        }

        // A storage node that is down may come back, so its shards count as lost only once its repair has started.
        private static bool IsLost(TopologyVolume volume)
        {
            return volume.Record.Health == VolumeHealthEnum.Failed || volume.Record.State == StorageVolumeStateEnum.Retired || volume.Node.Row.AdminState == "Retired"
                || (volume.Node.Row.Health == "Down" && volume.Node.Row.Record.RepairStartedUtc.HasValue);
        }

        private static bool IsLeaving(TopologyVolume volume)
        {
            return volume.Record.State != StorageVolumeStateEnum.Active || volume.Node.Row.AdminState != "Active";
        }

        // Copies a whole shard. With replication any shard will do as the source, because all are the same.
        private async Task CopyAsync(StoredExtent extent, int index, ExtentShard? only, TopologyVolume destination, ByteRateLimiter limiter, CancellationToken token)
        {
            List<ExtentShard> sources = _Reader.Rank(extent);
            if (extent.Layout.Scheme == ShardSchemeEnum.ErasureCoding) sources = sources.FindAll(shard => only != null && shard.ShardIndex == only.ShardIndex);
            Exception? failure = null;
            foreach (ExtentShard source in sources)
            {
                try
                {
                    using (ProgressLimit limit = new ProgressLimit(_Cluster.Settings.WriteTimeoutMs, token))
                    using (ShardContent content = await _Reader.OpenAsync(source, 0, StripeMath.StripeCountOf(extent.Layout, extent.SizeBytes), true, limit.Token).ConfigureAwait(false))
                    {
                        Dictionary<int, TopologyVolume> places = new Dictionary<int, TopologyVolume> { [index] = destination };
                        await StoreAsync(extent, places, content.Description, limit, limiter, async (stripe, buffers) =>
                        {
                            int length = StripeMath.ChunkLengthOf(extent.Layout, extent.SizeBytes, stripe, source.ShardIndex);
                            await content.Body.ReadExactlyAsync(buffers[0].AsMemory(0, length), limit.Token).ConfigureAwait(false);
                        }, token).ConfigureAwait(false);
                        return;
                    }
                }
                catch (Exception ex) when (ReplicaReadStream.IsFailure(ex, token))
                {
                    failure = ex;
                    await _Reader.ReportAsync(source, ex).ConfigureAwait(false);
                }
            }
            throw await _Reader.TooFewAsync(extent, 0, failure, token).ConfigureAwait(false);
        }

        // Computes lost shards from as many others as there are data shards, one stripe at a time.
        private async Task RebuildAsync(StoredExtent extent, Dictionary<int, TopologyVolume> places, ByteRateLimiter limiter, CancellationToken token)
        {
            ShardLayout layout = extent.Layout;
            int stripes = StripeMath.StripeCountOf(layout, extent.SizeBytes);
            List<ExtentShard> sources = _Reader.Rank(extent).FindAll(shard => !places.ContainsKey(shard.ShardIndex)).Take(layout.DataShards).ToList();
            if (sources.Count < layout.DataShards) throw await _Reader.TooFewAsync(extent, sources.Count, null, token).ConfigureAwait(false);

            List<ShardContent> opened = new List<ShardContent>();
            List<byte[]> read = sources.ConvertAll(source => new byte[layout.ChunkBytes]);
            List<int> lost = places.Keys.Order().ToList();
            ExtentShard current = sources[0];
            try
            {
                using (ProgressLimit limit = new ProgressLimit(_Cluster.Settings.WriteTimeoutMs, token))
                {
                    foreach (ExtentShard source in sources)
                    {
                        current = source;
                        opened.Add(await _Reader.OpenAsync(source, 0, stripes, opened.Count == 0, limit.Token).ConfigureAwait(false));
                    }
                    await StoreAsync(extent, places, opened[0].Description, limit, limiter, async (stripe, buffers) =>
                    {
                        int length = StripeMath.ChunkLengthOf(layout, extent.SizeBytes, stripe, layout.DataShards);
                        for (int i = 0; i < sources.Count; i++)
                        {
                            current = sources[i];
                            int stored = StripeMath.ChunkLengthOf(layout, extent.SizeBytes, stripe, sources[i].ShardIndex);
                            await opened[i].Body.ReadExactlyAsync(read[i].AsMemory(0, stored), limit.Token).ConfigureAwait(false);
                            read[i].AsSpan(stored, length - stored).Clear();
                        }
                        ExtentShardWriter.CoderOf(layout).Recover(sources.ConvertAll(source => source.ShardIndex), read.ConvertAll(chunk => (ReadOnlyMemory<byte>)chunk.AsMemory(0, length)), lost,
                            buffers.ConvertAll(buffer => buffer.AsMemory(0, length)));
                    }, token).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ReplicaReadStream.IsFailure(ex, token))
            {
                // The next attempt takes another source, once this one is marked.
                await _Reader.ReportAsync(current, ex).ConfigureAwait(false);
                throw await _Reader.TooFewAsync(extent, sources.Count - 1, ex, token).ConfigureAwait(false);
            }
            finally
            {
                foreach (ShardContent content in opened) content.Dispose();
            }
        }

        // Writes shards whose chunks the caller fills in, checks their digests, and swaps the rows.
        private async Task StoreAsync(StoredExtent extent, Dictionary<int, TopologyVolume> places, ShardDescription like, ProgressLimit limit, ByteRateLimiter limiter, Func<int, List<byte[]>, Task> fill, CancellationToken token)
        {
            ShardLayout layout = extent.Layout;
            List<int> indexes = places.Keys.Order().ToList();
            List<ExtentShard> rows = new List<ExtentShard>();
            List<IShardWriter> writers = new List<IShardWriter>();
            List<IncrementalHash> hashes = indexes.ConvertAll(index => IncrementalHash.CreateHash(HashAlgorithmName.SHA256));
            List<byte[]> buffers = indexes.ConvertAll(index => new byte[layout.ChunkBytes]);
            bool succeeded = false;
            try
            {
                foreach (int index in indexes)
                {
                    TopologyVolume volume = places[index];
                    ExtentShard row = new ExtentShard
                    {
                        ExtentId = extent.ExtentId,
                        ShardIndex = index,
                        StorageNodeId = volume.Node.Id,
                        VolumeId = volume.Id,
                        Layout = layout,
                        ExtentSizeBytes = extent.SizeBytes,
                        ExtentSha256 = extent.Sha256
                    };
                    // The extent was deleted meanwhile: there is nothing left to protect.
                    if (!await _Shards.InsertReplacementAsync(row, token).ConfigureAwait(false)) return;
                    rows.Add(row);
                }
                try
                {
                    for (int i = 0; i < indexes.Count; i++)
                        writers.Add(await places[indexes[i]].Node.Link!.Client.OpenWriteAsync(HeadOf(like.Head, rows[i]), places[indexes[i]].Id, false, limit.Token).ConfigureAwait(false));
                    await SendAsync(extent, rows, writers, hashes, buffers, like, limit, limiter, fill, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is OperationCanceledException && !token.IsCancellationRequested)
                {
                    throw new StorageNodeException(StorageNodeErrorEnum.Unavailable, "A storage node made no progress for " + _Cluster.Settings.WriteTimeoutMs + " ms.", ex);
                }

                List<ShardSwap> swaps = new List<ShardSwap>();
                foreach (ExtentShard row in rows)
                {
                    ExtentShard? old = extent.Shards[row.ShardIndex];
                    swaps.Add(new ShardSwap { ShardIndex = row.ShardIndex, Generation = row.Generation, SizeBytes = row.SizeBytes, BodySha256 = row.BodySha256, OldGeneration = old?.Generation, OldState = old?.State ?? ShardStateEnum.Durable });
                }
                succeeded = await _Shards.SwapAsync(extent.ExtentId, swaps, false, token).ConfigureAwait(false);
                _Reader.Forget(extent.ExtentId);
                if (!succeeded) _Logging?.Debug("[ExtentRepairer] extent " + extent.ExtentId + " changed while its shards were written, so they are not used");
            }
            finally
            {
                foreach (IShardWriter writer in writers) await writer.DisposeAsync().ConfigureAwait(false);
                foreach (IncrementalHash hash in hashes) hash.Dispose();
                if (!succeeded && rows.Count > 0) await _Shards.ReleasePendingAsync(rows, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private async Task SendAsync(StoredExtent extent, List<ExtentShard> rows, List<IShardWriter> writers, List<IncrementalHash> hashes, List<byte[]> buffers, ShardDescription like, ProgressLimit limit,
            ByteRateLimiter limiter, Func<int, List<byte[]>, Task> fill, CancellationToken token)
        {
            int stripes = StripeMath.StripeCountOf(extent.Layout, extent.SizeBytes);
            DateTime touched = DateTime.UtcNow;
            for (int stripe = 0; stripe < stripes; stripe++)
            {
                int[] lengths = rows.Select(row => StripeMath.ChunkLengthOf(extent.Layout, extent.SizeBytes, stripe, row.ShardIndex)).ToArray();
                await limiter.WaitAsync(lengths.Sum(), token).ConfigureAwait(false);
                limit.Progressed();
                await fill(stripe, buffers).ConfigureAwait(false);
                for (int i = 0; i < rows.Count; i++)
                {
                    ReadOnlyMemory<byte> chunk = buffers[i].AsMemory(0, lengths[i]);
                    hashes[i].AppendData(chunk.Span);
                    await writers[i].WriteChunkAsync(chunk, Crc32C.Compute(chunk.Span), limit.Token).ConfigureAwait(false);
                }
                limit.Progressed();
                if (DateTime.UtcNow - touched < _TouchInterval) continue;
                touched = DateTime.UtcNow;
                await _Shards.TouchAsync(extent.ExtentId, token).ConfigureAwait(false);
            }

            for (int i = 0; i < rows.Count; i++)
            {
                ShardWriteResult result = await writers[i].CompleteAsync(like.TrailerJson, limit.Token).ConfigureAwait(false);
                limit.Progressed();
                string digest = Convert.ToHexStringLower(hashes[i].GetHashAndReset());
                if (!String.Equals(result.BodySha256, digest, StringComparison.OrdinalIgnoreCase)) throw new StorageNodeException(StorageNodeErrorEnum.ChecksumMismatch, "Storage node " + rows[i].StorageNodeId + " stored other bytes than it was sent.");
                // The digest of each shard is known since the extent was written, so a wrong rebuild can never take a place.
                string? expected = extent.Shards[rows[i].ShardIndex]?.BodySha256;
                if (expected != null && !String.Equals(expected, digest, StringComparison.OrdinalIgnoreCase))
                    throw new ExtentCorruptException("Shard " + rows[i].ShardIndex + " of extent '" + extent.ExtentId + "' came out as " + digest + ", and should be " + expected + ".");
                rows[i].SizeBytes = result.BodySizeBytes;
                rows[i].BodySha256 = digest;
            }
        }

        private ShardHead HeadOf(ShardHead like, ExtentShard row)
        {
            return new ShardHead
            {
                ExtentId = like.ExtentId,
                ContainerId = like.ContainerId,
                ShardIndex = row.ShardIndex,
                ShardCount = row.Layout.ShardCount,
                Generation = row.Generation,
                LayoutVersion = row.Layout.LayoutVersion,
                PolicyId = row.Layout.PolicyId,
                Scheme = row.Layout.Scheme,
                DataShards = row.Layout.DataShards,
                ParityShards = row.Layout.ParityShards,
                MinWriteShards = row.Layout.MinWriteShards,
                ChunkBytes = row.Layout.ChunkBytes,
                WriterNodeId = _Cluster.ControllerId,
                SystemKind = like.SystemKind,
                SystemName = like.SystemName,
                SystemVersion = like.SystemVersion
            };
        }
    }
}
