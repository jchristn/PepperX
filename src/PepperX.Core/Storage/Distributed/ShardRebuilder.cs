namespace PepperX.Core.Storage.Distributed
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.StorageNode.Core;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Models;
    using SyslogLogging;

    /// <summary>
    /// Finds the rows of <c>extent_shards</c> and <c>system_extents</c> again from what the storage nodes hold: after the database was lost, or
    /// restored from an older copy.
    /// </summary>
    internal sealed class ShardRebuilder
    {
        private const int _BatchExtents = 256;
        private const int _Parallelism = 16;
        private readonly StorageCluster _Cluster;
        private readonly IMetadataDatabaseDriver _Db;
        private readonly LoggingModule? _Logging;

        internal ShardRebuilder(StorageCluster cluster, IMetadataDatabaseDriver db, LoggingModule? logging)
        {
            _Cluster = cluster;
            _Db = db;
            _Logging = logging;
        }

        /// <summary>
        /// Look through every storage node that answers.
        /// </summary>
        internal async Task<StorageRebuildResult> RunAsync(bool mutate, CancellationToken token)
        {
            StorageRebuildResult result = new StorageRebuildResult();
            List<InventoryCursor> cursors = new List<InventoryCursor>();
            foreach (TopologyNode node in _Cluster.Topology.StorageNodes.Values)
            {
                if (node.Row.AdminState == "Retired") continue;
                if (!node.IsReadable) AddProblem(result, "Storage node " + node.Id + " (" + node.Row.Record.Address + ") does not answer. What only it holds is not found.");
                else cursors.Add(new InventoryCursor(node, _Db.StorageAudit!));
            }
            foreach (InventoryCursor cursor in cursors) await cursor.AdvanceAsync(token).ConfigureAwait(false);

            List<List<RebuildFile>> batch = new List<List<RebuildFile>>();
            while (true)
            {
                // Every inventory is in the order of the extents, so the shards of one extent come together.
                string? next = null;
                foreach (InventoryCursor cursor in cursors)
                {
                    if (cursor.Current != null && (next == null || String.CompareOrdinal(cursor.Current.ExtentId, next) < 0)) next = cursor.Current.ExtentId;
                }
                if (next != null)
                {
                    List<RebuildFile> files = new List<RebuildFile>();
                    foreach (InventoryCursor cursor in cursors)
                    {
                        while (cursor.Current != null && cursor.Current.ExtentId == next)
                        {
                            files.Add(new RebuildFile(cursor.Node, cursor.Current));
                            await cursor.AdvanceAsync(token).ConfigureAwait(false);
                        }
                    }
                    batch.Add(files);
                }
                if (batch.Count == _BatchExtents || (next == null && batch.Count > 0))
                {
                    await RunBatchAsync(batch, mutate, result, token).ConfigureAwait(false);
                    batch.Clear();
                }
                if (next == null) break;
            }
            if (result.Extents > 0) _Logging?.Info("[ShardRebuilder] " + (mutate ? "restored the rows of " : "found ") + result.Extents + " extent(s) with " + result.Shards + " shard(s) that the database did not know");
            if (result.Incomplete > 0) _Logging?.Warn("[ShardRebuilder] " + result.Incomplete + " extent(s) have too few shards to be restored. Their files are kept");
            return result;
        }

        private static void AddProblem(StorageRebuildResult result, string text)
        {
            lock (result)
            {
                if (result.Problems.Count < StorageRebuildResult.MaxListed) result.Problems.Add(text);
            }
        }

        private async Task RunBatchAsync(List<List<RebuildFile>> batch, bool mutate, StorageRebuildResult result, CancellationToken token)
        {
            List<ExtentShard> rows = await _Db.Shards!.ReadAsync(batch.ConvertAll(files => files[0].Entry.ExtentId), token, true).ConfigureAwait(false);
            ILookup<string, ExtentShard> known = rows.ToLookup(row => row.ExtentId, StringComparer.Ordinal);
            ParallelOptions options = new ParallelOptions { MaxDegreeOfParallelism = _Parallelism, CancellationToken = token };
            await Parallel.ForEachAsync(batch, options, async (files, ct) => await RebuildAsync(files, known[files[0].Entry.ExtentId].ToList(), mutate, result, ct).ConfigureAwait(false)).ConfigureAwait(false);
        }

        private async Task RebuildAsync(List<RebuildFile> files, List<ExtentShard> known, bool mutate, StorageRebuildResult result, CancellationToken token)
        {
            string extentId = files[0].Entry.ExtentId;
            // A write that goes on owns its files, and so does a deletion.
            if (known.Count > 0 && known.TrueForAll(row => row.State == ShardStateEnum.Pending || row.State == ShardStateEnum.Deleting)) return;
            known = known.FindAll(row => row.State != ShardStateEnum.Pending && row.State != ShardStateEnum.Deleting);

            foreach (RebuildFile file in files)
            {
                try
                {
                    using (ShardContent content = await file.Node.Link!.Client.OpenReadAsync(file.Entry.ToId(), 0, 0, true, token).ConfigureAwait(false))
                    {
                        file.Description = content.Description;
                        file.Trailer = content.Description.ReadTrailer();
                    }
                }
                catch (Exception ex) when (ex is StorageNodeException || ex is IOException || ex is System.Net.Http.HttpRequestException || ex is System.Text.Json.JsonException)
                {
                    // It was deleted since the list was made.
                    if (ex is StorageNodeException error && error.Error == StorageNodeErrorEnum.NotFound) continue;
                    AddProblem(result, "Shard " + file.Entry.ToId() + " on storage node " + file.Node.Id + " cannot be read: " + ex.Message);
                }
            }

            StoredExtent? current = StoredExtent.FromRows(known);
            int best = 0;
            int needed = 0;
            foreach (IGrouping<int, RebuildFile> layout in files.Where(file => file.Description != null).GroupBy(file => file.Description!.Head.LayoutVersion).OrderByDescending(group => group.Key))
            {
                if (current != null && layout.Key < current.Layout.LayoutVersion) break;
                RebuildFile first = layout.First();
                Dictionary<int, RebuildFile> chosen = new Dictionary<int, RebuildFile>();
                foreach (RebuildFile file in layout)
                {
                    int index = file.Entry.ShardIndex;
                    if (!String.Equals(file.Trailer!.ExtentSha256, first.Trailer!.ExtentSha256, StringComparison.OrdinalIgnoreCase)) continue;
                    ExtentShard? row = current != null && current.Layout.LayoutVersion == layout.Key && index < current.Shards.Count ? current.Shards[index] : null;
                    if (row != null && (row.State == ShardStateEnum.Durable ? row.Generation >= file.Entry.Generation : row.Generation > file.Entry.Generation)) continue;
                    if (!chosen.TryGetValue(index, out RebuildFile? other) || file.Entry.Generation > other.Entry.Generation) chosen[index] = file;
                }
                if (chosen.Count == 0) continue;
                int present = chosen.Count;
                if (current != null && current.Layout.LayoutVersion == layout.Key) present += current.Shards.Where((row, index) => row != null && row.State == ShardStateEnum.Durable && !chosen.ContainsKey(index)).Count();
                ShardHead head = first.Description!.Head;
                // Fewer than a write waits for may be what a write left behind that was never confirmed.
                if (present < head.MinWriteShards && !(current != null && current.Layout.LayoutVersion == layout.Key))
                {
                    if (present > best)
                    {
                        best = present;
                        needed = head.MinWriteShards;
                    }
                    continue;
                }
                await AdoptAsync(extentId, head, first.Trailer!, chosen.Values.ToList(), mutate, result, token).ConfigureAwait(false);
                return;
            }
            if (best == 0 || current != null) return;
            AddIncomplete(result);
            AddProblem(result, "Extent " + extentId + " has " + best + " of the " + needed + " shards that a confirmed write has, so it is not restored. Its files are kept.");
        }

        private static void AddIncomplete(StorageRebuildResult result)
        {
            lock (result) result.Incomplete++;
        }

        private async Task AdoptAsync(string extentId, ShardHead head, ShardTrailer trailer, List<RebuildFile> files, bool mutate, StorageRebuildResult result, CancellationToken token)
        {
            ShardLayout layout = new ShardLayout
            {
                PolicyId = head.PolicyId,
                Scheme = head.Scheme,
                LayoutVersion = head.LayoutVersion,
                ShardCount = head.ShardCount,
                DataShards = head.DataShards,
                ParityShards = head.ParityShards,
                MinWriteShards = head.MinWriteShards,
                ChunkBytes = head.ChunkBytes
            };
            SystemExtent? system = null;
            if (!String.IsNullOrEmpty(head.SystemKind))
            {
                int slash = (head.SystemName ?? String.Empty).IndexOf('/');
                if (slash < 0 || !Enum.TryParse(head.SystemKind, out SystemExtentKindEnum kind))
                {
                    AddProblem(result, "Extent " + extentId + " is of the unknown kind '" + head.SystemKind + "'. Its files are kept.");
                    return;
                }
                system = new SystemExtent { Id = extentId, Kind = kind, Scope = head.SystemName!.Substring(0, slash), Name = head.SystemName.Substring(slash + 1), Version = head.SystemVersion, SizeBytes = trailer.ExtentSizeBytes };
            }
            List<ExtentShard> shards = files.ConvertAll(file => new ExtentShard
            {
                ExtentId = extentId,
                ShardIndex = file.Entry.ShardIndex,
                Generation = file.Entry.Generation,
                State = ShardStateEnum.Durable,
                StorageNodeId = file.Node.Id,
                VolumeId = file.Description!.VolumeId,
                Layout = layout,
                ExtentSizeBytes = trailer.ExtentSizeBytes,
                ExtentSha256 = trailer.ExtentSha256,
                SizeBytes = file.Entry.FileSizeBytes,
                BodySha256 = file.Description.BodySha256
            });
            if (mutate && !await _Db.Shards!.AdoptAsync(shards, system, token).ConfigureAwait(false)) return;
            lock (result)
            {
                result.Extents++;
                result.Shards += shards.Count;
                if (!mutate && system == null && result.Found.Count < StorageRebuildResult.MaxListed)
                    result.Found.Add(new StorageRebuildExtent { ExtentId = extentId, Location = head.ContainerId + "/" + extentId, SizeBytes = trailer.ExtentSizeBytes });
            }
        }
    }
}
