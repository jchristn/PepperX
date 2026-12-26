namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Database.Postgresql.Queries;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;

    /// <summary>
    /// PostgreSQL implementation of container data access.
    /// </summary>
    public sealed class PostgresqlContainerMethods : IContainerMethods
    {
        #region Private-Members

        /// <summary>
        /// The container column list, for queries that read a container on another connection or transaction.
        /// </summary>
        internal const string Columns = _Columns;

        private const string _Columns = "id, name, tags, created_utc, " + ContainerCounterQueries.LastUpdate + ", " +
            "cache_enabled, cache_policy, cache_max_objects, cache_max_memory_bytes, cache_evict_count, cache_max_object_bytes, " +
            "resp_database_index, multipart_upload_expiry_days, default_ttl_seconds, " +
            "versioning_state, noncurrent_version_expiration_days, newer_noncurrent_versions, expired_object_delete_marker_cleanup, policy_id, volatile_storage, " +
            "piece_bytes, name_case, default_uid, default_gid, default_file_mode, default_directory_mode, root_object_id, " +
            ContainerCounterQueries.Columns;
        private readonly NpgsqlDataSource _DataSource;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate container methods.
        /// </summary>
        /// <param name="dataSource">Data source.</param>
        /// <exception cref="ArgumentNullException"><paramref name="dataSource"/> is null.</exception>
        public PostgresqlContainerMethods(NpgsqlDataSource dataSource)
        {
            _DataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<Container> CreateAsync(Container container, CancellationToken token = default)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));

            ContainerCacheSettings cache = container.Cache;

            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "INSERT INTO containers (id, name, tags, object_count, total_bytes, created_utc, last_update_utc, " +
                "cache_enabled, cache_policy, cache_max_objects, cache_max_memory_bytes, cache_evict_count, cache_max_object_bytes, " +
                "resp_database_index, multipart_upload_expiry_days, default_ttl_seconds, " +
                "versioning_state, noncurrent_version_expiration_days, newer_noncurrent_versions, expired_object_delete_marker_cleanup, " +
                "noncurrent_version_count, noncurrent_bytes, delete_marker_count, policy_id, volatile_storage, " +
                "piece_bytes, name_case, default_uid, default_gid, default_file_mode, default_directory_mode, root_object_id) " +
                "VALUES (@id, @name, @tags, @oc, @tb, @cu, @lu, @ce, @cp, @cmo, @cmm, @cec, @cmob, @rdi, @mued, @dttl, " +
                "@vs, @nved, @nnv, @eodmc, @nvc, @nb, @dmc, @policy, @volatile, @piece, @case, @duid, @dgid, @dfm, @ddm, COALESCE(@root, nextval('object_id_seq'))) RETURNING root_object_id;"))
            {
                cmd.Parameters.AddWithValue("id", container.Id);
                cmd.Parameters.AddWithValue("name", container.Name);
                cmd.Parameters.Add(Converters.JsonbParam("tags", container.Tags));
                cmd.Parameters.AddWithValue("oc", container.ObjectCount);
                cmd.Parameters.AddWithValue("tb", container.TotalBytes);
                cmd.Parameters.AddWithValue("cu", Converters.AsUtc(container.CreatedUtc));
                cmd.Parameters.AddWithValue("lu", Converters.AsUtc(container.LastUpdateUtc));
                cmd.Parameters.AddWithValue("ce", cache.Enabled);
                cmd.Parameters.AddWithValue("cp", cache.Policy.ToString());
                cmd.Parameters.AddWithValue("cmo", cache.MaxObjects);
                cmd.Parameters.AddWithValue("cmm", cache.MaxMemoryBytes);
                cmd.Parameters.AddWithValue("cec", cache.EvictCount);
                cmd.Parameters.AddWithValue("cmob", cache.MaxCacheableObjectBytes);
                cmd.Parameters.AddWithValue("rdi", (object?)container.RespDatabaseIndex ?? DBNull.Value);
                cmd.Parameters.AddWithValue("mued", (object?)container.MultipartUploadExpiryDays ?? DBNull.Value);
                cmd.Parameters.Add(new NpgsqlParameter("dttl", NpgsqlTypes.NpgsqlDbType.Bigint) { Value = (object?)container.DefaultTtlSeconds ?? DBNull.Value });
                cmd.Parameters.AddWithValue("vs", container.VersioningState.ToString());
                cmd.Parameters.Add(new NpgsqlParameter("nved", NpgsqlTypes.NpgsqlDbType.Integer) { Value = (object?)container.NoncurrentVersionExpirationDays ?? DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("nnv", NpgsqlTypes.NpgsqlDbType.Integer) { Value = (object?)container.NewerNoncurrentVersions ?? DBNull.Value });
                cmd.Parameters.AddWithValue("eodmc", container.ExpiredObjectDeleteMarkerCleanup);
                cmd.Parameters.AddWithValue("nvc", container.NoncurrentVersionCount);
                cmd.Parameters.AddWithValue("nb", container.NoncurrentBytes);
                cmd.Parameters.AddWithValue("dmc", container.DeleteMarkerCount);
                cmd.Parameters.Add(PostgresqlExtentShardMethods.Text("policy", container.ProtectionPolicyId));
                cmd.Parameters.AddWithValue("volatile", container.Volatile);
                cmd.Parameters.AddWithValue("piece", container.PieceBytes);
                cmd.Parameters.AddWithValue("case", container.NameCase.ToString());
                cmd.Parameters.Add(new NpgsqlParameter("duid", NpgsqlTypes.NpgsqlDbType.Bigint) { Value = (object?)container.DefaultUid ?? DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("dgid", NpgsqlTypes.NpgsqlDbType.Bigint) { Value = (object?)container.DefaultGid ?? DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("dfm", NpgsqlTypes.NpgsqlDbType.Integer) { Value = (object?)container.DefaultFileMode ?? DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("ddm", NpgsqlTypes.NpgsqlDbType.Integer) { Value = (object?)container.DefaultDirectoryMode ?? DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("root", NpgsqlTypes.NpgsqlDbType.Bigint) { Value = container.RootObjectId > 0 ? container.RootObjectId : DBNull.Value });

                try
                {
                    object? root = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                    if (root != null && root != DBNull.Value) container.RootObjectId = Convert.ToInt64(root);
                }
                catch (PostgresException ex) when (ex.SqlState == "23505")
                {
                    if (String.Equals(ex.ConstraintName, "ux_containers_resp_db_index", StringComparison.Ordinal))
                    {
                        throw new PepperXException(ApiErrorEnum.Conflict, 409, "RESP database index " + container.RespDatabaseIndex + " is already assigned to another container.", ex);
                    }
                    throw new PepperXException(ApiErrorEnum.Conflict, 409, "Container '" + container.Name + "' already exists.", ex);
                }
            }

            if (container.RespDatabaseIndex.HasValue) await NotifyIndexChangedAsync(token).ConfigureAwait(false);
            return container;
        }

        /// <inheritdoc />
        public Task<Container?> ReadByIdAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            return ReadOneAsync("SELECT " + _Columns + " FROM containers WHERE id = @v;", id, token);
        }

        /// <inheritdoc />
        public Task<Container?> ReadByNameAsync(string name, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(name)) throw new ArgumentNullException(nameof(name));
            return ReadOneAsync("SELECT " + _Columns + " FROM containers WHERE name = @v;", name, token);
        }

        /// <inheritdoc />
        public async Task<bool> ExistsAsync(string name, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(name)) throw new ArgumentNullException(nameof(name));

            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT 1 FROM containers WHERE name = @v LIMIT 1;"))
            {
                cmd.Parameters.AddWithValue("v", name);
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result != null && result != DBNull.Value;
            }
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<Container>> EnumerateAsync(EnumerationQuery query, CancellationToken token = default)
        {
            if (query == null) throw new ArgumentNullException(nameof(query));

            List<NpgsqlParameter> parameters = new List<NpgsqlParameter>();
            StringBuilder where = new StringBuilder(" WHERE 1=1");

            if (!String.IsNullOrEmpty(query.Prefix))
            {
                where.Append(" AND name LIKE @prefix ESCAPE '\\'");
                parameters.Add(new NpgsqlParameter("prefix", Converters.EscapeLike(query.Prefix) + "%"));
            }
            if (!String.IsNullOrEmpty(query.Suffix))
            {
                where.Append(" AND name LIKE @suffix ESCAPE '\\'");
                parameters.Add(new NpgsqlParameter("suffix", "%" + Converters.EscapeLike(query.Suffix)));
            }
            if (query.KeyAfter != null)
            {
                // Byte order, as the Memory driver compares names, whatever the database's collation.
                where.Append(" AND name COLLATE \"C\" > @kafter");
                parameters.Add(new NpgsqlParameter("kafter", query.KeyAfter));
            }
            if (query.CreatedAfterUtc.HasValue)
            {
                where.Append(" AND created_utc > @after");
                parameters.Add(new NpgsqlParameter("after", Converters.AsUtc(query.CreatedAfterUtc.Value)));
            }
            if (query.CreatedBeforeUtc.HasValue)
            {
                where.Append(" AND created_utc < @before");
                parameters.Add(new NpgsqlParameter("before", Converters.AsUtc(query.CreatedBeforeUtc.Value)));
            }
            if (query.Names != null && query.Names.Count > 0)
            {
                HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
                foreach (string? name in query.Names)
                {
                    if (!String.IsNullOrEmpty(name)) names.Add(name);
                }
                if (names.Count > 0)
                {
                    where.Append(" AND name = ANY(@names)");
                    parameters.Add(new NpgsqlParameter("names", new List<string>(names).ToArray()));
                }
            }

            long total = await CountAsync(where.ToString(), parameters, token).ConfigureAwait(false);

            // A keyset page starts after the token, so the rows still ahead of it are the rows in that
            // window -- not the total minus this page, which ignored every page already consumed.
            bool useKeyset = !String.IsNullOrEmpty(query.ContinuationToken)
                && (query.Ordering == EnumerationOrderEnum.CreatedAscending || query.Ordering == EnumerationOrderEnum.CreatedDescending);
            string keysetClause = query.Ordering == EnumerationOrderEnum.CreatedDescending ? " AND id < @token" : " AND id > @token";
            long available = total - query.Skip;
            if (useKeyset)
            {
                parameters.Add(new NpgsqlParameter("token", query.ContinuationToken));
                available = await CountAsync(where.ToString() + keysetClause, parameters, token).ConfigureAwait(false);
            }

            StringBuilder sql = new StringBuilder("SELECT " + _Columns + " FROM containers");
            sql.Append(where);

            if (useKeyset)
            {
                sql.Append(keysetClause);
            }

            sql.Append(OrderByClause(query.Ordering, "name COLLATE \"C\""));
            sql.Append(" LIMIT @limit");
            parameters.Add(new NpgsqlParameter("limit", query.MaxResults));
            if (!useKeyset && query.Skip > 0)
            {
                sql.Append(" OFFSET @skip");
                parameters.Add(new NpgsqlParameter("skip", query.Skip));
            }

            List<Container> results = new List<Container>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(sql.ToString()))
            {
                foreach (NpgsqlParameter p in parameters) cmd.Parameters.Add(p);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) results.Add(Converters.ReadContainer(reader));
                }
            }

            return BuildResult(query, total, available, results);
        }

        /// <inheritdoc />
        public async Task<Container?> UpdateTagsAsync(string id, Dictionary<string, string> tags, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));

            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "UPDATE containers SET tags = @tags, last_update_utc = now() WHERE id = @id;"))
            {
                cmd.Parameters.Add(Converters.JsonbParam("tags", tags ?? new Dictionary<string, string>()));
                cmd.Parameters.AddWithValue("id", id);
                int affected = await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                if (affected == 0) return null;
            }

            return await ReadByIdAsync(id, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public Task<Container?> ReadByRespDatabaseIndexAsync(int respDatabaseIndex, CancellationToken token = default)
        {
            if (respDatabaseIndex < 0) return Task.FromResult<Container?>(null);
            return ReadOneIntAsync("SELECT " + _Columns + " FROM containers WHERE resp_database_index = @v;", respDatabaseIndex, token);
        }

        /// <inheritdoc />
        public async Task<Container?> UpdateRespDatabaseIndexAsync(string id, int? respDatabaseIndex, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));

            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "UPDATE containers SET resp_database_index = @rdi, last_update_utc = now() WHERE id = @id;"))
            {
                cmd.Parameters.AddWithValue("rdi", (object?)respDatabaseIndex ?? DBNull.Value);
                cmd.Parameters.AddWithValue("id", id);
                int affected;
                try
                {
                    affected = await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
                catch (PostgresException ex) when (ex.SqlState == "23505")
                {
                    throw new PepperXException(ApiErrorEnum.Conflict, 409, "RESP database index " + respDatabaseIndex + " is already assigned to another container.", ex);
                }
                if (affected == 0) return null;
            }

            await NotifyIndexChangedAsync(token).ConfigureAwait(false);
            return await ReadByIdAsync(id, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<Container?> UpdateMultipartExpiryAsync(string id, int? days, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));

            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "UPDATE containers SET multipart_upload_expiry_days = @mued, last_update_utc = now() WHERE id = @id;"))
            {
                cmd.Parameters.AddWithValue("mued", (object?)days ?? DBNull.Value);
                cmd.Parameters.AddWithValue("id", id);
                int affected = await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                if (affected == 0) return null;
            }

            return await ReadByIdAsync(id, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<Container?> UpdateDefaultTtlAsync(string id, long? seconds, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));

            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "UPDATE containers SET default_ttl_seconds = @dttl, last_update_utc = now() WHERE id = @id;"))
            {
                cmd.Parameters.Add(new NpgsqlParameter("dttl", NpgsqlTypes.NpgsqlDbType.Bigint) { Value = (object?)seconds ?? DBNull.Value });
                cmd.Parameters.AddWithValue("id", id);
                int affected = await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                if (affected == 0) return null;
            }

            return await ReadByIdAsync(id, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<Container?> UpdateCacheSettingsAsync(string id, ContainerCacheSettings settings, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "UPDATE containers SET cache_enabled = @ce, cache_policy = @cp, cache_max_objects = @cmo, " +
                "cache_max_memory_bytes = @cmm, cache_evict_count = @cec, cache_max_object_bytes = @cmob, " +
                "last_update_utc = now() WHERE id = @id;"))
            {
                cmd.Parameters.AddWithValue("ce", settings.Enabled);
                cmd.Parameters.AddWithValue("cp", settings.Policy.ToString());
                cmd.Parameters.AddWithValue("cmo", settings.MaxObjects);
                cmd.Parameters.AddWithValue("cmm", settings.MaxMemoryBytes);
                cmd.Parameters.AddWithValue("cec", settings.EvictCount);
                cmd.Parameters.AddWithValue("cmob", settings.MaxCacheableObjectBytes);
                cmd.Parameters.AddWithValue("id", id);
                int affected = await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                if (affected == 0) return null;
            }

            return await ReadByIdAsync(id, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<Container?> UpdateVersioningAsync(string id, ContainerVersioningStateEnum state, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));

            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "UPDATE containers SET versioning_state = @vs, last_update_utc = now() WHERE id = @id;"))
            {
                cmd.Parameters.AddWithValue("vs", state.ToString());
                cmd.Parameters.AddWithValue("id", id);
                int affected = await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                if (affected == 0) return null;
            }

            return await ReadByIdAsync(id, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<Container?> UpdateRetentionAsync(string id, ContainerRetentionSettings settings, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "UPDATE containers SET noncurrent_version_expiration_days = @nved, newer_noncurrent_versions = @nnv, " +
                "expired_object_delete_marker_cleanup = @eodmc, last_update_utc = now() WHERE id = @id;"))
            {
                cmd.Parameters.Add(new NpgsqlParameter("nved", NpgsqlTypes.NpgsqlDbType.Integer) { Value = (object?)settings.NoncurrentVersionExpirationDays ?? DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("nnv", NpgsqlTypes.NpgsqlDbType.Integer) { Value = (object?)settings.NewerNoncurrentVersions ?? DBNull.Value });
                cmd.Parameters.AddWithValue("eodmc", settings.ExpiredObjectDeleteMarkerCleanup);
                cmd.Parameters.AddWithValue("id", id);
                int affected = await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                if (affected == 0) return null;
            }

            return await ReadByIdAsync(id, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task AdjustVersionCountersAsync(string id, long noncurrentVersionDelta, long noncurrentBytesDelta, long deleteMarkerDelta, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));

            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                ContainerCounterQueries.AdjustVersions))
            {
                cmd.Parameters.AddWithValue("nvd", noncurrentVersionDelta);
                cmd.Parameters.AddWithValue("nbd", noncurrentBytesDelta);
                cmd.Parameters.AddWithValue("dmd", deleteMarkerDelta);
                cmd.Parameters.AddWithValue("cid", id);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));

            // One statement, so that every node hears of the delete when, and only when, it commits.
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "WITH deleted AS (DELETE FROM containers WHERE id = @id RETURNING id), names AS (DELETE FROM entries WHERE container_id = @id), " +
                "waits AS (DELETE FROM manifest_waits WHERE container_id = @id) " +
                "SELECT id, pg_notify(@channel, E'\\n' || id)::text FROM deleted;"))
            {
                cmd.Parameters.AddWithValue("id", id);
                cmd.Parameters.AddWithValue("channel", BlockingRegistry.DefaultWakeupChannel);
                return await cmd.ExecuteScalarAsync(token).ConfigureAwait(false) != null;
            }
        }

        /// <inheritdoc />
        public async Task AdjustCountersAsync(string id, long objectDelta, long byteDelta, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));

            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                ContainerCounterQueries.Adjust))
            {
                cmd.Parameters.AddWithValue("od", objectDelta);
                cmd.Parameters.AddWithValue("bd", byteDelta);
                cmd.Parameters.AddWithValue("cid", id);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<ContainerStatistics>> ReadAllStatisticsAsync(CancellationToken token = default)
        {
            List<ContainerStatistics> results = new List<ContainerStatistics>();

            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT id, name, " + ContainerCounterQueries.Columns + " FROM containers ORDER BY name ASC;"))
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false))
                {
                    results.Add(new ContainerStatistics
                    {
                        Id = reader.GetString(0),
                        Name = reader.GetString(1),
                        ObjectCount = reader.GetInt64(2),
                        TotalBytes = reader.GetInt64(3),
                        NoncurrentVersionCount = reader.GetInt64(4),
                        NoncurrentBytes = reader.GetInt64(5),
                        DeleteMarkerCount = reader.GetInt64(6)
                    });
                }
            }

            return results;
        }

        #endregion

        #region Private-Methods

        private async Task NotifyIndexChangedAsync(CancellationToken token)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT pg_notify(@channel, E'\\n*');"))
            {
                cmd.Parameters.AddWithValue("channel", BlockingRegistry.DefaultWakeupChannel);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        private async Task<Container?> ReadOneAsync(string sql, string value, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(sql))
            {
                cmd.Parameters.AddWithValue("v", value);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
                    return Converters.ReadContainer(reader);
                }
            }
        }

        private async Task<Container?> ReadOneIntAsync(string sql, int value, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(sql))
            {
                cmd.Parameters.AddWithValue("v", value);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
                    return Converters.ReadContainer(reader);
                }
            }
        }

        private async Task<long> CountAsync(string where, List<NpgsqlParameter> parameters, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT COUNT(*) FROM containers" + where + ";"))
            {
                foreach (NpgsqlParameter p in parameters) cmd.Parameters.Add(Clone(p));
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result == null || result == DBNull.Value ? 0 : Convert.ToInt64(result);
            }
        }

        private static string OrderByClause(EnumerationOrderEnum ordering, string nameColumn)
        {
            switch (ordering)
            {
                case EnumerationOrderEnum.CreatedAscending:
                    return " ORDER BY id ASC";
                case EnumerationOrderEnum.KeyAscending:
                    return " ORDER BY " + nameColumn + " ASC, id ASC";
                case EnumerationOrderEnum.KeyDescending:
                    return " ORDER BY " + nameColumn + " DESC, id DESC";
                default:
                    return " ORDER BY id DESC";
            }
        }

        private static EnumerationResult<Container> BuildResult(EnumerationQuery query, long total, long available, List<Container> results)
        {
            EnumerationResult<Container> result = new EnumerationResult<Container>
            {
                MaxResults = query.MaxResults,
                TotalRecords = total,
                Objects = results
            };

            long remaining = available - results.Count;
            result.RecordsRemaining = remaining > 0 ? remaining : 0;
            result.EndOfResults = results.Count < query.MaxResults || remaining <= 0;

            bool createdOrdered = query.Ordering == EnumerationOrderEnum.CreatedAscending || query.Ordering == EnumerationOrderEnum.CreatedDescending;
            if (!result.EndOfResults && createdOrdered && results.Count > 0)
                result.ContinuationToken = results[results.Count - 1].Id;

            result.EndUtc = DateTime.UtcNow;
            return result;
        }

        private static NpgsqlParameter Clone(NpgsqlParameter source)
        {
            return new NpgsqlParameter(source.ParameterName, source.Value);
        }

        #endregion
    }
}
