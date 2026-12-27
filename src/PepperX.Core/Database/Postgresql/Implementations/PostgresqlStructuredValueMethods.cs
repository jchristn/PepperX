namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Database.Postgresql.Queries;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Json;
    using PepperX.Core.DataTypes.Vectors;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;

    /// <summary>
    /// The <c>extents</c>-row side of structured values in Durable mode: creating a value's row, recording a
    /// change (version and counters), reading a whole value consistently for its snapshot, and restoring a value
    /// from a snapshot. This type is thread-safe.
    /// </summary>
    public sealed class PostgresqlStructuredValueMethods : IStructuredValueMethods
    {
        #region Private-Members

        private static readonly string _SnapshotLockNamespace = "pepperx/snapshot";
        private readonly NpgsqlDataSource _DataSource;
        private readonly NpgsqlDataSource _ClaimSource;
        private readonly PostgresqlHashMethods _Hashes;
        private readonly PostgresqlListMethods _Lists;
        private readonly PostgresqlSetMethods _Sets;
        private readonly PostgresqlSortedSetMethods _SortedSets;
        private readonly PostgresqlStreamMethods _Streams;
        private readonly PostgresqlJsonMethods _Json = new PostgresqlJsonMethods();
        private readonly PostgresqlVectorSetMethods _VectorSets = new PostgresqlVectorSetMethods();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate structured value methods.
        /// </summary>
        /// <param name="dataSource">Data source.</param>
        /// <param name="claimSource">Data source of the snapshot claims.</param>
        /// <param name="hashes">Hash row methods.</param>
        /// <param name="lists">List row methods.</param>
        /// <param name="sets">Set row methods.</param>
        /// <param name="sortedSets">Sorted-set row methods.</param>
        /// <param name="streams">Stream row methods.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public PostgresqlStructuredValueMethods(NpgsqlDataSource dataSource, NpgsqlDataSource claimSource, PostgresqlHashMethods hashes, PostgresqlListMethods lists, PostgresqlSetMethods sets, PostgresqlSortedSetMethods sortedSets, PostgresqlStreamMethods streams)
        {
            _DataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
            _ClaimSource = claimSource ?? throw new ArgumentNullException(nameof(claimSource));
            _Hashes = hashes ?? throw new ArgumentNullException(nameof(hashes));
            _Lists = lists ?? throw new ArgumentNullException(nameof(lists));
            _Sets = sets ?? throw new ArgumentNullException(nameof(sets));
            _SortedSets = sortedSets ?? throw new ArgumentNullException(nameof(sortedSets));
            _Streams = streams ?? throw new ArgumentNullException(nameof(streams));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Create the extents row of a new structured value inside the command's transaction (the caller holds
        /// the key lock). An expired row still holding the key is tombstoned first. The new row continues the
        /// key's version, starts with the counters given on <paramref name="extent"/>, and counts as one object
        /// in its container. Leave <see cref="Extent.StorageLocation"/> empty: the snapshot writer sets it.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">The command's transaction.</param>
        /// <param name="extent">The row to create; <see cref="Extent.ValueType"/> must not be String.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The created row, with its version set.</returns>
        /// <exception cref="ArgumentException">The extent is a string.</exception>
        public async Task<Extent> CreateAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Extent extent, CancellationToken token = default)
        {
            if (extent == null) throw new ArgumentNullException(nameof(extent));
            if (extent.ValueType == ValueTypeEnum.String) throw new ArgumentException("A structured value cannot be a string.", nameof(extent));

            extent.State = ExtentStateEnum.Active;
            extent.SizeBytes = extent.MemberBytes;
            long priorVersion = await PostgresqlExtentMethods.TombstoneExpiredAsync(connection, transaction, extent.ContainerId, extent.Key, token).ConfigureAwait(false);
            extent.Version = PostgresqlExtentMethods.NextVersion(extent.Version, priorVersion);
            await PostgresqlExtentMethods.InsertExtentAsync(connection, transaction, extent, token).ConfigureAwait(false);
            await PostgresqlExtentMethods.AdjustCountersAsync(connection, transaction, extent.ContainerId, 1, extent.SizeBytes, token).ConfigureAwait(false);
            return extent;
        }

        /// <summary>
        /// Read the live active row of a key and lock it until the transaction ends.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">The command's transaction.</param>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The row (without labels and tags), or null when the key is absent or expired.</returns>
        public async Task<Extent?> ReadActiveForUpdateAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string containerId, string key, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT " + PostgresqlExtentMethods.KeyedColumns + StructuredValueQueries.ReadActiveForUpdateWhere, connection, transaction))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", key));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
                    return Converters.ReadExtent(reader);
                }
            }
        }

        /// <summary>
        /// Record one change to a structured value: bump its version, apply the member deltas, stamp
        /// <c>last_update_utc</c> (which makes its snapshot stale), keep <c>size_bytes</c> equal to
        /// <c>member_bytes</c>, and move the container byte counter by the same delta. Every engine write calls
        /// this exactly once per command per value it changed, before commit.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">The command's transaction.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="memberCountDelta">Change in member count.</param>
        /// <param name="memberBytesDelta">Change in member bytes (see <see cref="PostgresqlMemberBytes"/>).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The counters after the change.</returns>
        /// <exception cref="InvalidOperationException">No row has the extent id.</exception>
        public Task<StructuredValueCounters> TouchAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string extentId, long memberCountDelta, long memberBytesDelta, CancellationToken token = default)
        {
            return TouchCoreAsync(StructuredValueQueries.Touch, connection, transaction, extentId, memberCountDelta, memberBytesDelta, token);
        }

        /// <summary>
        /// As <see cref="TouchAsync"/>, leaving the container byte counter to the caller: a transaction of many commands
        /// applies it once, at its end, instead of holding the counter's row for as long as it runs.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">The command's transaction.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="memberCountDelta">Change in member count.</param>
        /// <param name="memberBytesDelta">Change in member bytes (see <see cref="PostgresqlMemberBytes"/>).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The counters after the change.</returns>
        /// <exception cref="ConcurrentModificationException">No live row has the extent id.</exception>
        public Task<StructuredValueCounters> TouchRowAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string extentId, long memberCountDelta, long memberBytesDelta, CancellationToken token = default)
        {
            return TouchCoreAsync(StructuredValueQueries.TouchRow, connection, transaction, extentId, memberCountDelta, memberBytesDelta, token);
        }

        /// <summary>
        /// Set a structured row's encoding hint inside the command's transaction.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">The command's transaction.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="hint">Hint, or null to clear it.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task SetEncodingHintAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string extentId, string? hint, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(StructuredValueQueries.SetEncodingHint, connection, transaction))
            {
                cmd.Parameters.AddWithValue("id", extentId);
                cmd.Parameters.Add(new NpgsqlParameter("hint", NpgsqlTypes.NpgsqlDbType.Varchar) { Value = (object?)hint ?? DBNull.Value });
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<StructuredValueSnapshot?> ReadSnapshotAsync(string extentId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(extentId)) throw new ArgumentNullException(nameof(extentId));

            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, token).ConfigureAwait(false))
            {
                Extent? extent = null;
                await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT " + PostgresqlExtentMethods.Columns + StructuredValueQueries.ReadActiveStructuredByIdWhere, connection, tx))
                {
                    cmd.Parameters.AddWithValue("id", extentId);
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        if (await reader.ReadAsync(token).ConfigureAwait(false)) extent = Converters.ReadExtent(reader);
                    }
                }
                if (extent == null) return null;

                ValueEnvelope? value = await ReadValueAsync(connection, tx, extent, token).ConfigureAwait(false);
                if (value == null) return null;

                await using (NpgsqlCommand cmd = new NpgsqlCommand(StructuredValueQueries.Labels, connection, tx))
                {
                    cmd.Parameters.AddWithValue("id", extentId);
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false)) extent.Labels.Add(reader.GetString(0));
                    }
                }
                await using (NpgsqlCommand cmd = new NpgsqlCommand(StructuredValueQueries.Tags, connection, tx))
                {
                    cmd.Parameters.AddWithValue("id", extentId);
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false)) extent.Tags[reader.GetString(0)] = reader.GetString(1);
                    }
                }

                await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
                value.Count = value.PresentCount();
                return new StructuredValueSnapshot(extent, value);
            }
        }

        /// <inheritdoc />
        public async Task<bool> MarkSnapshotWrittenAsync(string extentId, long version, string storageLocation, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(extentId)) throw new ArgumentNullException(nameof(extentId));
            if (String.IsNullOrEmpty(storageLocation)) throw new ArgumentNullException(nameof(storageLocation));

            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(StructuredValueQueries.MarkSnapshot))
            {
                cmd.Parameters.AddWithValue("id", extentId);
                cmd.Parameters.AddWithValue("ver", version);
                cmd.Parameters.AddWithValue("loc", storageLocation);
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result != null && result != DBNull.Value;
            }
        }

        /// <inheritdoc />
        public async Task<bool> MarkSnapshotStaleAsync(string extentId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(extentId)) throw new ArgumentNullException(nameof(extentId));

            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(StructuredValueQueries.MarkStale))
            {
                cmd.Parameters.AddWithValue("id", extentId);
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result != null && result != DBNull.Value;
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<Extent>> ListStaleSnapshotsAsync(TimeSpan unchangedFor, int limit, CancellationToken token = default)
        {
            if (limit < 1) limit = 1;
            if (unchangedFor < TimeSpan.Zero) unchangedFor = TimeSpan.Zero;

            List<Extent> results = new List<Extent>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + PostgresqlExtentMethods.Columns + StructuredValueQueries.ListStaleWhere))
            {
                cmd.Parameters.AddWithValue("age", unchangedFor);
                cmd.Parameters.AddWithValue("limit", limit);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) results.Add(Converters.ReadExtent(reader));
                }
            }
            return results;
        }

        /// <inheritdoc />
        public async Task<long> CountStaleSnapshotsAsync(CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(StructuredValueQueries.CountStale))
            {
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result == null || result == DBNull.Value ? 0 : Convert.ToInt64(result);
            }
        }

        /// <inheritdoc />
        public async Task<Dictionary<ValueTypeEnum, long>> CountKeysByTypeAsync(CancellationToken token = default)
        {
            Dictionary<ValueTypeEnum, long> counts = new Dictionary<ValueTypeEnum, long>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(StructuredValueQueries.CountKeysByType))
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false))
                {
                    ValueTypeEnum type = (ValueTypeEnum)Convert.ToInt32(reader.GetValue(0));
                    counts[type] = reader.GetInt64(1);
                }
            }
            return counts;
        }

        /// <inheritdoc />
        public async Task<long> CountSearchIndexesAsync(CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(SearchQueries.CountIndexes))
            {
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result == null || result == DBNull.Value ? 0 : Convert.ToInt64(result);
            }
        }

        /// <inheritdoc />
        public async Task<IAsyncDisposable?> TryClaimSnapshotAsync(string extentId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(extentId)) throw new ArgumentNullException(nameof(extentId));

            // A transaction-scoped lock on a dedicated connection: released when the claim is disposed, and
            // also if the connection breaks, so a crashed writer never strands a claim. The connection is not one of
            // the main pool: who holds a claim waits for that pool, and claims that fill it would wait forever.
            NpgsqlConnection connection = await _ClaimSource.OpenConnectionAsync(token).ConfigureAwait(false);
            NpgsqlTransaction? tx = null;
            try
            {
                tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false);
                bool taken;
                await using (NpgsqlCommand cmd = new NpgsqlCommand(KeyLockQueries.TryAcquire, connection, tx))
                {
                    cmd.Parameters.AddWithValue("id", KeyLockOrder.LockId(_SnapshotLockNamespace, extentId));
                    object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                    taken = result is bool b && b;
                }

                if (taken) return new SnapshotClaim(connection, tx);

                await tx.DisposeAsync().ConfigureAwait(false);
                await connection.DisposeAsync().ConfigureAwait(false);
                return null;
            }
            catch
            {
                if (tx != null) await tx.DisposeAsync().ConfigureAwait(false);
                await connection.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        /// <inheritdoc />
        public async Task<Extent> RestoreAsync(Extent extent, ValueEnvelope value, CancellationToken token = default)
        {
            await RestoreCoreAsync(extent, value, false, token).ConfigureAwait(false);
            return extent;
        }

        /// <summary>
        /// Restore a structured value from a backup (D37): like <see cref="RestoreAsync"/>, but any live value at the
        /// key is tombstoned in the same transaction, and the new value has no snapshot yet (the snapshot writer
        /// writes one).
        /// </summary>
        /// <param name="extent">The row to create.</param>
        /// <param name="value">Every member of the value.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The tombstoned rows (Deleting), for the caller to reclaim.</returns>
        internal Task<List<Extent>> RestoreReplacingAsync(Extent extent, ValueEnvelope value, CancellationToken token)
        {
            return RestoreCoreAsync(extent, value, true, token);
        }

        private async Task<List<Extent>> RestoreCoreAsync(Extent extent, ValueEnvelope value, bool replace, CancellationToken token)
        {
            if (extent == null) throw new ArgumentNullException(nameof(extent));
            if (value == null) throw new ArgumentNullException(nameof(value));
            if (extent.ValueType != value.ValueType) throw new ArgumentException("The value is a " + value.ValueType + " but the extent is a " + extent.ValueType + ".", nameof(value));

            DateTime now = DateTime.UtcNow;
            List<HashFieldEntry>? liveFields = null;
            Dictionary<byte[], DateTime?>? liveMembers = null;
            byte[]? jsonDocument = null;
            long count;
            long bytes = 0;
            switch (value)
            {
                case HashEnvelope h:
                    liveFields = new List<HashFieldEntry>(h.Fields.Count);
                    foreach (HashFieldEntry f in h.Fields)
                    {
                        if (f.ExpiresUtc.HasValue && f.ExpiresUtc.Value <= now) continue;
                        liveFields.Add(f);
                        bytes += PostgresqlMemberBytes.HashField(f.Field, f.Value);
                    }
                    count = liveFields.Count;
                    break;
                case ListEnvelope l:
                    foreach (byte[] e in l.Elements) bytes += PostgresqlMemberBytes.ListElement(e);
                    count = l.Elements.Count;
                    break;
                case SetEnvelope s:
                    if (s.MemberExpiries.Count == 0)
                    {
                        foreach (byte[] m in s.Members) bytes += PostgresqlMemberBytes.SetMember(m);
                        count = s.Members.Count;
                        break;
                    }
                    {
                        // Members with an expiry keep it (D36); one already past is left out, as hash fields are.
                        Dictionary<byte[], DateTime> expiries = s.ExpiryIndex();
                        liveMembers = new Dictionary<byte[], DateTime?>(s.Members.Count, ByteOrder.Instance);
                        foreach (byte[] m in s.Members)
                        {
                            DateTime at;
                            bool has = expiries.TryGetValue(m, out at);
                            if (has && at <= now) continue;
                            liveMembers[m] = has ? at : (DateTime?)null;
                            bytes += PostgresqlMemberBytes.SetMember(m);
                        }
                        count = liveMembers.Count;
                    }
                    break;
                case SortedSetEnvelope z:
                    foreach (SortedSetEntry e in z.Entries) bytes += PostgresqlMemberBytes.SortedSetMember(e.Member);
                    count = z.Entries.Count;
                    break;
                case StreamEnvelope x:
                    foreach (StreamEntry e in x.Entries) bytes += PostgresqlMemberBytes.StreamEntry(e.Fields);
                    count = x.Entries.Count;
                    break;
                case JsonEnvelope j:
                    {
                        JsonValue root = JsonDocumentCodec.Decode(j.Document);
                        jsonDocument = JsonDocumentCodec.Encode(root);
                        bytes = jsonDocument.LongLength;
                        count = root.NodeCount();
                        break;
                    }
                case PepperX.Core.DataTypes.TimeSeries.TimeSeriesEnvelope t:
                    PepperX.Core.DataTypes.TimeSeries.TimeSeriesMeta meta = PepperX.Core.DataTypes.TimeSeries.TimeSeriesEnvelopeCodec.RestoreMeta(t);
                    count = meta.TotalSamples;
                    bytes = PostgresqlTimeSeriesMethods.AccountedBytes(meta);
                    break;
                case PepperX.Core.DataTypes.Probabilistic.SketchEnvelope k:
                    bytes = k.Sketch.ImageLength;
                    count = 1;
                    break;
                case VectorSetEnvelope v:
                    foreach (VectorSetElementRow row in VectorSetRowCodec.ToElementRows(v)) bytes += VectorSetRowCodec.RowBytes(row);
                    count = v.Entries.Count;
                    break;
                default:
                    throw new NotSupportedException("Restoring a " + value.ValueType + " is not supported yet.");
            }

            // Redis has no empty hashes, lists, sets, or sorted sets; a stream may be empty (XGROUP CREATE MKSTREAM).
            if (count == 0 && value.ValueType != ValueTypeEnum.Stream && value.ValueType != ValueTypeEnum.TimeSeries) throw new ArgumentException("A " + value.ValueType + " cannot be empty.", nameof(value));

            extent.State = ExtentStateEnum.Active;
            extent.MemberCount = count;
            extent.MemberBytes = bytes;
            extent.SizeBytes = bytes;
            extent.LastUpdateUtc = now;
            extent.SnapshotUtc = replace ? (DateTime?)null : now;
            if (replace) extent.StorageLocation = String.Empty;

            List<Extent> tombstoned = new List<Extent>();
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                long countDelta = 1;
                long byteDelta = bytes;
                if (replace)
                {
                    await PostgresqlExtentMethods.LockKeyAsync(connection, tx, extent.ContainerId, extent.Key, token).ConfigureAwait(false);
                    ContainerVersioningStateEnum versioning = await PostgresqlVersioning.ReadStateAsync(connection, tx, extent.ContainerId, token).ConfigureAwait(false);
                    if (PostgresqlVersioning.IsVersioned(versioning))
                    {
                        // Versioned (D10, V25): the current value is retired by the versioning rules, as a write retires
                        // it (a structured value stays as a noncurrent version), so replaying a backup's history in
                        // version order rebuilds the key's chain. The restored version keeps a valid version ID the
                        // caller set (an enabled container), otherwise it gets a new one.
                        VersionRetireOutcome outcome = await PostgresqlVersioning.RetireAsync(connection, tx, extent.ContainerId, extent.Key, versioning, RetireScopeEnum.All, true, false, false, token).ConfigureAwait(false);
                        PostgresqlVersioning.AssignVersionId(extent, versioning);
                        extent.Version = PostgresqlExtentMethods.NextVersion(extent.Version, PostgresqlVersioning.PriorVersionAfter(outcome));
                        countDelta -= outcome.ActiveCount;
                        byteDelta -= outcome.ActiveBytes;
                        tombstoned.AddRange(outcome.AllReclaimed());
                    }
                    else
                    {
                        extent.VersionId = Constants.NullVersionId;
                        await using (NpgsqlCommand tomb = new NpgsqlCommand(Queries.ExtentReferenceQueries.TombstoneKeyReturning + PostgresqlExtentMethods.KeyedColumns + ";", connection, tx))
                        {
                            tomb.Parameters.AddWithValue("cid", extent.ContainerId);
                            tomb.Parameters.Add(PostgresqlKeys.Param("key", extent.Key));
                            await using (NpgsqlDataReader reader = await tomb.ExecuteReaderAsync(token).ConfigureAwait(false))
                            {
                                while (await reader.ReadAsync(token).ConfigureAwait(false)) tombstoned.Add(Converters.ReadExtent(reader));
                            }
                        }
                        long priorVersion = -1;
                        foreach (Extent old in tombstoned)
                        {
                            countDelta -= 1;
                            byteDelta -= old.SizeBytes;
                            priorVersion = Math.Max(priorVersion, old.Version);
                        }
                        extent.Version = PostgresqlExtentMethods.NextVersion(extent.Version, priorVersion);
                    }
                }

                await PostgresqlExtentMethods.InsertExtentAsync(connection, tx, extent, token).ConfigureAwait(false);
                switch (value)
                {
                    case HashEnvelope:
                        await _Hashes.InsertManyAsync(connection, extent.Id, liveFields!, token).ConfigureAwait(false);
                        break;
                    case ListEnvelope l:
                        await _Lists.InsertManyAsync(connection, extent.Id, l.Elements, token).ConfigureAwait(false);
                        break;
                    case SetEnvelope s:
                        if (liveMembers != null) await _Sets.AddManyEachExpiryAsync(connection, tx, extent.Id, liveMembers, token).ConfigureAwait(false);
                        else await _Sets.InsertManyAsync(connection, extent.Id, s.Members, token).ConfigureAwait(false);
                        break;
                    case SortedSetEnvelope z:
                        await _SortedSets.InsertManyAsync(connection, extent.Id, z.Entries, token).ConfigureAwait(false);
                        break;
                    case StreamEnvelope x:
                        await _Streams.InsertAllAsync(connection, tx, extent.Id, x, token).ConfigureAwait(false);
                        break;
                    case JsonEnvelope:
                        await _Json.WriteAsync(connection, tx, extent.Id, jsonDocument!, token).ConfigureAwait(false);
                        break;
                    case PepperX.Core.DataTypes.TimeSeries.TimeSeriesEnvelope t:
                        await PostgresqlTimeSeriesMethods.InsertEnvelopeAsync(connection, tx, extent.Id, extent.ContainerId, extent.Key, t, true, token).ConfigureAwait(false);
                        break;
                    case PepperX.Core.DataTypes.Probabilistic.SketchEnvelope k:
                        await PostgresqlSketchMethods.WriteAllAsync(connection, tx, extent.Id, k.Sketch, token).ConfigureAwait(false);
                        break;
                    case VectorSetEnvelope v:
                        await _VectorSets.InsertEnvelopeAsync(connection, tx, extent.Id, v, token).ConfigureAwait(false);
                        break;
                }
                await PostgresqlExtentMethods.AdjustCountersAsync(connection, tx, extent.ContainerId, countDelta, byteDelta, token).ConfigureAwait(false);
                await Jobs.JobFence.CommitAsync(connection, tx, token).ConfigureAwait(false);
                await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            }

            return tombstoned;
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// Read a whole structured value inside a caller's transaction (the snapshot writer's, or a backup's
        /// point-in-time read).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="tx">Transaction.</param>
        /// <param name="extent">The value's row.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The value, or null for a type whose snapshots arrive in a later phase.</returns>
        internal async Task<ValueEnvelope?> ReadValueAsync(NpgsqlConnection connection, NpgsqlTransaction tx, Extent extent, CancellationToken token)
        {
            switch (extent.ValueType)
            {
                case ValueTypeEnum.Hash:
                    return new HashEnvelope { Fields = await _Hashes.ReadAllAsync(connection, tx, extent.Id, false, token).ConfigureAwait(false) };
                case ValueTypeEnum.List:
                    return new ListEnvelope { Elements = await _Lists.ReadAllAsync(connection, tx, extent.Id, token).ConfigureAwait(false) };
                case ValueTypeEnum.Set:
                    {
                        SetEnvelope set = new SetEnvelope();
                        foreach (KeyValuePair<byte[], DateTime?> row in await _Sets.ReadAllWithExpiryAsync(connection, tx, extent.Id, token).ConfigureAwait(false))
                        {
                            set.Members.Add(row.Key);
                            if (row.Value.HasValue) set.MemberExpiries.Add(new SetMemberExpiry(row.Key, row.Value.Value));
                        }
                        return set;
                    }
                case ValueTypeEnum.SortedSet:
                    return new SortedSetEnvelope { Entries = await _SortedSets.ReadAllAsync(connection, tx, extent.Id, token).ConfigureAwait(false) };
                case ValueTypeEnum.Stream:
                    return await _Streams.ReadAllAsync(connection, tx, extent.Id, token).ConfigureAwait(false);
                case ValueTypeEnum.Json:
                    {
                        byte[]? document = await _Json.ReadAsync(connection, tx, extent.Id, token).ConfigureAwait(false);
                        return document == null ? null : new JsonEnvelope { Document = JsonDocumentCodec.StoredText(document) };
                    }
                case ValueTypeEnum.TimeSeries:
                    return await PostgresqlTimeSeriesMethods.ReadEnvelopeAsync(connection, tx, extent.Id, extent.ContainerId, extent.Key, DateTime.UtcNow, token).ConfigureAwait(false);
                case ValueTypeEnum.BloomFilter:
                case ValueTypeEnum.CuckooFilter:
                case ValueTypeEnum.CountMinSketch:
                case ValueTypeEnum.TopK:
                case ValueTypeEnum.TDigest:
                    PepperX.Core.DataTypes.Probabilistic.ProbabilisticSketch? sketch = await PostgresqlSketchMethods.LoadAsync(connection, tx, extent.Id, extent.ValueType, token).ConfigureAwait(false);
                    return sketch == null ? null : new PepperX.Core.DataTypes.Probabilistic.SketchEnvelope(sketch);
                case ValueTypeEnum.VectorSet:
                    return await _VectorSets.ReadEnvelopeAsync(connection, tx, extent.Id, token).ConfigureAwait(false);
                default:
                    // The other Redis 8 types gain snapshots in their own phases (M11A to M11D).
                    return null;
            }
        }

        private static async Task<StructuredValueCounters> TouchCoreAsync(string sql, NpgsqlConnection connection, NpgsqlTransaction transaction, string extentId, long memberCountDelta, long memberBytesDelta, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(sql, connection, transaction))
            {
                cmd.Parameters.AddWithValue("id", extentId);
                cmd.Parameters.AddWithValue("dc", memberCountDelta);
                cmd.Parameters.AddWithValue("db", memberBytesDelta);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) throw new ConcurrentModificationException("The value of extent " + extentId + " was removed by a concurrent operation; retry the operation.");
                    return new StructuredValueCounters(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2));
                }
            }
        }

        #endregion

        #region Private-Classes

        private sealed class SnapshotClaim : IAsyncDisposable
        {
            private readonly NpgsqlConnection _Connection;
            private readonly NpgsqlTransaction _Transaction;
            private int _Disposed;

            internal SnapshotClaim(NpgsqlConnection connection, NpgsqlTransaction transaction)
            {
                _Connection = connection;
                _Transaction = transaction;
            }

            public async ValueTask DisposeAsync()
            {
                if (Interlocked.Exchange(ref _Disposed, 1) != 0) return;
                try
                {
                    await _Transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // A broken connection already released the lock.
                }
                await _Transaction.DisposeAsync().ConfigureAwait(false);
                await _Connection.DisposeAsync().ConfigureAwait(false);
            }
        }

        #endregion
    }
}
