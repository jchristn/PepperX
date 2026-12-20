namespace PepperX.Core.Storage.Distributed
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.StorageNode.Core.Clients;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Models;
    using SyslogLogging;

    /// <summary>
    /// Compares the files of a storage node with the rows. A file without a row is written down and kept; a row without a file is marked, so that
    /// the shard is repaired.
    /// </summary>
    internal sealed class InventoryComparer
    {
        private const int _RowPage = 2000;
        private readonly TimeSpan _Settled;
        private readonly IMetadataDatabaseDriver _Db;
        private readonly Func<TimeSpan> _Grace;
        private readonly LoggingModule? _Logging;

        internal InventoryComparer(IMetadataDatabaseDriver db, Func<TimeSpan> grace, TimeSpan settled, LoggingModule? logging)
        {
            _Db = db;
            _Grace = grace;
            _Settled = settled;
            _Logging = logging;
        }

        /// <summary>
        /// Compare one storage node.
        /// </summary>
        /// <param name="node">Storage node.</param>
        /// <param name="token">Cancellation token.</param>
        internal async Task CompareAsync(TopologyNode node, CancellationToken token)
        {
            IStorageNodeClient client = node.Link!.Client;
            DateTime started = await _Db.StorageAudit!.ReadTimeAsync(token).ConfigureAwait(false);
            DateTime old = started - _Grace();
            long orphans = 0;
            long missing = 0;
            string? continuation = null;
            string? from = null;
            while (true)
            {
                ShardInventoryPage page = await client.ListInventoryAsync(new ShardInventoryQuery { ContinuationToken = continuation }, token).ConfigureAwait(false);
                string? to = page.EndOfResults || page.Objects.Count == 0 ? null : page.Objects[page.Objects.Count - 1].ExtentId;

                List<ShardInventoryEntry> unknown = await _Db.StorageAudit.FindUnknownAsync(node.Id, page.Objects, token).ConfigureAwait(false);
                unknown = unknown.FindAll(file => file.LastWriteUtc < old);
                orphans += unknown.Count;
                await _Db.StorageAudit.SaveOrphansAsync(node.Id, unknown, token).ConfigureAwait(false);

                missing += await MarkMissingAsync(node, page.Objects, from, to, started - _Settled, token).ConfigureAwait(false);
                if (to == null) break;
                from = to;
                continuation = page.ContinuationToken;
            }
            await _Db.StorageAudit.FinishComparisonAsync(node.Id, node.Row.BootId, started, token).ConfigureAwait(false);
            if (missing > 0) _Logging?.Warn("[InventoryComparer] storage node " + node.Id + " lost " + missing + " shard(s), which will be repaired");
            if (orphans > 0) _Logging?.Warn("[InventoryComparer] storage node " + node.Id + " has " + orphans + " file(s) that no row names. They are kept: GET /v1.0/admin/storage/orphans lists them");
        }

        private async Task<long> MarkMissingAsync(TopologyNode node, List<ShardInventoryEntry> files, string? from, string? to, DateTime settled, CancellationToken token)
        {
            HashSet<ShardId> present = files.Select(file => new ShardId(file.ExtentId, file.ShardIndex, file.Generation)).ToHashSet();
            long missing = 0;
            while (true)
            {
                List<ExtentShard> rows = await _Db.StorageAudit!.ListExpectedAsync(node.Id, from, to, settled, _RowPage, token).ConfigureAwait(false);
                List<ExtentShard> absent = rows.FindAll(row => !present.Contains(new ShardId(row.ExtentId, row.ShardIndex, row.Generation)));
                foreach (ExtentShard[] batch in absent.Chunk(500))
                {
                    // The extents at both ends of a page may go on in the next one, so the storage node is asked about each before it counts as lost.
                    List<ShardVerifyResult> answers = await node.Link!.Client.VerifyAsync(batch.Select(row => new ShardId(row.ExtentId, row.ShardIndex, row.Generation)).ToList(), token).ConfigureAwait(false);
                    foreach (ShardVerifyResult answer in answers)
                    {
                        if (answer.Outcome != ShardVerifyOutcomeEnum.Missing) continue;
                        if (await _Db.Shards!.MarkDamagedAsync(answer.ExtentId, answer.ShardIndex, answer.Generation, ShardStateEnum.Missing, "Its file is not on the storage node.", token).ConfigureAwait(false)) missing++;
                    }
                }
                if (rows.Count < _RowPage) return missing;
                string last = rows[rows.Count - 1].ExtentId;
                // All rows of one extent fit in a page many times over.
                if (last == from) return missing;
                from = last;
            }
        }
    }
}
