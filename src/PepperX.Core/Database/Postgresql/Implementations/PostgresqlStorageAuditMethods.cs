namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Models;
    using PepperX.StorageNode.Core.Models;

    /// <summary>
    /// PostgreSQL implementation of the comparison of storage nodes with the rows, and of the protection summary.
    /// </summary>
    public class PostgresqlStorageAuditMethods : IStorageAuditMethods
    {
        #region Private-Members

        private const string _OrphanColumns = "storage_node_id, volume_id, extent_id, shard_index, generation, size_bytes, last_write_utc";
        private const string _OrphanKey = "(last_write_utc, storage_node_id, extent_id, shard_index, generation)";
        private readonly NpgsqlDataSource _DataSource;
        private readonly NpgsqlDataSource _AsyncSource;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="dataSource">Data source.</param>
        /// <param name="asyncSource">Data source whose commits do not wait for the disk.</param>
        /// <exception cref="ArgumentNullException">A data source is null.</exception>
        public PostgresqlStorageAuditMethods(NpgsqlDataSource dataSource, NpgsqlDataSource asyncSource)
        {
            _DataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
            _AsyncSource = asyncSource ?? throw new ArgumentNullException(nameof(asyncSource));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<IStorageLeadership?> TryLeadAsync(CancellationToken token = default)
        {
            return await PostgresqlStorageLeadership.TryTakeAsync(_DataSource, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<List<ShardInventoryEntry>> FindUnknownAsync(string storageNodeId, IReadOnlyList<ShardInventoryEntry> files, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(files);
            List<ShardInventoryEntry> unknown = new List<ShardInventoryEntry>();
            if (files.Count == 0) return unknown;
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "SELECT f.position::int FROM unnest(@extents, @indexes, @generations) WITH ORDINALITY AS f(extent_id, shard_index, generation, position) " +
                "WHERE NOT EXISTS (SELECT 1 FROM extent_shards s WHERE s.extent_id = f.extent_id AND s.shard_index = f.shard_index AND s.generation = f.generation AND s.storage_node_id = @node);"))
            {
                cmd.Parameters.AddWithValue("node", storageNodeId);
                cmd.Parameters.AddWithValue("extents", files.Select(file => file.ExtentId).ToArray());
                cmd.Parameters.AddWithValue("indexes", files.Select(file => file.ShardIndex).ToArray());
                cmd.Parameters.AddWithValue("generations", files.Select(file => file.Generation).ToArray());
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) unknown.Add(files[reader.GetInt32(0) - 1]);
                }
            }
            return unknown;
        }

        /// <inheritdoc />
        public async Task<List<ExtentShard>> ListExpectedAsync(string storageNodeId, string? from, string? to, DateTime unchangedSince, int limit, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "SELECT " + PostgresqlExtentShardMethods.Columns + " FROM extent_shards s WHERE s.storage_node_id = @node AND s.state = 'Durable' AND s.last_update_utc < @since AND s.extent_id ~>=~ @from " +
                (to == null ? String.Empty : "AND s.extent_id ~<=~ @to ") + "ORDER BY s.extent_id USING ~<~, s.shard_index, s.generation LIMIT @limit;"))
            {
                cmd.Parameters.AddWithValue("node", storageNodeId);
                cmd.Parameters.AddWithValue("since", Converters.AsUtc(unchangedSince));
                cmd.Parameters.AddWithValue("from", from ?? String.Empty);
                if (to != null) cmd.Parameters.AddWithValue("to", to);
                cmd.Parameters.AddWithValue("limit", limit);
                return await PostgresqlExtentShardMethods.ReadShardsAsync(cmd, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task SaveOrphansAsync(string storageNodeId, IReadOnlyList<ShardInventoryEntry> files, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(files);
            if (files.Count == 0) return;
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "INSERT INTO orphan_shards (storage_node_id, volume_id, extent_id, shard_index, generation, size_bytes, last_write_utc) " +
                "SELECT @node, * FROM unnest(@volumes, @extents, @indexes, @generations, @sizes, @times) ON CONFLICT (storage_node_id, extent_id, shard_index, generation) DO UPDATE SET " +
                "volume_id = EXCLUDED.volume_id, size_bytes = EXCLUDED.size_bytes, last_write_utc = EXCLUDED.last_write_utc, found_utc = now();"))
            {
                cmd.Parameters.AddWithValue("node", storageNodeId);
                cmd.Parameters.AddWithValue("volumes", files.Select(file => file.VolumeId).ToArray());
                cmd.Parameters.AddWithValue("extents", files.Select(file => file.ExtentId).ToArray());
                cmd.Parameters.AddWithValue("indexes", files.Select(file => file.ShardIndex).ToArray());
                cmd.Parameters.AddWithValue("generations", files.Select(file => file.Generation).ToArray());
                cmd.Parameters.AddWithValue("sizes", files.Select(file => file.FileSizeBytes).ToArray());
                cmd.Parameters.AddWithValue("times", files.Select(file => Converters.AsUtc(file.LastWriteUtc)).ToArray());
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task FinishComparisonAsync(string storageNodeId, string bootId, DateTime startedUtc, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "DELETE FROM orphan_shards WHERE storage_node_id = @node AND found_utc < @started; " +
                "UPDATE storage_nodes SET checked_boot_id = @boot, checked_utc = now() WHERE id = @node;"))
            {
                cmd.Parameters.AddWithValue("node", storageNodeId);
                cmd.Parameters.AddWithValue("boot", bootId);
                cmd.Parameters.AddWithValue("started", Converters.AsUtc(startedUtc));
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<DateTime> ReadTimeAsync(CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand("SELECT now();"))
            {
                return Converters.AsUtc((DateTime)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!);
            }
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<OrphanShard>> EnumerateOrphansAsync(OrphanShardQuery query, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(query);
            List<string> conditions = new List<string> { "true" };
            List<NpgsqlParameter> parameters = new List<NpgsqlParameter>();
            Filter(conditions, parameters, "storage_node_id = @node", "node", query.StorageNodeId);
            Filter(conditions, parameters, "volume_id = @volume", "volume", query.VolumeId);
            Filter(conditions, parameters, "extent_id = @extent", "extent", query.ExtentId);
            if (query.Page.CreatedAfterUtc.HasValue) Filter(conditions, parameters, "last_write_utc > @writtenAfter", "writtenAfter", Converters.AsUtc(query.Page.CreatedAfterUtc.Value));
            if (query.Page.CreatedBeforeUtc.HasValue) Filter(conditions, parameters, "last_write_utc < @writtenBefore", "writtenBefore", Converters.AsUtc(query.Page.CreatedBeforeUtc.Value));
            string where = String.Join(" AND ", conditions);
            bool isAscending = query.Page.Ordering == EnumerationOrderEnum.CreatedAscending;
            string window = where;
            bool hasToken = !String.IsNullOrEmpty(query.Page.ContinuationToken);
            if (hasToken)
            {
                string[] parts = query.Page.ContinuationToken!.Split('|');
                if (parts.Length != 5 || !Int64.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out long ticks) || ticks > DateTime.MaxValue.Ticks
                    || !Int32.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out int index) || !Int32.TryParse(parts[4], NumberStyles.None, CultureInfo.InvariantCulture, out int generation))
                    throw new ArgumentException("ContinuationToken is not one that this list returned.");
                window += " AND " + _OrphanKey + (isAscending ? " > " : " < ") + "(@afterTime, @afterNode, @afterExtent, @afterIndex, @afterGeneration)";
                parameters.Add(new NpgsqlParameter("afterTime", new DateTime(ticks, DateTimeKind.Utc)));
                parameters.Add(new NpgsqlParameter("afterNode", parts[1]));
                parameters.Add(new NpgsqlParameter("afterExtent", parts[2]));
                parameters.Add(new NpgsqlParameter("afterIndex", index));
                parameters.Add(new NpgsqlParameter("afterGeneration", generation));
            }

            EnumerationResult<OrphanShard> result = new EnumerationResult<OrphanShard> { MaxResults = query.Page.MaxResults };
            List<OrphanShard> page = new List<OrphanShard>();
            string direction = isAscending ? " ASC" : " DESC";
            int skip = hasToken ? 0 : query.Page.Skip;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT (SELECT count(*) FROM orphan_shards WHERE " + where + "), (SELECT count(*) FROM orphan_shards WHERE " + window + "); SELECT " + _OrphanColumns + " FROM orphan_shards WHERE " + window +
                " ORDER BY last_write_utc" + direction + ", storage_node_id" + direction + ", extent_id" + direction + ", shard_index" + direction + ", generation" + direction + " LIMIT @limit OFFSET @skip;"))
            {
                cmd.Parameters.AddRange(parameters.ToArray());
                cmd.Parameters.AddWithValue("limit", query.Page.MaxResults);
                cmd.Parameters.AddWithValue("skip", skip);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    await reader.ReadAsync(token).ConfigureAwait(false);
                    result.TotalRecords = reader.GetInt64(0);
                    long available = reader.GetInt64(1) - skip;
                    await reader.NextResultAsync(token).ConfigureAwait(false);
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) page.Add(ReadOrphan(reader));
                    result.RecordsRemaining = Math.Max(0, available - page.Count);
                }
            }
            result.Objects = page;
            result.EndOfResults = result.RecordsRemaining == 0 || page.Count == 0;
            if (!result.EndOfResults)
            {
                OrphanShard last = page[page.Count - 1];
                result.ContinuationToken = String.Create(CultureInfo.InvariantCulture, $"{last.LastWriteUtc.Ticks}|{last.StorageNodeId}|{last.ExtentId}|{last.ShardIndex}|{last.Generation}");
            }
            result.EndUtc = DateTime.UtcNow;
            return result;
        }

        /// <inheritdoc />
        public async Task<OrphanShardTotals> CountOrphansAsync(string? storageNodeId, DateTime? olderThanUtc, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT count(*), COALESCE(sum(size_bytes), 0)::bigint FROM orphan_shards WHERE (@node IS NULL OR storage_node_id = @node) AND (@older IS NULL OR last_write_utc < @older);"))
            {
                cmd.Parameters.Add(PostgresqlExtentShardMethods.Text("node", storageNodeId));
                cmd.Parameters.Add(PostgresqlStorageClusterMethods.Time("older", olderThanUtc));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    await reader.ReadAsync(token).ConfigureAwait(false);
                    return new OrphanShardTotals { Count = reader.GetInt64(0), Bytes = reader.GetInt64(1) };
                }
            }
        }

        /// <inheritdoc />
        public async Task ForgetOrphanAsync(OrphanShard orphan, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(orphan);
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand("DELETE FROM orphan_shards WHERE storage_node_id = @node AND extent_id = @extent AND shard_index = @index AND generation = @generation;"))
            {
                cmd.Parameters.AddWithValue("node", orphan.StorageNodeId);
                cmd.Parameters.AddWithValue("extent", orphan.ExtentId);
                cmd.Parameters.AddWithValue("index", orphan.ShardIndex);
                cmd.Parameters.AddWithValue("generation", orphan.Generation);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<StorageHealthExtents> CountExtentsAsync(IReadOnlyCollection<string> unreadableVolumeIds, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(unreadableVolumeIds);
            // Every extent has one row for shard 0, so the totals need no grouping. Only extents with a bad row are looked at as a whole.
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "SELECT count(*), count(*) FILTER (WHERE s.shard_count = 1), count(*) FILTER (WHERE p.id IS NULL OR " +
                "(p.scheme = 'Replication' AND (s.scheme <> 'Replication' OR s.shard_count <> p.copies)) OR " +
                "(p.scheme = 'ErasureCoding' AND NOT (s.scheme = 'ErasureCoding' AND s.data_shards = p.data_shards AND s.parity_shards = p.parity_shards) " +
                "AND NOT (s.scheme = 'Replication' AND s.shard_count = p.parity_shards + 1))) " +
                "FROM extent_shards s LEFT JOIN extents e ON e.id = s.extent_id LEFT JOIN containers c ON c.id = e.container_id " +
                "LEFT JOIN protection_policies p ON p.id = COALESCE(c.policy_id, (SELECT d.id FROM protection_policies d WHERE d.is_default)) " +
                "WHERE s.shard_index = 0 AND s.state IN ('Durable', 'Missing', 'Corrupt'); " +
                "WITH bad AS (SELECT DISTINCT extent_id FROM extent_shards WHERE state IN ('Missing', 'Corrupt') UNION SELECT extent_id FROM extent_shards WHERE state = 'Durable' " +
                "AND storage_node_id IN (SELECT storage_node_id FROM storage_volumes WHERE id = ANY(@volumes)) AND volume_id = ANY(@volumes)), " +
                "seen AS (SELECT s.extent_id, max(s.extent_size_bytes) AS bytes, count(*) FILTER (WHERE s.state = 'Durable' AND NOT (s.volume_id = ANY(@volumes))) AS readable, " +
                "max(CASE WHEN s.scheme = 'ErasureCoding' THEN s.data_shards ELSE 1 END) AS needed FROM bad b JOIN extent_shards s ON s.extent_id = b.extent_id AND s.state IN ('Durable', 'Missing', 'Corrupt') GROUP BY s.extent_id) " +
                "SELECT count(*) FILTER (WHERE readable > needed), COALESCE(sum(bytes) FILTER (WHERE readable > needed), 0)::bigint, count(*) FILTER (WHERE readable = needed), " +
                "COALESCE(sum(bytes) FILTER (WHERE readable = needed), 0)::bigint, count(*) FILTER (WHERE readable < needed), COALESCE(sum(bytes) FILTER (WHERE readable < needed), 0)::bigint FROM seen; " +
                "SELECT count(*) FROM extent_shards WHERE state = 'Deleting';"))
            {
                cmd.CommandTimeout = 300;
                cmd.Parameters.AddWithValue("volumes", unreadableVolumeIds.ToArray());
                StorageHealthExtents counts = new StorageHealthExtents();
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    await reader.ReadAsync(token).ConfigureAwait(false);
                    counts.Total = reader.GetInt64(0);
                    counts.SingleCopy = reader.GetInt64(1);
                    counts.OlderLayout = reader.GetInt64(2);
                    await reader.NextResultAsync(token).ConfigureAwait(false);
                    await reader.ReadAsync(token).ConfigureAwait(false);
                    counts.Degraded = reader.GetInt64(0);
                    counts.DegradedBytes = reader.GetInt64(1);
                    counts.AtRisk = reader.GetInt64(2);
                    counts.AtRiskBytes = reader.GetInt64(3);
                    counts.Unavailable = reader.GetInt64(4);
                    counts.UnavailableBytes = reader.GetInt64(5);
                    await reader.NextResultAsync(token).ConfigureAwait(false);
                    await reader.ReadAsync(token).ConfigureAwait(false);
                    counts.PendingShardDeletes = reader.GetInt64(0);
                }
                counts.FullyProtected = Math.Max(0, counts.Total - counts.Degraded - counts.AtRisk - counts.Unavailable);
                return counts;
            }
        }

        /// <inheritdoc />
        public async Task<StorageHealthRepair> ReadRepairAsync(CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT count(*), COALESCE(sum(total_extents - completed_extents - failed_extents), 0)::bigint, COALESCE(sum(total_bytes - completed_bytes), 0)::bigint, max(error) " +
                "FROM storage_jobs WHERE parent_job_id IS NULL AND kind = 'Repair' AND state IN ('Queued', 'Running');"))
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                await reader.ReadAsync(token).ConfigureAwait(false);
                return new StorageHealthRepair
                {
                    ActiveJobs = reader.GetInt64(0),
                    ExtentsRemaining = reader.GetInt64(1),
                    BytesRemaining = reader.GetInt64(2),
                    BlockedReason = PostgresqlStorageClusterMethods.TextOf(reader, 3)
                };
            }
        }

        #endregion

        #region Private-Methods

        private static void Filter(List<string> conditions, List<NpgsqlParameter> parameters, string condition, string name, object? value)
        {
            if (value == null) return;
            conditions.Add(condition);
            parameters.Add(new NpgsqlParameter(name, value));
        }

        private static OrphanShard ReadOrphan(NpgsqlDataReader reader)
        {
            return new OrphanShard
            {
                StorageNodeId = reader.GetString(0),
                VolumeId = reader.GetString(1),
                ExtentId = reader.GetString(2),
                ShardIndex = reader.GetInt32(3),
                Generation = reader.GetInt32(4),
                SizeBytes = reader.GetInt64(5),
                LastWriteUtc = Converters.AsUtc(reader.GetDateTime(6))
            };
        }

        #endregion
    }
}
