namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Serialization;
    using PepperX.Core.Storage.Manifest;

    /// <summary>
    /// PostgreSQL manifest queue, segments, and rebuild restores (archive/FILE_PROTOCOLS_PLAN.md FP1.5, migration 22). Thread safe.
    /// </summary>
    internal sealed class PostgresqlManifestMethods : IManifestMethods
    {
        #region Private-Members

        private static readonly PepperXSerializer _Json = new PepperXSerializer();
        private readonly NpgsqlDataSource _DataSource;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="dataSource">Data source.</param>
        internal PostgresqlManifestMethods(NpgsqlDataSource dataSource)
        {
            _DataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<List<string>> ListQueuedContainersAsync(int limit, CancellationToken token = default)
        {
            List<string> containers = new List<string>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT container_id FROM manifest_queue UNION SELECT container_id FROM manifest_waits LIMIT @limit;"))
            {
                cmd.Parameters.AddWithValue("limit", Math.Max(1, limit));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) containers.Add(reader.GetString(0));
                }
            }
            return containers;
        }

        /// <inheritdoc />
        public async Task<List<ManifestRecord>> ReadQueuedAsync(long? objectId, CancellationToken token = default)
        {
            List<ManifestRecord> records = new List<ManifestRecord>();
            string sql = objectId.HasValue
                ? "SELECT record::text FROM manifest_queue WHERE object_id = @oid ORDER BY id;"
                : "SELECT record::text FROM manifest_queue ORDER BY id;";
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(sql))
            {
                if (objectId.HasValue) cmd.Parameters.AddWithValue("oid", objectId.Value);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) records.Add(_Json.DeserializeJson<ManifestRecord>(reader.GetString(0)));
                }
            }
            return records;
        }

        /// <inheritdoc />
        public async Task<int> DrainAsync(string containerId, int limit, Func<ManifestSegment, CancellationToken, Task> write, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (write == null) throw new ArgumentNullException(nameof(write));
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                List<long> ids = new List<long>();
                ManifestSegment segment = new ManifestSegment { ContainerId = containerId, CreatedUtc = DateTime.UtcNow };
                await using (NpgsqlCommand cmd = new NpgsqlCommand(
                    "SELECT id, record::text FROM manifest_queue WHERE container_id = @cid ORDER BY id LIMIT @limit FOR UPDATE SKIP LOCKED;", connection, tx))
                {
                    cmd.Parameters.AddWithValue("cid", containerId);
                    cmd.Parameters.AddWithValue("limit", Math.Max(1, limit));
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            ids.Add(reader.GetInt64(0));
                            segment.Records.Add(_Json.DeserializeJson<ManifestRecord>(reader.GetString(1)));
                        }
                    }
                }
                if (ids.Count == 0)
                {
                    await tx.CommitAsync(token).ConfigureAwait(false);
                    return 0;
                }

                segment.Segment = await NextSegmentAsync(connection, tx, token).ConfigureAwait(false);
                await write(segment, token).ConfigureAwait(false);

                await using (NpgsqlCommand done = new NpgsqlCommand(
                    "DELETE FROM manifest_queue WHERE id = ANY(@ids); " +
                    "INSERT INTO manifest_segments (container_id, segment, checkpoint, records) VALUES (@cid, @seg, false, @n);", connection, tx))
                {
                    done.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = ids.ToArray() });
                    done.Parameters.AddWithValue("cid", containerId);
                    done.Parameters.AddWithValue("seg", segment.Segment);
                    done.Parameters.AddWithValue("n", ids.Count);
                    await done.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
                await tx.CommitAsync(token).ConfigureAwait(false);
                return ids.Count;
            }
        }

        /// <inheritdoc />
        public async Task<int> SegmentsSinceCheckpointAsync(string containerId, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT count(*) FROM manifest_segments s WHERE s.container_id = @cid AND NOT s.checkpoint AND s.segment > " +
                "COALESCE((SELECT max(c.segment) FROM manifest_segments c WHERE c.container_id = @cid AND c.checkpoint), 0);"))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                return Convert.ToInt32(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false));
            }
        }

        /// <inheritdoc />
        public async Task<List<long>?> CheckpointAsync(string containerId, Func<ManifestSegment, CancellationToken, Task> write, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (write == null) throw new ArgumentNullException(nameof(write));
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                // The number comes first, so every segment numbered below it holds only changes the checkpoint already sees.
                long number = await NextSegmentAsync(connection, null, token).ConfigureAwait(false);
                await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, token).ConfigureAwait(false))
                {
                    await using (NpgsqlCommand gate = new NpgsqlCommand("SELECT pg_try_advisory_xact_lock(hashtext('pepperx_manifest_checkpoint:' || @cid));", connection, tx))
                    {
                        gate.Parameters.AddWithValue("cid", containerId);
                        if (await gate.ExecuteScalarAsync(token).ConfigureAwait(false) is not true) return null;
                    }

                    ManifestSegment segment = new ManifestSegment { ContainerId = containerId, Segment = number, Checkpoint = true, CreatedUtc = DateTime.UtcNow };
                    Dictionary<string, Extent> rows = await ReadManifestedAsync(connection, tx, containerId, token).ConfigureAwait(false);
                    Dictionary<string, List<ContentPiece>> pieces = await ReadPiecesAsync(connection, tx, containerId, token).ConfigureAwait(false);
                    foreach (Extent row in rows.Values)
                    {
                        List<ContentPiece>? list;
                        pieces.TryGetValue(row.Id, out list);
                        segment.Records.Add(ManifestRecord.ForVersion(row, list));
                    }
                    await AddLinksAsync(connection, tx, segment, token).ConfigureAwait(false);
                    await write(segment, token).ConfigureAwait(false);

                    List<long> retired = new List<long>();
                    await using (NpgsqlCommand forget = new NpgsqlCommand(
                        "INSERT INTO manifest_segments (container_id, segment, checkpoint, records) VALUES (@cid, @seg, true, @n); " +
                        "DELETE FROM manifest_segments WHERE container_id = @cid AND segment < @seg RETURNING segment;", connection, tx))
                    {
                        forget.Parameters.AddWithValue("cid", containerId);
                        forget.Parameters.AddWithValue("seg", number);
                        forget.Parameters.AddWithValue("n", segment.Records.Count);
                        await using (NpgsqlDataReader reader = await forget.ExecuteReaderAsync(token).ConfigureAwait(false))
                        {
                            do
                            {
                                while (await reader.ReadAsync(token).ConfigureAwait(false)) retired.Add(reader.GetInt64(0));
                            }
                            while (await reader.NextResultAsync(token).ConfigureAwait(false));
                        }
                    }
                    await tx.CommitAsync(token).ConfigureAwait(false);
                    return retired;
                }
            }
        }

        /// <inheritdoc />
        public async Task<Extent?> RestoreVersionAsync(Extent row, IReadOnlyList<Extent> dataExtents, bool current, bool versioned, CancellationToken token = default)
        {
            if (row == null) throw new ArgumentNullException(nameof(row));
            if (dataExtents == null) throw new ArgumentNullException(nameof(dataExtents));
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                foreach (Extent data in dataExtents)
                {
                    if (await ExistsAsync(connection, tx, data.Id, token).ConfigureAwait(false)) continue;
                    await PostgresqlExtentMethods.InsertExtentAsync(connection, tx, data, token).ConfigureAwait(false);
                }
                if (await ExistsAsync(connection, tx, row.Id, token).ConfigureAwait(false))
                {
                    await tx.CommitAsync(token).ConfigureAwait(false);
                    return null;
                }

                Extent? replaced = null;
                if (current)
                {
                    await using (NpgsqlCommand retire = new NpgsqlCommand(
                        "UPDATE extents SET state = CASE WHEN @versioned THEN 'Noncurrent' ELSE 'Deleting' END, " +
                        "noncurrent_since_utc = CASE WHEN @versioned THEN now() ELSE noncurrent_since_utc END, last_update_utc = now() " +
                        "WHERE " + NamespaceSql.LiveKey + " AND state = 'Active' RETURNING " + PostgresqlExtentMethods.KeyedColumns + ";", connection, tx))
                    {
                        retire.Parameters.AddWithValue("versioned", versioned);
                        retire.Parameters.AddWithValue("cid", row.ContainerId);
                        retire.Parameters.Add(PostgresqlKeys.Param("key", row.Key));
                        await using (NpgsqlDataReader reader = await retire.ExecuteReaderAsync(token).ConfigureAwait(false))
                        {
                            if (await reader.ReadAsync(token).ConfigureAwait(false)) replaced = Converters.ReadExtent(reader);
                        }
                    }
                    row.State = ExtentStateEnum.Active;
                }
                else
                {
                    row.State = ExtentStateEnum.Noncurrent;
                    row.NoncurrentSinceUtc ??= DateTime.UtcNow;
                }
                await PostgresqlExtentMethods.InsertExtentAsync(connection, tx, row, token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return versioned ? null : replaced;
            }
        }

        /// <inheritdoc />
        public async Task<bool> ApplyRenameAsync(string containerId, long objectId, string key, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (key == null) throw new ArgumentNullException(nameof(key));
            // The current row's update moves the object's entry (the entry trigger); its versions and delete markers follow.
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "UPDATE extents SET object_key = @key WHERE object_id = @oid AND container_id = @cid AND state IN ('Active', 'Noncurrent', 'DeleteMarker') " +
                "AND object_key <> @key AND COALESCE(" + NamespaceSql.LiveObject + ", @oid) = @oid;"))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.AddWithValue("oid", objectId);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", key));
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) > 0;
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<Extent>> FindMissingLinksAsync(bool mutate, CancellationToken token = default)
        {
            const string names = "(SELECT count(*) FROM entries n WHERE n.object_id = x.object_id AND NOT n.is_marker)";
            List<Extent> found = new List<Extent>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "WITH short AS (SELECT x.id, x.nlink AS had, " + names + " AS has FROM extents x WHERE x.nlink > 1 AND x.state = 'Active' AND x.nlink > " + names + ") " +
                (mutate
                    ? "UPDATE extents x SET nlink = GREATEST(s.has, 1) FROM short s WHERE x.id = s.id RETURNING x.id, x.container_id, x.object_id, x.object_key, s.had;"
                    : "SELECT x.id, x.container_id, x.object_id, x.object_key, s.had FROM extents x JOIN short s ON x.id = s.id;")))
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false))
                {
                    found.Add(new Extent
                    {
                        Id = reader.GetString(0),
                        ContainerId = reader.GetString(1),
                        ObjectId = reader.GetInt64(2),
                        Key = PostgresqlKeys.Read(reader, 3),
                        Posix = new PosixAttributes { LinkCount = reader.GetInt32(4) }
                    });
                }
            }
            return found;
        }

        /// <inheritdoc />
        public async Task<bool> ApplyAttributesAsync(string versionRowId, PosixAttributes? posix, long changeCounter, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(versionRowId)) throw new ArgumentNullException(nameof(versionRowId));
            PosixAttributes effective = posix ?? PosixAttributes.Defaults;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "UPDATE extents SET mode = @m, uid = @u, gid = @g, dos_attributes = @d, nlink = @n, ctime_utc = @c, birth_utc = COALESCE(@b, birth_utc), " +
                "version = @v, manifested = true WHERE id = @id AND version < @v;"))
            {
                cmd.Parameters.AddWithValue("id", versionRowId);
                cmd.Parameters.AddWithValue("m", effective.Mode);
                cmd.Parameters.AddWithValue("u", effective.Uid);
                cmd.Parameters.AddWithValue("g", effective.Gid);
                cmd.Parameters.AddWithValue("d", effective.DosAttributes);
                cmd.Parameters.AddWithValue("n", effective.LinkCount);
                cmd.Parameters.Add(new NpgsqlParameter("c", NpgsqlDbType.TimestampTz) { Value = effective.ChangedUtc.HasValue ? DateTime.SpecifyKind(effective.ChangedUtc.Value, DateTimeKind.Utc) : DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("b", NpgsqlDbType.TimestampTz) { Value = effective.BirthUtc.HasValue ? DateTime.SpecifyKind(effective.BirthUtc.Value, DateTimeKind.Utc) : DBNull.Value });
                cmd.Parameters.AddWithValue("v", changeCounter);
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) > 0;
            }
        }

        /// <inheritdoc />
        public async Task AdvanceSegmentsAsync(long highest, CancellationToken token = default)
        {
            if (highest < 1) return;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT setval('manifest_segment_seq', @n) FROM manifest_segment_seq s WHERE s.last_value < @n;"))
            {
                cmd.Parameters.AddWithValue("n", highest);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<int> RepairObjectIdsAsync(IReadOnlyCollection<string> allocatedRowIds, CancellationToken token = default)
        {
            if (allocatedRowIds == null) throw new ArgumentNullException(nameof(allocatedRowIds));
            string[] ids = new List<string>(allocatedRowIds).ToArray();
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                const string advance =
                    "SELECT setval('object_id_seq', GREATEST((SELECT COALESCE(max(object_id), 0) FROM extents), (SELECT COALESCE(max(root_object_id), 0) FROM containers), " +
                    "(SELECT last_value FROM object_id_seq), 1));";
                await using (NpgsqlCommand cmd = new NpgsqlCommand(advance, connection, tx)) await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);

                int repaired = 0;
                if (ids.Length > 0)
                {
                    // An ID the rebuild allocated that another key's file also names: the key that named it keeps it.
                    await using (NpgsqlCommand cmd = new NpgsqlCommand(
                        "WITH clash AS (SELECT DISTINCT a.container_id, a.object_key FROM extents a WHERE a.id = ANY(@ids) AND EXISTS (" +
                        "SELECT 1 FROM extents b WHERE b.object_id = a.object_id AND (b.container_id <> a.container_id OR b.object_key <> a.object_key))), " +
                        "fresh AS (SELECT container_id, object_key, nextval('object_id_seq') AS oid FROM clash) " +
                        "UPDATE extents e SET object_id = f.oid FROM fresh f WHERE e.id = ANY(@ids) AND e.container_id = f.container_id AND e.object_key = f.object_key;", connection, tx))
                    {
                        cmd.Parameters.AddWithValue("ids", ids);
                        repaired = await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }
                    await using (NpgsqlCommand cmd = new NpgsqlCommand(advance, connection, tx)) await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                }
                await tx.CommitAsync(token).ConfigureAwait(false);
                return repaired;
            }
        }

        #endregion

        #region Private-Methods

        private static async Task<long> NextSegmentAsync(NpgsqlConnection connection, NpgsqlTransaction? tx, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT nextval('manifest_segment_seq');", connection, tx))
            {
                return Convert.ToInt64(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false));
            }
        }

        // FP4.10: the segments before the checkpoint go, and with them the Links records, so it has one for every hard-linked file.
        private static async Task AddLinksAsync(NpgsqlConnection connection, NpgsqlTransaction tx, ManifestSegment segment, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "SELECT x.object_id, x.id, x.version, p.path FROM extents x JOIN entries e ON e.object_id = x.object_id AND NOT e.is_marker " +
                "CROSS JOIN LATERAL (SELECT pepperx_entry_path(e.entry_id) AS path) p " +
                "WHERE x.container_id = @cid AND x.nlink > 1 AND x.state = 'Active' AND x.value_type = 0 AND p.path IS NOT NULL ORDER BY x.object_id, p.path;", connection, tx))
            {
                cmd.Parameters.AddWithValue("cid", segment.ContainerId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    ManifestRecord? links = null;
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        long objectId = reader.GetInt64(0);
                        if (links == null || links.ObjectId != objectId)
                        {
                            links = new ManifestRecord
                            {
                                Kind = ManifestRecordKindEnum.Links,
                                ObjectId = objectId,
                                ContainerId = segment.ContainerId,
                                VersionRowId = reader.GetString(1),
                                ChangeCounter = reader.GetInt64(2),
                                NamesBase64 = new List<string>()
                            };
                            segment.Records.Add(links);
                        }
                        links.NamesBase64!.Add(RedisKeyCodec.ToBase64(PostgresqlKeys.Read(reader, 3)));
                    }
                }
            }
        }

        private static async Task<bool> ExistsAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string id, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM extents WHERE id = @id);", connection, tx))
            {
                cmd.Parameters.AddWithValue("id", id);
                return await cmd.ExecuteScalarAsync(token).ConfigureAwait(false) is true;
            }
        }

        private static async Task<Dictionary<string, Extent>> ReadManifestedAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string containerId, CancellationToken token)
        {
            Dictionary<string, Extent> rows = new Dictionary<string, Extent>(StringComparer.Ordinal);
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "SELECT " + PostgresqlExtentMethods.Columns + " FROM extents WHERE container_id = @cid AND manifested AND state IN ('Active', 'Noncurrent');", connection, tx))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        Extent row = Converters.ReadExtent(reader);
                        row.Labels = new List<string>();
                        row.Tags = new Dictionary<string, string>();
                        rows[row.Id] = row;
                    }
                }
            }
            if (rows.Count == 0) return rows;

            string[] ids = new List<string>(rows.Keys).ToArray();
            await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT extent_id, label FROM extent_labels WHERE extent_id = ANY(@ids);", connection, tx))
            {
                cmd.Parameters.AddWithValue("ids", ids);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) rows[reader.GetString(0)].Labels.Add(reader.GetString(1));
                }
            }
            await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT extent_id, tag_key, tag_value FROM extent_tags WHERE extent_id = ANY(@ids);", connection, tx))
            {
                cmd.Parameters.AddWithValue("ids", ids);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) rows[reader.GetString(0)].Tags[reader.GetString(1)] = reader.GetString(2);
                }
            }
            await PostgresqlObjectAttributes.HydrateAsync(sql => new NpgsqlCommand(sql, connection, tx), rows, false, token).ConfigureAwait(false);
            return rows;
        }

        private static async Task<Dictionary<string, List<ContentPiece>>> ReadPiecesAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string containerId, CancellationToken token)
        {
            Dictionary<string, List<ContentPiece>> pieces = new Dictionary<string, List<ContentPiece>>(StringComparer.Ordinal);
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "SELECT p.version_row_id, p.object_offset, p.length, p.extent_id, p.extent_offset, p.crc32c FROM content_pieces p JOIN extents v ON v.id = p.version_row_id " +
                "WHERE v.container_id = @cid AND v.manifested AND v.state IN ('Active', 'Noncurrent') ORDER BY p.version_row_id, p.piece_index;", connection, tx))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        string id = reader.GetString(0);
                        List<ContentPiece>? list;
                        if (!pieces.TryGetValue(id, out list))
                        {
                            list = new List<ContentPiece>();
                            pieces[id] = list;
                        }
                        list.Add(new ContentPiece(reader.GetInt64(1), reader.GetInt64(2), reader.GetString(3), reader.GetInt64(4),
                            reader.IsDBNull(5) ? null : unchecked((uint)reader.GetInt32(5))));
                    }
                }
            }
            return pieces;
        }

        #endregion
    }
}
