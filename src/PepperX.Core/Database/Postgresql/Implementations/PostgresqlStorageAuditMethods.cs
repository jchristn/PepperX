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

        // An extent that is not stored the way that the policy of its container says now. A small one may be copied where others are coded.
        private static readonly string _IsSmall = "(s.extent_size_bytes < LEAST(COALESCE(p.small_object_replication_below_bytes, 0), " + Constants.MaxSmallObjectBytes + "))";
        private static readonly string _IsOutdated =
            "(p.id IS NULL OR " +
            "(p.scheme = 'Replication' AND (s.scheme <> 'Replication' OR s.shard_count <> p.copies)) OR " +
            "(p.scheme = 'ErasureCoding' AND NOT (s.scheme = 'ErasureCoding' AND s.data_shards = p.data_shards AND s.parity_shards = p.parity_shards AND (e.id IS NULL OR NOT " + _IsSmall + ")) " +
            "AND NOT (s.scheme = 'Replication' AND s.shard_count = p.parity_shards + 1 AND (e.id IS NULL OR " + _IsSmall + "))))";
        // The extents that lack a shard, with how many can be read (@volumes cannot), how many are kept (@retired are not), and how many reading takes.
        private const string _WithSeen =
            "WITH bad AS (SELECT DISTINCT extent_id FROM extent_shards WHERE state IN ('Missing', 'Corrupt') UNION SELECT extent_id FROM extent_shards WHERE state = 'Durable' " +
            "AND storage_node_id IN (SELECT storage_node_id FROM storage_volumes WHERE id = ANY(@volumes)) AND volume_id = ANY(@volumes)), " +
            "seen AS (SELECT s.extent_id, max(s.extent_size_bytes) AS bytes, count(*) FILTER (WHERE s.state = 'Durable' AND NOT (s.volume_id = ANY(@volumes))) AS readable, count(*) FILTER (WHERE s.state = 'Durable' AND NOT (s.volume_id = ANY(@retired))) AS kept, " +
            "max(CASE WHEN s.scheme = 'ErasureCoding' THEN s.data_shards ELSE 1 END) AS needed FROM bad b JOIN extent_shards s ON s.extent_id = b.extent_id AND s.state IN ('Durable', 'Missing', 'Corrupt') GROUP BY s.extent_id) ";
        private const string _WithPolicy =
            "extent_shards s LEFT JOIN extents e ON e.id = s.extent_id LEFT JOIN containers c ON c.id = e.container_id " +
            "LEFT JOIN protection_policies p ON p.id = COALESCE(c.policy_id, (SELECT d.id FROM protection_policies d WHERE d.is_default)) ";

        // Every extent has one current row for shard 0.
        private const string _FirstShard = "s.shard_index = 0 AND s.state IN ('Durable', 'Missing', 'Corrupt')";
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
            if (query.CreatedAfterUtc.HasValue) Filter(conditions, parameters, "last_write_utc > @writtenAfter", "writtenAfter", Converters.AsUtc(query.CreatedAfterUtc.Value));
            if (query.CreatedBeforeUtc.HasValue) Filter(conditions, parameters, "last_write_utc < @writtenBefore", "writtenBefore", Converters.AsUtc(query.CreatedBeforeUtc.Value));
            string where = String.Join(" AND ", conditions);
            bool isAscending = query.Ordering == EnumerationOrderEnum.CreatedAscending;
            string window = where;
            bool hasToken = !String.IsNullOrEmpty(query.ContinuationToken);
            if (hasToken)
            {
                string[] parts = query.ContinuationToken!.Split('|');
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

            EnumerationResult<OrphanShard> result = new EnumerationResult<OrphanShard> { MaxResults = query.MaxResults };
            List<OrphanShard> page = new List<OrphanShard>();
            string direction = isAscending ? " ASC" : " DESC";
            int skip = hasToken ? 0 : query.Skip;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT (SELECT count(*) FROM orphan_shards WHERE " + where + "), (SELECT count(*) FROM orphan_shards WHERE " + window + "); SELECT " + _OrphanColumns + " FROM orphan_shards WHERE " + window +
                " ORDER BY last_write_utc" + direction + ", storage_node_id" + direction + ", extent_id" + direction + ", shard_index" + direction + ", generation" + direction + " LIMIT @limit OFFSET @skip;"))
            {
                cmd.Parameters.AddRange(parameters.ToArray());
                cmd.Parameters.AddWithValue("limit", query.MaxResults);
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
        public async Task<EnumerationResult<UnreadableObject>> EnumerateUnreadableAsync(UnreadableObjectQuery query, IReadOnlyCollection<string> unreadableVolumeIds, IReadOnlyCollection<string> retiredVolumeIds, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(query);
            ArgumentNullException.ThrowIfNull(unreadableVolumeIds);
            ArgumentNullException.ThrowIfNull(retiredVolumeIds);
            List<string> conditions = new List<string> { "true" };
            List<NpgsqlParameter> parameters = new List<NpgsqlParameter>();
            Filter(conditions, parameters, "container = @container", "container", query.Container);
            if (query.IsLost.HasValue) Filter(conditions, parameters, "is_lost = @lost", "lost", query.IsLost.Value);
            if (query.CreatedAfterUtc.HasValue) Filter(conditions, parameters, "created_utc > @createdAfter", "createdAfter", Converters.AsUtc(query.CreatedAfterUtc.Value));
            if (query.CreatedBeforeUtc.HasValue) Filter(conditions, parameters, "created_utc < @createdBefore", "createdBefore", Converters.AsUtc(query.CreatedBeforeUtc.Value));
            string where = String.Join(" AND ", conditions);
            bool isAscending = query.Ordering == EnumerationOrderEnum.CreatedAscending;
            bool hasToken = !String.IsNullOrEmpty(query.ContinuationToken);
            if (hasToken)
            {
                if (!query.ContinuationToken!.StartsWith(Constants.ExtentIdPrefix, StringComparison.Ordinal)) throw new ArgumentException("ContinuationToken is not one that this list returned.");
                parameters.Add(new NpgsqlParameter("after", query.ContinuationToken));
            }
            string window = hasToken ? where + " AND extent_id " + (isAscending ? ">" : "<") + " @after" : where;

            EnumerationResult<UnreadableObject> result = new EnumerationResult<UnreadableObject> { MaxResults = query.MaxResults };
            List<UnreadableObject> page = new List<UnreadableObject>();
            int skip = hasToken ? 0 : query.Skip;
            // One row says how many there are, also when the page is empty.
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                _WithSeen.TrimEnd() + ", gone AS MATERIALIZED (SELECT u.extent_id, u.bytes, u.readable, u.needed, u.kept < u.needed AS is_lost, COALESCE(x.kind, 'Object') AS kind, c.name AS container, e.object_key, e.version_id, " +
                "COALESCE(e.state = 'Active', true) AS is_current, CASE WHEN x.id IS NULL THEN NULL WHEN x.name = '' THEN x.scope ELSE x.scope || '/' || x.name END AS name, COALESCE(e.created_utc, x.created_utc) AS created_utc " +
                "FROM seen u LEFT JOIN extents e ON e.id = u.extent_id LEFT JOIN containers c ON c.id = e.container_id LEFT JOIN system_extents x ON x.id = u.extent_id WHERE u.readable < u.needed), " +
                "page AS (SELECT * FROM gone WHERE " + window + " ORDER BY extent_id " + (isAscending ? "ASC" : "DESC") + " LIMIT @limit OFFSET @skip) " +
                "SELECT t.total, t.open, p.extent_id, p.bytes, p.readable::int, p.needed::int, p.is_lost, p.kind, p.container, p.object_key, p.version_id, p.is_current, p.name, p.created_utc " +
                "FROM (SELECT (SELECT count(*) FROM gone WHERE " + where + ") AS total, (SELECT count(*) FROM gone WHERE " + window + ") AS open) t LEFT JOIN page p ON true ORDER BY p.extent_id " + (isAscending ? "ASC" : "DESC") + ";"))
            {
                cmd.CommandTimeout = 300;
                cmd.Parameters.AddRange(parameters.ToArray());
                cmd.Parameters.AddWithValue("volumes", unreadableVolumeIds.ToArray());
                cmd.Parameters.AddWithValue("retired", retiredVolumeIds.ToArray());
                cmd.Parameters.AddWithValue("limit", query.MaxResults);
                cmd.Parameters.AddWithValue("skip", skip);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        result.TotalRecords = reader.GetInt64(0);
                        result.RecordsRemaining = reader.GetInt64(1) - skip;
                        if (!reader.IsDBNull(2)) page.Add(ReadUnreadable(reader));
                    }
                }
            }
            result.Objects = page;
            result.RecordsRemaining = Math.Max(0, result.RecordsRemaining - page.Count);
            result.EndOfResults = result.RecordsRemaining == 0 || page.Count == 0;
            if (!result.EndOfResults) result.ContinuationToken = page[page.Count - 1].ExtentId;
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
        public async Task<StorageHealthExtents> CountExtentsAsync(IReadOnlyCollection<string> unreadableVolumeIds, IReadOnlyCollection<string> retiredVolumeIds, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(unreadableVolumeIds);
            ArgumentNullException.ThrowIfNull(retiredVolumeIds);
            // Every extent has one row for shard 0, so the totals need no grouping. Only extents with a bad row are looked at as a whole.
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "SELECT count(*), count(*) FILTER (WHERE s.shard_count = 1), count(*) FILTER (WHERE " + _IsOutdated + ") FROM " + _WithPolicy +
                "WHERE " + _FirstShard + "; " +
                _WithSeen +
                "SELECT count(*) FILTER (WHERE readable > needed), COALESCE(sum(bytes) FILTER (WHERE readable > needed), 0)::bigint, count(*) FILTER (WHERE readable = needed), " +
                "COALESCE(sum(bytes) FILTER (WHERE readable = needed), 0)::bigint, count(*) FILTER (WHERE readable < needed), COALESCE(sum(bytes) FILTER (WHERE readable < needed), 0)::bigint, " +
                "count(*) FILTER (WHERE readable < needed AND kept < needed), COALESCE(sum(bytes) FILTER (WHERE readable < needed AND kept < needed), 0)::bigint FROM seen; " +
                "SELECT count(*) FILTER (WHERE state = 'Deleting'), count(*) FILTER (WHERE state = 'Corrupt') FROM extent_shards WHERE state <> 'Durable';"))
            {
                cmd.CommandTimeout = 300;
                cmd.Parameters.AddWithValue("volumes", unreadableVolumeIds.ToArray());
                cmd.Parameters.AddWithValue("retired", retiredVolumeIds.ToArray());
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
                    counts.Lost = reader.GetInt64(6);
                    counts.LostBytes = reader.GetInt64(7);
                    await reader.NextResultAsync(token).ConfigureAwait(false);
                    await reader.ReadAsync(token).ConfigureAwait(false);
                    counts.PendingShardDeletes = reader.GetInt64(0);
                    counts.CorruptShards = reader.GetInt64(1);
                }
                counts.FullyProtected = Math.Max(0, counts.Total - counts.Degraded - counts.AtRisk - counts.Unavailable);
                return counts;
            }
        }

        /// <inheritdoc />
        public async Task<Dictionary<string, ProtectionCount>> CountProtectionAsync(CancellationToken token = default)
        {
            Dictionary<string, ProtectionCount> counts = new Dictionary<string, ProtectionCount>(StringComparer.Ordinal);
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "SELECT s.policy_id, count(*), COALESCE(sum(s.extent_size_bytes), 0)::bigint FROM extent_shards s WHERE " + _FirstShard + " GROUP BY s.policy_id; " +
                "SELECT p.id, count(*) FROM " + _WithPolicy + "WHERE " + _FirstShard + " AND p.id IS NOT NULL AND " + _IsOutdated + " GROUP BY p.id;"))
            {
                cmd.CommandTimeout = 300;
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) counts[reader.GetString(0)] = new ProtectionCount { Extents = reader.GetInt64(1), Bytes = reader.GetInt64(2) };
                    await reader.NextResultAsync(token).ConfigureAwait(false);
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        if (!counts.TryGetValue(reader.GetString(0), out ProtectionCount? count)) counts[reader.GetString(0)] = count = new ProtectionCount();
                        count.Outdated = reader.GetInt64(1);
                    }
                }
            }
            return counts;
        }

        /// <inheritdoc />
        public async Task<ProtectionCount> CountProtectionAsync(string containerId, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "SELECT count(*), COALESCE(sum(s.extent_size_bytes), 0)::bigint, count(*) FILTER (WHERE " + _IsOutdated + ") FROM " + _WithPolicy + "WHERE " + _FirstShard + " AND e.container_id = @container;"))
            {
                cmd.CommandTimeout = 300;
                cmd.Parameters.AddWithValue("container", containerId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    await reader.ReadAsync(token).ConfigureAwait(false);
                    return new ProtectionCount { Extents = reader.GetInt64(0), Bytes = reader.GetInt64(1), Outdated = reader.GetInt64(2) };
                }
            }
        }

        /// <inheritdoc />
        public async Task<StorageLoss> CountLossAsync(IReadOnlyCollection<string> volumeIds, IReadOnlyCollection<string> unreadableVolumeIds, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(volumeIds);
            ArgumentNullException.ThrowIfNull(unreadableVolumeIds);
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "WITH mine AS (SELECT extent_id FROM extent_shards WHERE state = 'Durable' AND storage_node_id IN (SELECT storage_node_id FROM storage_volumes WHERE id = ANY(@mine)) AND volume_id = ANY(@mine)), " +
                "seen AS (SELECT s.extent_id, max(s.extent_size_bytes) AS bytes, count(*) FILTER (WHERE s.state = 'Durable' AND NOT (s.volume_id = ANY(@mine)) AND NOT (s.volume_id = ANY(@unreadable))) AS readable, " +
                "max(CASE WHEN s.scheme = 'ErasureCoding' THEN s.data_shards ELSE 1 END) AS needed FROM extent_shards s WHERE s.extent_id IN (SELECT extent_id FROM mine) AND s.state IN ('Durable', 'Missing', 'Corrupt') GROUP BY s.extent_id) " +
                "SELECT (SELECT count(*) FROM mine), count(*) FILTER (WHERE readable < needed), COALESCE(sum(bytes) FILTER (WHERE readable < needed), 0)::bigint FROM seen;"))
            {
                cmd.CommandTimeout = 300;
                cmd.Parameters.AddWithValue("mine", volumeIds.ToArray());
                cmd.Parameters.AddWithValue("unreadable", unreadableVolumeIds.ToArray());
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    await reader.ReadAsync(token).ConfigureAwait(false);
                    return new StorageLoss { Shards = reader.GetInt64(0), Extents = reader.GetInt64(1), Bytes = reader.GetInt64(2) };
                }
            }
        }

        /// <inheritdoc />
        public async Task<StorageHealthRepair> ReadRepairAsync(CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT count(*), COALESCE(sum(total_extents - completed_extents - failed_extents), 0)::bigint, COALESCE(sum(total_bytes - completed_bytes), 0)::bigint, max(error_code), max(error_context) FILTER (WHERE error_code = 'PolicyUnsatisfiable'), " +
                "COALESCE(sum(completed_bytes), 0)::double precision / greatest(1, extract(epoch FROM now() - min(COALESCE(started_utc, created_utc))))::double precision " +
                "FROM storage_jobs WHERE parent_job_id IS NULL AND kind = 'Repair' AND state IN ('Queued', 'Running');"))
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                await reader.ReadAsync(token).ConfigureAwait(false);
                return new StorageHealthRepair
                {
                    ActiveJobs = reader.GetInt64(0),
                    ExtentsRemaining = reader.GetInt64(1),
                    BytesRemaining = reader.GetInt64(2),
                    BlockedReason = PostgresqlStorageClusterMethods.TextOf(reader, 3),
                    BlockedContext = StorageWorkError.ParseContext(PostgresqlStorageClusterMethods.TextOf(reader, 4)),
                    BytesPerSecond = (long)reader.GetDouble(5)
                };
            }
        }

        #endregion

        #region Private-Methods

        private static UnreadableObject ReadUnreadable(NpgsqlDataReader reader)
        {
            return new UnreadableObject
            {
                ExtentId = reader.GetString(2),
                SizeBytes = reader.GetInt64(3),
                ReadableShards = reader.GetInt32(4),
                NeededShards = reader.GetInt32(5),
                IsLost = reader.GetBoolean(6),
                Kind = reader.GetString(7),
                Container = reader.IsDBNull(8) ? null : reader.GetString(8),
                Key = reader.IsDBNull(9) ? null : PostgresqlKeys.Read(reader, 9),
                VersionId = reader.IsDBNull(10) ? null : reader.GetString(10),
                IsCurrent = reader.GetBoolean(11),
                Name = reader.IsDBNull(12) ? null : reader.GetString(12),
                CreatedUtc = reader.IsDBNull(13) ? DateTime.UtcNow : reader.GetDateTime(13)
            };
        }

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
