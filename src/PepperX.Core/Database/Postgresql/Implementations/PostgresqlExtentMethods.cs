namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// PostgreSQL implementation of extent data access. Container counters are maintained transactionally:
    /// create increments, tombstone decrements, replace applies the byte delta, and purge does not change
    /// them.
    /// </summary>
    public sealed partial class PostgresqlExtentMethods : IExtentMethods
    {
        #region Private-Members

        internal const string Columns = "id, container_id, object_key, state, size_bytes, sha256, md5, etag, content_type, storage_driver, storage_location, has_metadata_object, created_utc, last_update_utc, expires_utc, value_type, version, member_count, member_bytes, snapshot_utc, encoding_hint, source_extent_id, file_extent_id, version_id, version_seq, is_delete_marker, noncurrent_since_utc, " + PostgresqlObjectAttributes.Columns + ", " + PostgresqlContentColumns.Columns;

        /// <summary>
        /// <see cref="Columns"/> with the requested key (<c>@key</c>) in place of the key the row was written under: a row read
        /// by key reports the key it was read by, whatever renames happened since it was written (FP3.1).
        /// </summary>
        internal const string KeyedColumns = "id, container_id, @key AS object_key, state, size_bytes, sha256, md5, etag, content_type, storage_driver, storage_location, has_metadata_object, created_utc, last_update_utc, expires_utc, value_type, version, member_count, member_bytes, snapshot_utc, encoding_hint, source_extent_id, file_extent_id, version_id, version_seq, is_delete_marker, noncurrent_since_utc, " + PostgresqlObjectAttributes.Columns + ", " + PostgresqlContentColumns.Columns;

        /// <summary>
        /// <see cref="Columns"/> with the current key of the row's object (built from the entry tree) in place of the key it was
        /// written under, which it keeps when the object has no entry.
        /// </summary>
        internal const string CurrentKeyColumns = "id, container_id, " + NamespaceSql.CurrentKey + " AS object_key, state, size_bytes, sha256, md5, etag, content_type, storage_driver, storage_location, has_metadata_object, created_utc, last_update_utc, expires_utc, value_type, version, member_count, member_bytes, snapshot_utc, encoding_hint, source_extent_id, file_extent_id, version_id, version_seq, is_delete_marker, noncurrent_since_utc, " + PostgresqlObjectAttributes.Columns + ", " + PostgresqlContentColumns.Columns;

        /// <summary>
        /// <see cref="Columns"/> for a join of <c>unnest(@keys) u(k)</c> with <c>extents</c>: each row reports the key it was read by.
        /// </summary>
        internal const string ManyKeyedColumns = "id, container_id, u.k AS object_key, state, size_bytes, sha256, md5, etag, content_type, storage_driver, storage_location, has_metadata_object, created_utc, last_update_utc, expires_utc, value_type, version, member_count, member_bytes, snapshot_utc, encoding_hint, source_extent_id, file_extent_id, version_id, version_seq, is_delete_marker, noncurrent_since_utc, " + PostgresqlObjectAttributes.Columns + ", " + PostgresqlContentColumns.Columns;
        private const string _Live = "(expires_utc IS NULL OR expires_utc > now())";
        private const string _ExpiredFlag = "(expires_utc IS NOT NULL AND expires_utc <= now()) AS expired";
        private const string _UniqueViolation = "23505";
        private const string _DeadlockDetected = "40P01";
        private const string _SerializationFailure = "40001";
        // True when no newer version (object or marker) of the row's key exists (ListObjectVersions IsLatest).
        private const string _IsLatest = "NOT EXISTS (SELECT 1 FROM extents n WHERE n.object_id = e.object_id AND n.version_seq > e.version_seq AND n.state IN ('Active', 'Noncurrent', 'DeleteMarker'))";
        // Key locks one sweep statement takes: PostgreSQL's lock table holds about 6,400 at its default settings.
        private const int _SweepLocks = 500;
        private static readonly Serialization.PepperXSerializer _Json = new Serialization.PepperXSerializer();
        private readonly NpgsqlDataSource _DataSource;
        private readonly NpgsqlDataSource _IntentSource;
        private readonly EntryCache? _EntryCache;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate extent methods.
        /// </summary>
        /// <param name="dataSource">Data source.</param>
        /// <param name="intentSource">Data source for write-intent rows (D37), or null to use <paramref name="dataSource"/>.
        /// A separate pool keeps a caller that already holds a connection (the data-type engine, inside its
        /// key-locked transaction) from starving the main pool when it records an intent before a file write.</param>
        /// <exception cref="ArgumentNullException"><paramref name="dataSource"/> is null.</exception>
        /// <param name="entryCache">The controller's entry cache (FP3.2), or null for none.</param>
        public PostgresqlExtentMethods(NpgsqlDataSource dataSource, NpgsqlDataSource? intentSource = null, EntryCache? entryCache = null)
        {
            _DataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
            _IntentSource = intentSource ?? dataSource;
            _EntryCache = entryCache;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<Extent> CreateAsync(Extent extent, CancellationToken token = default)
        {
            if (extent == null) throw new ArgumentNullException(nameof(extent));

            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                try
                {
                    // An expired-but-unswept row still holds the active-key unique index. It is invisible to
                    // every reader, so a no-overwrite create must treat the key as free: tombstone the expired
                    // row (the janitor or sweeper reclaims it) and release its counters in the same transaction.
                    // The key lock comes first, so the create cannot land between a transaction's read of the missing key
                    // and its write (E5.1).
                    ContainerVersioningStateEnum versioning = await LockKeyAsync(connection, tx, extent.ContainerId, extent.Key, null, true, token).ConfigureAwait(false);
                    if (PostgresqlVersioning.IsVersioned(versioning))
                    {
                        // Versioned (V1): an expired current row becomes a noncurrent version (with a delete marker
                        // when enabled, D2) and the new row is the next version of the key.
                        VersionRetireOutcome outcome = await PostgresqlVersioning.RetireAsync(connection, tx, extent.ContainerId, extent.Key, versioning, RetireScopeEnum.ExpiredOnly, true, false, false, token).ConfigureAwait(false);
                        PostgresqlVersioning.AssignVersionId(extent, versioning);
                        extent.Version = NextVersion(extent.Version, PostgresqlVersioning.PriorVersionAfter(outcome));
                        await InsertExtentAsync(connection, tx, extent, token).ConfigureAwait(false);
                        await AdjustCountersAsync(connection, tx, extent.ContainerId, 1 - outcome.ActiveCount, extent.SizeBytes - outcome.ActiveBytes, token).ConfigureAwait(false);
                        await Jobs.JobFence.CommitAsync(connection, tx, token).ConfigureAwait(false);
                        await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
                        PostgresqlVersioning.Record(outcome, versioning);
                        return extent;
                    }

                    extent.VersionId = Constants.NullVersionId;
                    long priorVersion = await TombstoneExpiredAsync(connection, tx, extent.ContainerId, extent.Key, token).ConfigureAwait(false);
                    extent.Version = NextVersion(extent.Version, priorVersion);
                    await InsertExtentAsync(connection, tx, extent, token).ConfigureAwait(false);
                    await AdjustCountersAsync(connection, tx, extent.ContainerId, 1, extent.SizeBytes, token).ConfigureAwait(false);
                    await Jobs.JobFence.CommitAsync(connection, tx, token).ConfigureAwait(false);
                    await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (PostgresException ex) when (PostgresqlNamespaceErrors.IsNamespaceError(ex))
                {
                    // The key cannot be a path here (F15), or a case-insensitive container holds the name in another case (F14).
                    throw PostgresqlNamespaceErrors.Translate(ex, null)!;
                }
                catch (PostgresException ex) when (ex.SqlState == _UniqueViolation)
                {
                    await tx.RollbackAsync(token).ConfigureAwait(false);
                    throw new ObjectAlreadyExistsException(extent.ContainerId, extent.Key);
                }
            }

            return extent;
        }

        /// <inheritdoc />
        public async Task<Extent?> ReadActiveAsync(string containerId, string key, CancellationToken token = default)
        {
            Extent? extent = await ReadActiveRowAsync(containerId, key, token).ConfigureAwait(false);
            if (extent != null) await HydrateAsync(new List<Extent> { extent }, true, token).ConfigureAwait(false);
            return extent;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyDictionary<long, Extent>> ReadCurrentRowsAsync(string containerId, IReadOnlyCollection<long> objectIds, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            ArgumentNullException.ThrowIfNull(objectIds);
            Dictionary<long, Extent> rows = new Dictionary<long, Extent>();
            if (objectIds.Count == 0) return rows;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT " + Columns + " FROM extents WHERE object_id = ANY(@oids) AND container_id = @cid AND state = 'Active' AND (expires_utc IS NULL OR expires_utc > now());"))
            {
                cmd.Parameters.AddWithValue("oids", objectIds.ToArray());
                cmd.Parameters.AddWithValue("cid", containerId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        Extent row = Converters.ReadExtent(reader);
                        rows[row.ObjectId] = row;
                    }
                }
            }
            return rows;
        }

        /// <inheritdoc />
        public async Task<Extent?> ReadCurrentByObjectIdAsync(long objectId, CancellationToken token = default)
        {
            if (objectId <= 0) return null;
            // F25: the object's name from the entry tree, not its stored key, which a rename job may not have rewritten yet.
            string? containerId = null;
            string? key = null;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT container_id, COALESCE(pepperx_object_path(object_id, false), object_key) FROM extents WHERE object_id = @oid AND state = 'Active' LIMIT 1;"))
            {
                cmd.Parameters.AddWithValue("oid", objectId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        containerId = reader.GetString(0);
                        key = PostgresqlKeys.Read(reader, 1);
                    }
                }
            }
            // F26: an object unlinked while open has no 'Active' row and is read through its nameless one.
            if (containerId == null || key == null) return await ReadUnlinkedByObjectIdAsync(objectId, token).ConfigureAwait(false);
            Extent? extent = await ReadActiveAsync(containerId, key, token).ConfigureAwait(false);
            if (extent != null && extent.ObjectId == objectId) return extent;

            // FP6: a hard-linked file whose first name was removed keeps that name in object_key; it is found by a name it
            // still has.
            string? path = null;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT pepperx_object_path(@oid, false);"))
            {
                cmd.Parameters.AddWithValue("oid", objectId);
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                if (value is byte[] bytes) path = RedisKeyCodec.Decode(bytes);
            }
            if (path == null || path.Length == 0 || path.EndsWith('/') || String.Equals(path, key, StringComparison.Ordinal)) return null;
            extent = await ReadActiveAsync(containerId, path, token).ConfigureAwait(false);
            return extent != null && extent.ObjectId == objectId ? extent : null;
        }

        /// <inheritdoc />
        public async Task<Extent?> ReadActiveRowAsync(string containerId, string key, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (key == null) throw new ArgumentNullException(nameof(key));

            Extent? extent = null;
            bool expired = false;
            // FP3.2: a cached resolution is used while the namespace generation is unchanged and the object current; the
            // statement reads the generation in the same snapshot as the resolution it caches.
            EntryCacheItem? cached = _EntryCache?.Get(containerId, key);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT " + KeyedColumns + PostgresqlShareModes.Denied + ", " + _ExpiredFlag + ", " + NamespaceSql.Generation + " AS ns_gen FROM extents WHERE container_id = @cid AND object_id = " +
                NamespaceSql.LiveObjectCached + " AND state = 'Active' LIMIT 1;"))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", key));
                cmd.Parameters.AddWithValue("coid", cached?.ObjectId ?? 0L);
                cmd.Parameters.AddWithValue("cgen", cached?.Generation ?? -1L);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        extent = Converters.ReadExtent(reader);
                        expired = reader.GetBoolean(reader.GetOrdinal("expired"));
                        int gen = reader.GetOrdinal("ns_gen");
                        if (_EntryCache != null && !reader.IsDBNull(gen) && (cached == null || cached.ObjectId != extent.ObjectId))
                            _EntryCache.Put(containerId, key, extent.ObjectId, reader.GetInt64(gen));
                    }
                }
            }
            if (extent == null && cached != null) _EntryCache!.Forget(containerId, key);

            // Expiry is evaluated against the database clock so every node agrees on the instant an object
            // stops being visible, independent of node clock skew.
            if (expired)
            {
                PepperXTelemetry.ExpiredOnRead();
                return null;
            }

            return extent;
        }

        /// <inheritdoc />
        public async Task RequireShareAsync(Extent extent, FileShareAccessEnum access, string client, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(extent);
            if (!PostgresqlShareModes.Denies(extent.ShareDenied, access)) return;
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                await PostgresqlShareModes.RequireAsync(connection, null, extent.ContainerId, extent.ObjectId, extent.Key, access, client, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<Extent?> ReadByIdAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));

            Extent? extent = null;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + Columns + " FROM extents WHERE id = @id LIMIT 1;"))
            {
                cmd.Parameters.AddWithValue("id", id);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(token).ConfigureAwait(false)) extent = Converters.ReadExtent(reader);
                }
            }

            if (extent != null) await HydrateAsync(new List<Extent> { extent }, true, token).ConfigureAwait(false);
            return extent;
        }

        /// <inheritdoc />
        public async Task<bool> ExistsActiveAsync(string containerId, string key, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (key == null) throw new ArgumentNullException(nameof(key));

            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT " + _ExpiredFlag + " FROM extents WHERE " + NamespaceSql.LiveKey + " AND state = 'Active' LIMIT 1;"))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", key));
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                if (result == null || result == DBNull.Value) return false;
                if (result is bool expired && expired)
                {
                    PepperXTelemetry.ExpiredOnRead();
                    return false;
                }
                return true;
            }
        }

        /// <inheritdoc />
        public Task<Extent?> MarkDeletingAsync(string containerId, string key, CancellationToken token = default)
        {
            return MarkDeletingAsync(containerId, key, false, token);
        }

        /// <inheritdoc />
        public Task<Extent?> MarkDeletingAsync(string containerId, string key, bool liveOnly, CancellationToken token = default)
        {
            return MarkDeletingAsync(containerId, key, liveOnly, false, null, token);
        }

        // deferOpen (F26): an object a file client holds open (a row of fs_opens names it) becomes 'Unlinked' instead of
        // 'Deleting', with its deferred delete recorded in the same statement; the caller must not reclaim it.
        // With a result (FP4.9), a key that is one of several names of an object loses only that name, and the result says so.
        private async Task<Extent?> MarkDeletingAsync(string containerId, string key, bool liveOnly, bool deferOpen, ExtentCurrentDeleteResult? oneName, CancellationToken token)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (key == null) throw new ArgumentNullException(nameof(key));

            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                Extent? extent = null;
                Jobs.JobFence? held;
                await using (NpgsqlBatch batch = new NpgsqlBatch(connection, tx))
                {
                    // The key lock first (E5.1), in the same round trip; the update sees what is committed once it has it.
                    NpgsqlBatchCommand advisory = new NpgsqlBatchCommand(Queries.SnapshotQueries.FenceAndKeyLock);
                    advisory.Parameters.AddWithValue("fence", containerId);
                    advisory.Parameters.AddWithValue("id", PepperX.Core.DataTypes.KeyLockOrder.LockId(containerId, key));
                    batch.BatchCommands.Add(advisory);
                    // FP6.8: before the row goes, which would hide it from the check.
                    string? shareClient = FileState.ShareModeScope.Client;
                    if (shareClient != null) batch.BatchCommands.Add(PostgresqlShareModes.ByKey(containerId, key, FileShareAccessEnum.Delete, shareClient));

                    NpgsqlBatchCommand tombstone = new NpgsqlBatchCommand(TombstoneSql(liveOnly, deferOpen, oneName != null));
                    tombstone.Parameters.AddWithValue("cid", containerId);
                    tombstone.Parameters.Add(PostgresqlKeys.Param("key", key));
                    batch.BatchCommands.Add(tombstone);
                    held = Jobs.JobFence.AddCheck(batch);

                    await using (NpgsqlDataReader reader = await batch.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        await reader.NextResultAsync(token).ConfigureAwait(false);
                        if (shareClient != null)
                        {
                            await PostgresqlShareModes.RequireNoneAsync(reader, key, FileShareAccessEnum.Delete, token).ConfigureAwait(false);
                            await reader.NextResultAsync(token).ConfigureAwait(false);
                        }
                        if (await reader.ReadAsync(token).ConfigureAwait(false)) extent = Converters.ReadExtent(reader);
                        if (held != null) await held.RequireHeldAsync(reader, token).ConfigureAwait(false);
                    }
                }

                if (extent == null && oneName != null)
                {
                    bool? removed = await UnlinkLinkedNameAsync(connection, tx, containerId, key, token).ConfigureAwait(false);
                    if (removed == true)
                    {
                        await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
                        oneName.Found = true;
                        return null;
                    }
                    // The last name of an object whose link count was too high goes with its object.
                    if (removed == false) extent = await TombstoneAsync(connection, tx, containerId, key, liveOnly, token).ConfigureAwait(false);
                }

                if (extent == null)
                {
                    await tx.RollbackAsync(token).ConfigureAwait(false);
                    return null;
                }

                await AdjustCountersAsync(connection, tx, containerId, -1, -extent.SizeBytes, token).ConfigureAwait(false);
                if (held == null) await Jobs.JobFence.CommitAsync(connection, tx, token).ConfigureAwait(false);
                await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
                return extent;
            }
        }

        private static async Task<Extent?> TombstoneAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string containerId, string key, bool liveOnly, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(TombstoneSql(liveOnly, true), connection, tx))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", key));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    return await reader.ReadAsync(token).ConfigureAwait(false) ? Converters.ReadExtent(reader) : null;
                }
            }
        }

        /// <inheritdoc />
        public async Task<string?> ReplaceAsync(Extent newExtent, CancellationToken token = default)
        {
            ExtentReplaceResult result = await ReplaceWithResultAsync(newExtent, token).ConfigureAwait(false);
            return result.ReclaimedIds.Count > 0 ? result.ReclaimedIds[0] : null;
        }

        /// <inheritdoc />
        public Task<ExtentReplaceResult> ReplaceWithResultAsync(Extent newExtent, CancellationToken token = default)
        {
            return ReplaceWithResultAsync(newExtent, null, token);
        }

        /// <inheritdoc />
        public async Task<ExtentReplaceResult> ReplaceWithResultAsync(Extent newExtent, ObjectWriteCondition? condition, CancellationToken token)
        {
            if (newExtent == null) throw new ArgumentNullException(nameof(newExtent));

            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                try
                {
                    // Serialize concurrent replaces of the same key cluster-wide. Without this, simultaneous
                    // writers collide on the partial unique index and an unconditional overwrite could fail
                    // even though last-writer-wins is the expected semantic for PUT and SET.
                    // S13.1: a conditional write commits only if the key's live current object is still the one its
                    // condition was evaluated against (or there still is none), checked under the key lock.
                    // S31.4: the lock, the condition, and the versioning state go in one round trip.
                    ContainerVersioningStateEnum versioning = await LockKeyAsync(connection, tx, newExtent.ContainerId, newExtent.Key, condition, true, token, newExtent.RewritesCurrentVersion ? null : FileShareAccessEnum.Write).ConfigureAwait(false);
                    ExtentReplaceResult result = new ExtentReplaceResult();

                    // A new row marked RewritesCurrentVersion with the current version's ID rewrites that version in place (a metadata update
                    // keeps the version ID): the old row is replaced outright, nothing becomes noncurrent.
                    bool sameVersion = PostgresqlVersioning.IsVersioned(versioning)
                        && newExtent.RewritesCurrentVersion
                        && await IsCurrentVersionAsync(connection, tx, newExtent.ContainerId, newExtent.Key, newExtent.VersionId, token).ConfigureAwait(false);
                    if (PostgresqlVersioning.IsVersioned(versioning) && !sameVersion)
                    {
                        // Versioned (V1): the prior current string becomes noncurrent in this transaction; the new row
                        // is the next version (a generated ID when enabled, the null version when suspended).
                        VersionRetireOutcome outcome = await PostgresqlVersioning.RetireAsync(connection, tx, newExtent.ContainerId, newExtent.Key, versioning, RetireScopeEnum.All, true, false, false, token).ConfigureAwait(false);
                        newExtent.InheritFrom(outcome.PriorCurrent);
                        PostgresqlVersioning.AssignVersionId(newExtent, versioning);
                        newExtent.Version = NextVersion(newExtent.Version, PostgresqlVersioning.PriorVersionAfter(outcome));
                        newExtent.CommitReplaced = outcome.Replaced();
                        await InsertExtentAsync(connection, tx, newExtent, token).ConfigureAwait(false);
                        await AdjustCountersAsync(connection, tx, newExtent.ContainerId, 1 - outcome.ActiveCount, newExtent.SizeBytes - outcome.ActiveBytes, token).ConfigureAwait(false);
                        await Jobs.JobFence.CommitAsync(connection, tx, token).ConfigureAwait(false);
                        await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
                        PostgresqlVersioning.Record(outcome, versioning);
                        result.Replaced = outcome.ActiveCount > 0;
                        result.Noncurrent = outcome.Retired.Count > 0 ? outcome.Retired[0] : null;
                        foreach (Extent reclaimed in outcome.AllReclaimed()) result.ReclaimedIds.Add(reclaimed.Id);
                        return result;
                    }

                    if (!sameVersion) newExtent.VersionId = Constants.NullVersionId;
                    string? oldId = null;
                    long oldSize = 0;
                    long oldVersion = -1;

                    await using (NpgsqlCommand tombstone = new NpgsqlCommand(
                        "UPDATE extents SET state = 'Deleting', version = version + 1, last_update_utc = now() WHERE " + NamespaceSql.WriteKey + " AND state = 'Active' RETURNING id, size_bytes, version, created_utc, " +
                        PostgresqlContentColumns.Columns + ";",
                        connection, tx))
                    {
                        tombstone.Parameters.AddWithValue("cid", newExtent.ContainerId);
                        tombstone.Parameters.Add(PostgresqlKeys.Param("key", newExtent.Key));
                        await using (NpgsqlDataReader reader = await tombstone.ExecuteReaderAsync(token).ConfigureAwait(false))
                        {
                            if (await reader.ReadAsync(token).ConfigureAwait(false))
                            {
                                oldId = reader.GetString(0);
                                oldSize = reader.GetInt64(1);
                                oldVersion = reader.GetInt64(2);
                                Extent prior = new Extent { Id = oldId, ContainerId = newExtent.ContainerId, Key = newExtent.Key, CreatedUtc = DateTime.SpecifyKind(reader.GetDateTime(3), DateTimeKind.Utc) };
                                PostgresqlContentColumns.Read(reader, prior, 4);
                                newExtent.InheritFrom(prior);
                            }
                        }
                    }

                    newExtent.Version = NextVersion(newExtent.Version, oldVersion);
                    newExtent.CommitReplaced = oldId == null ? null : new List<string> { oldId };
                    await InsertExtentAsync(connection, tx, newExtent, token).ConfigureAwait(false);

                    long countDelta = oldId == null ? 1 : 0;
                    long byteDelta = newExtent.SizeBytes - (oldId == null ? 0 : oldSize);
                    await AdjustCountersAsync(connection, tx, newExtent.ContainerId, countDelta, byteDelta, token).ConfigureAwait(false);

                    await Jobs.JobFence.CommitAsync(connection, tx, token).ConfigureAwait(false);
                    await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
                    result.Replaced = oldId != null;
                    if (oldId != null) result.ReclaimedIds.Add(oldId);
                    return result;
                }
                catch (PostgresException ex) when (PostgresqlNamespaceErrors.IsNamespaceError(ex))
                {
                    // The key cannot be a path here (F15), or a case-insensitive container holds the name in another case (F14).
                    throw PostgresqlNamespaceErrors.Translate(ex, null)!;
                }
                catch (PostgresException ex) when (ex.SqlState == _UniqueViolation || ex.SqlState == _DeadlockDetected || ex.SqlState == _SerializationFailure)
                {
                    // A unique-index collision, a deadlock, or a serialization failure are all transient,
                    // retryable conflicts between concurrent writers to the same key. Surface them as the
                    // one retry signal the write path already understands so last-writer-wins holds without
                    // leaking a raw database error to the caller.
                    await tx.RollbackAsync(token).ConfigureAwait(false);
                    throw new ConcurrentModificationException("A concurrent write to key '" + PepperX.Core.DataTypes.RedisKeyCodec.Display(newExtent.Key) + "' occurred; retry the operation.");
                }
            }
        }

        /// <inheritdoc />
        public Task<ExtentCurrentDeleteResult> DeleteCurrentAsync(string containerId, string key, bool liveOnly, bool alwaysMarker, CancellationToken token = default)
        {
            return DeleteCurrentAsync(containerId, key, liveOnly, alwaysMarker, null, token);
        }

        /// <inheritdoc />
        public Task<ExtentCurrentDeleteResult> DeleteCurrentAsync(string containerId, string key, bool liveOnly, bool alwaysMarker, ObjectWriteCondition? condition, CancellationToken token)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (key == null) throw new ArgumentNullException(nameof(key));
            return PostgresqlDeadlockRetry.RunAsync(() => DeleteCurrentOnceAsync(containerId, key, liveOnly, alwaysMarker, condition, token), token);
        }

        private async Task<ExtentCurrentDeleteResult> DeleteCurrentOnceAsync(string containerId, string key, bool liveOnly, bool alwaysMarker, ObjectWriteCondition? condition, CancellationToken token)
        {
            ExtentCurrentDeleteResult result = new ExtentCurrentDeleteResult();
            ContainerVersioningStateEnum versioning = await PostgresqlVersioning.ReadStateAsync(_DataSource, containerId, token).ConfigureAwait(false);
            if (!PostgresqlVersioning.IsVersioned(versioning) && condition != null)
            {
                Extent? removed = await MarkDeletingConditionalAsync(containerId, key, liveOnly, condition, result, token).ConfigureAwait(false);
                if (removed == null) return result;
                result.Found = true;
                result.Deferred = removed.State == ExtentStateEnum.Unlinked;
                if (!result.Deferred) result.Reclaimed.Add(removed);
                return result;
            }

            if (!PostgresqlVersioning.IsVersioned(versioning))
            {
                Extent? tomb = await MarkDeletingAsync(containerId, key, liveOnly, true, result, token).ConfigureAwait(false);
                if (tomb == null) return result;
                result.Found = true;
                result.Deferred = tomb.State == ExtentStateEnum.Unlinked;
                if (!result.Deferred) result.Reclaimed.Add(tomb);
                return result;
            }

            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                try
                {
                    await LockKeyAsync(connection, tx, containerId, key, condition, false, token, FileShareAccessEnum.Delete).ConfigureAwait(false);
                    // One of several names of the object: only the name goes, and a delete marker takes its place.
                    bool unlinked = await UnlinkLinkedNameAsync(connection, tx, containerId, key, token).ConfigureAwait(false) == true;
                    VersionRetireOutcome outcome = await PostgresqlVersioning.RetireAsync(
                        connection, tx, containerId, key, versioning, liveOnly ? RetireScopeEnum.LiveOnly : RetireScopeEnum.All, false, alwaysMarker, true, token).ConfigureAwait(false);
                    if (outcome.ActiveCount > 0)
                        await AdjustCountersAsync(connection, tx, containerId, -outcome.ActiveCount, -outcome.ActiveBytes, token).ConfigureAwait(false);
                    await Jobs.JobFence.CommitAsync(connection, tx, token).ConfigureAwait(false);
                    await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
                    PostgresqlVersioning.Record(outcome, versioning);
                    result.Found = unlinked || outcome.ActiveCount > 0;
                    result.Noncurrent = outcome.Retired.Count > 0 ? outcome.Retired[0] : null;
                    result.Reclaimed = outcome.AllReclaimed();
                    result.Marker = outcome.Marker;
                    return result;
                }
                catch (PostgresException ex) when (PostgresqlNamespaceErrors.IsNamespaceError(ex))
                {
                    // The key cannot be a path here (F15), or a case-insensitive container holds the name in another case (F14).
                    throw PostgresqlNamespaceErrors.Translate(ex, null)!;
                }
                catch (PostgresException ex) when (ex.SqlState == _UniqueViolation)
                {
                    await tx.RollbackAsync(token).ConfigureAwait(false);
                    throw new ConcurrentModificationException("A concurrent write to key '" + PepperX.Core.DataTypes.RedisKeyCodec.Display(key) + "' occurred; retry the operation.");
                }
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<Extent>> PurgeVersionsAsync(string containerId, int limit, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (limit < 1) limit = 1;

            string sql =
                "WITH c AS (" +
                "  SELECT id FROM extents WHERE container_id = @cid AND state IN ('Noncurrent', 'DeleteMarker') LIMIT @limit FOR UPDATE SKIP LOCKED" +
                "), nc AS (" +
                "  UPDATE extents e SET state = 'Deleting', version = e.version + 1, last_update_utc = now() FROM c WHERE e.id = c.id AND e.state = 'Noncurrent' RETURNING " + PrefixColumns() +
                "), dm AS (" +
                "  DELETE FROM extents e USING c WHERE e.id = c.id AND e.state = 'DeleteMarker' RETURNING " + PrefixColumns() +
                ") SELECT * FROM nc UNION ALL SELECT * FROM dm;";

            List<Extent> results = new List<Extent>();
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand(sql, connection, tx))
                {
                    cmd.Parameters.AddWithValue("cid", containerId);
                    cmd.Parameters.AddWithValue("limit", limit);
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false)) results.Add(Converters.ReadExtent(reader));
                    }
                }

                long noncurrent = 0;
                long bytes = 0;
                long markers = 0;
                foreach (Extent e in results)
                {
                    if (e.State == ExtentStateEnum.DeleteMarker)
                    {
                        markers++;
                    }
                    else
                    {
                        noncurrent++;
                        bytes += e.SizeBytes;
                    }
                }

                await PostgresqlVersioning.AdjustCountersAsync(connection, tx, containerId, -noncurrent, -bytes, -markers, token).ConfigureAwait(false);
                await Jobs.JobFence.CheckAsync(connection, tx, token).ConfigureAwait(false);
                await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            }

            return results;
        }

        /// <inheritdoc />
        public async Task<Extent?> ReadVersionAsync(string containerId, string key, string versionId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (versionId == null) throw new ArgumentNullException(nameof(versionId));

            Extent? extent = null;
            bool expired = false;
            bool latest = false;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT " + PrefixKeyedColumns() + ", (e.state = 'Active' AND e.expires_utc IS NOT NULL AND e.expires_utc <= now()) AS expired, " + _IsLatest + " AS is_latest " +
                "FROM extents e WHERE " + NamespaceSql.HistoryKeyE + " AND e.version_id = @vid AND e.state IN ('Active', 'Noncurrent', 'DeleteMarker') " +
                "ORDER BY e.version_seq DESC LIMIT 1;"))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", key));
                cmd.Parameters.AddWithValue("vid", versionId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        extent = Converters.ReadExtent(reader);
                        expired = reader.GetBoolean(reader.GetOrdinal("expired"));
                        latest = reader.GetBoolean(reader.GetOrdinal("is_latest"));
                    }
                }
            }

            if (extent == null || expired) return null;
            extent.IsLatest = latest;
            await HydrateAsync(new List<Extent> { extent }, true, token).ConfigureAwait(false);
            return extent;
        }

        /// <inheritdoc />
        public async Task<ObjectVersionEnumerationResult> EnumerateVersionsAsync(string containerId, ObjectVersionEnumerationQuery query, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (query == null) throw new ArgumentNullException(nameof(query));

            string prefix = query.Prefix ?? String.Empty;
            string delimiter = query.Delimiter ?? String.Empty;
            ObjectVersionEnumerationResult result = new ObjectVersionEnumerationResult
            {
                Prefix = query.Prefix,
                Delimiter = query.Delimiter,
                KeyMarker = query.KeyMarker,
                VersionIdMarker = query.VersionIdMarker,
                MaxResults = query.MaxResults
            };

            // The cursor: rows strictly after (afterKey, afterSeq) in (key ascending, version_seq descending) order, or
            // every row with key bytes at or above fromBytes (after a common prefix, or a key marker that is one).
            string? afterKey = null;
            long afterSeq = 0;
            byte[]? fromBytes = null;
            if (!String.IsNullOrEmpty(query.KeyMarker))
            {
                if (delimiter.Length > 0 && query.KeyMarker.StartsWith(prefix, StringComparison.Ordinal) && query.KeyMarker.EndsWith(delimiter, StringComparison.Ordinal))
                {
                    fromBytes = PostgresqlKeys.PrefixHigh(PostgresqlKeys.PrefixLow(query.KeyMarker));
                    if (fromBytes == null) return result;
                }
                else
                {
                    afterKey = query.KeyMarker;
                    if (!String.IsNullOrEmpty(query.VersionIdMarker))
                        afterSeq = await ReadVersionSequenceAsync(containerId, query.KeyMarker, query.VersionIdMarker, token).ConfigureAwait(false);
                }
            }

            bool linked = await HasLinksAsync(containerId, token).ConfigureAwait(false);
            string? lastKey = null;
            string? lastVersionId = null;
            string? lastPrefix = null;
            bool lastWasPrefix = false;
            int count = 0;

            while (true)
            {
                token.ThrowIfCancellationRequested();
                List<Extent> rows = await ReadVersionPageAsync(containerId, prefix, afterKey, afterSeq, fromBytes, linked, query.MaxResults + 1, token).ConfigureAwait(false);
                if (rows.Count == 0) break;

                bool restarted = false;
                foreach (Extent extent in rows)
                {
                    string? common = null;
                    if (delimiter.Length > 0)
                    {
                        int at = extent.Key.IndexOf(delimiter, prefix.Length, StringComparison.Ordinal);
                        if (at >= 0) common = extent.Key.Substring(0, at + delimiter.Length);
                    }

                    if (count >= query.MaxResults)
                    {
                        result.IsTruncated = true;
                        result.NextKeyMarker = lastWasPrefix ? lastPrefix : lastKey;
                        result.NextVersionIdMarker = lastWasPrefix ? null : lastVersionId;
                        return result;
                    }

                    if (common != null)
                    {
                        result.CommonPrefixes.Add(common);
                        lastPrefix = common;
                        lastWasPrefix = true;
                        count++;

                        // Skip every key under the common prefix with one seek.
                        fromBytes = PostgresqlKeys.PrefixHigh(PostgresqlKeys.PrefixLow(common));
                        afterKey = null;
                        afterSeq = 0;
                        restarted = true;
                        break;
                    }

                    result.Versions.Add(ObjectVersion.FromExtent(extent, extent.IsLatest));
                    lastKey = extent.Key;
                    lastVersionId = extent.VersionId;
                    lastWasPrefix = false;
                    count++;
                    afterKey = extent.Key;
                    afterSeq = extent.VersionSequence;
                    fromBytes = null;
                }

                if (restarted)
                {
                    if (fromBytes == null) break;
                    continue;
                }

                if (rows.Count < query.MaxResults + 1) break;
            }

            return result;
        }

        /// <inheritdoc />
        public async Task<ExtentVersionDeleteResult> DeleteVersionAsync(string containerId, string key, string versionId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (versionId == null) throw new ArgumentNullException(nameof(versionId));

            ExtentVersionDeleteResult result = new ExtentVersionDeleteResult();
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                try
                {
                    await LockKeyAsync(connection, tx, containerId, key, token).ConfigureAwait(false);

                    Extent? target = null;
                    bool latest = false;
                    await using (NpgsqlCommand select = new NpgsqlCommand(
                        "SELECT " + PrefixKeyedColumns() + ", " + _IsLatest + " AS is_latest FROM extents e WHERE " + NamespaceSql.HistoryKeyE + " AND e.version_id = @vid " +
                        "AND ((e.state = 'Active' AND (e.expires_utc IS NULL OR e.expires_utc > now())) OR e.state IN ('Noncurrent', 'DeleteMarker')) " +
                        "ORDER BY e.version_seq DESC LIMIT 1 FOR UPDATE OF e;", connection, tx))
                    {
                        select.Parameters.AddWithValue("cid", containerId);
                        select.Parameters.Add(PostgresqlKeys.Param("key", key));
                        select.Parameters.AddWithValue("vid", versionId);
                        await using (NpgsqlDataReader reader = await select.ExecuteReaderAsync(token).ConfigureAwait(false))
                        {
                            if (await reader.ReadAsync(token).ConfigureAwait(false))
                            {
                                target = Converters.ReadExtent(reader);
                                latest = reader.GetBoolean(reader.GetOrdinal("is_latest"));
                            }
                        }
                    }

                    if (target == null)
                    {
                        await tx.RollbackAsync(token).ConfigureAwait(false);
                        return result;
                    }

                    result.Found = true;
                    result.WasLatest = latest;
                    ExtentStateEnum prior = target.State;
                    if (prior == ExtentStateEnum.DeleteMarker)
                    {
                        await using (NpgsqlCommand delete = new NpgsqlCommand("DELETE FROM extents WHERE id = @id;", connection, tx))
                        {
                            delete.Parameters.AddWithValue("id", target.Id);
                            await delete.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                        }

                        await PostgresqlVersioning.AdjustCountersAsync(connection, tx, containerId, 0, 0, -1, token).ConfigureAwait(false);
                    }
                    else
                    {
                        await using (NpgsqlCommand tomb = new NpgsqlCommand(
                            "UPDATE extents SET state = 'Deleting', version = version + 1, last_update_utc = now() WHERE id = @id;", connection, tx))
                        {
                            tomb.Parameters.AddWithValue("id", target.Id);
                            await tomb.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                        }

                        target.State = ExtentStateEnum.Deleting;
                        target.Version = target.Version + 1;
                        if (prior == ExtentStateEnum.Active)
                            await AdjustCountersAsync(connection, tx, containerId, -1, -target.SizeBytes, token).ConfigureAwait(false);
                        else
                            await PostgresqlVersioning.AdjustCountersAsync(connection, tx, containerId, -1, -target.SizeBytes, 0, token).ConfigureAwait(false);
                    }

                    // Removing the current object or the latest marker exposes the next newest version: a noncurrent
                    // object becomes current again (undelete); a marker stays a marker.
                    if (latest && prior != ExtentStateEnum.Noncurrent)
                        result.Promoted = await PostgresqlVersioning.PromoteAsync(connection, tx, containerId, key, token).ConfigureAwait(false);

                    await Jobs.JobFence.CheckAsync(connection, tx, token).ConfigureAwait(false);
                    await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
                    result.Removed = target;
                    return result;
                }
                catch (PostgresException ex) when (PostgresqlNamespaceErrors.IsNamespaceError(ex))
                {
                    // The key cannot be a path here (F15), or a case-insensitive container holds the name in another case (F14).
                    throw PostgresqlNamespaceErrors.Translate(ex, null)!;
                }
                catch (PostgresException ex) when (ex.SqlState == _UniqueViolation || ex.SqlState == _DeadlockDetected || ex.SqlState == _SerializationFailure)
                {
                    await tx.RollbackAsync(token).ConfigureAwait(false);
                    throw new ConcurrentModificationException("A concurrent write to key '" + PepperX.Core.DataTypes.RedisKeyCodec.Display(key) + "' occurred; retry the operation.");
                }
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<Extent>> ClaimNoncurrentForRetentionAsync(string containerId, ContainerRetentionSettings retention, DateTime nowUtc, int limit, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (retention == null) throw new ArgumentNullException(nameof(retention));
            if (limit < 1) limit = 1;
            if (!retention.NoncurrentVersionExpirationDays.HasValue && !retention.NewerNoncurrentVersions.HasValue) return Array.Empty<Extent>();

            // When both rules are set a version goes only when both say so (D4).
            List<string> conditions = new List<string>();
            if (retention.NoncurrentVersionExpirationDays.HasValue) conditions.Add("r.noncurrent_since_utc <= @cutoff");
            if (retention.NewerNoncurrentVersions.HasValue) conditions.Add("r.rn > @keep");

            string sql =
                "WITH ranked AS (" +
                "  SELECT id, noncurrent_since_utc, row_number() OVER (PARTITION BY object_id ORDER BY version_seq DESC) AS rn " +
                "  FROM extents WHERE container_id = @cid AND state = 'Noncurrent'" +
                "), candidates AS (" +
                "  SELECT e.id FROM extents e JOIN ranked r ON r.id = e.id WHERE " + String.Join(" AND ", conditions) +
                "  ORDER BY r.noncurrent_since_utc ASC LIMIT @limit FOR UPDATE OF e SKIP LOCKED" +
                "), claimed AS (" +
                "  UPDATE extents e SET state = 'Deleting', version = e.version + 1, last_update_utc = now() FROM candidates c " +
                "  WHERE e.id = c.id AND e.state = 'Noncurrent' RETURNING " + PrefixColumns() +
                "), adjusted AS (" +
                Queries.ContainerCounterQueries.Insert + "SELECT container_id, " + Queries.ContainerCounterQueries.Slot + ", 0, 0, -COUNT(*), -COALESCE(SUM(size_bytes), 0)::bigint, 0, now() FROM claimed GROUP BY container_id" +
                Queries.ContainerCounterQueries.Merge + " RETURNING 1" +
                ") SELECT * FROM claimed;";

            List<Extent> results = new List<Extent>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(sql))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.AddWithValue("limit", limit);
                if (retention.NoncurrentVersionExpirationDays.HasValue)
                    cmd.Parameters.AddWithValue("cutoff", Converters.AsUtc(nowUtc).AddDays(-retention.NoncurrentVersionExpirationDays.Value));
                if (retention.NewerNoncurrentVersions.HasValue)
                    cmd.Parameters.AddWithValue("keep", (long)retention.NewerNoncurrentVersions.Value);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) results.Add(Converters.ReadExtent(reader));
                }
            }

            return results;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<Extent>> ClaimOrphanDeleteMarkersAsync(string containerId, int limit, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (limit < 1) limit = 1;

            string sql =
                "WITH c AS (" +
                "  SELECT m.id FROM extents m WHERE m.container_id = @cid AND m.state = 'DeleteMarker' AND NOT EXISTS (" +
                "    SELECT 1 FROM extents o WHERE o.object_id = m.object_id AND o.state IN ('Active', 'Noncurrent')) " +
                "  ORDER BY m.version_seq ASC LIMIT @limit FOR UPDATE SKIP LOCKED" +
                "), d AS (" +
                "  DELETE FROM extents e USING c WHERE e.id = c.id AND e.state = 'DeleteMarker' RETURNING " + PrefixColumns() +
                "), adjusted AS (" +
                Queries.ContainerCounterQueries.Insert + "SELECT container_id, " + Queries.ContainerCounterQueries.Slot + ", 0, 0, 0, 0, -COUNT(*), now() FROM d GROUP BY container_id" +
                Queries.ContainerCounterQueries.Merge + " RETURNING 1" +
                ") SELECT * FROM d;";

            List<Extent> results = new List<Extent>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(sql))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.AddWithValue("limit", limit);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) results.Add(Converters.ReadExtent(reader));
                }
            }

            return results;
        }

        /// <inheritdoc />
        public async Task<bool> RecordMd5Async(string id, string md5, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            if (String.IsNullOrEmpty(md5)) throw new ArgumentNullException(nameof(md5));

            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("UPDATE extents SET md5 = @md5 WHERE id = @id AND md5 IS NULL;"))
            {
                cmd.Parameters.AddWithValue("id", id);
                cmd.Parameters.AddWithValue("md5", md5);
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) > 0;
            }
        }

        /// <inheritdoc />
        public async Task<Extent?> MarkOrphanDeletingAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));

            // The key of a row whose container is gone resolves to nothing (pepperx_resolve starts at the container's root
            // object), so the row is reached by its identifier. The container check keeps this from touching a live one.
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "UPDATE extents SET state = 'Deleting', version = version + 1, last_update_utc = now() WHERE id = @id AND state = 'Active' " +
                "AND NOT EXISTS (SELECT 1 FROM containers c WHERE c.id = extents.container_id) RETURNING " + Columns + ";"))
            {
                cmd.Parameters.AddWithValue("id", id);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(token).ConfigureAwait(false)) return Converters.ReadExtent(reader);
                    return null;
                }
            }
        }

        /// <inheritdoc />
        public async Task PurgeAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));

            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await using (NpgsqlCommand leases = new NpgsqlCommand("DELETE FROM extent_read_leases WHERE extent_id = @id;", connection, tx))
                {
                    leases.Parameters.AddWithValue("id", id);
                    await leases.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }

                await using (NpgsqlCommand extent = new NpgsqlCommand("DELETE FROM extents WHERE id = @id;", connection, tx))
                {
                    extent.Parameters.AddWithValue("id", id);
                    await extent.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }

                await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public Task<EnumerationResult<Extent>> EnumerateAsync(string? containerId, EnumerationQuery query, CancellationToken token = default)
        {
            return EnumerateAsync(containerId, query, false, token);
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<Extent>> EnumerateAsync(string? containerId, EnumerationQuery query, bool includeExpired, CancellationToken token = default)
        {
            if (query == null) throw new ArgumentNullException(nameof(query));

            List<NpgsqlParameter> parameters = new List<NpgsqlParameter>();
            StringBuilder where = new StringBuilder(" WHERE e.state = 'Active'");
            if (!includeExpired) where.Append(" AND (e.expires_utc IS NULL OR e.expires_utc > now())");

            if (!String.IsNullOrEmpty(containerId))
            {
                where.Append(" AND e.container_id = @cid");
                parameters.Add(new NpgsqlParameter("cid", containerId));
            }
            else if (query.Containers != null && query.Containers.Count > 0)
            {
                where.Append(" AND e.container_id IN (SELECT id FROM containers WHERE name = ANY(@cnames))");
                parameters.Add(new NpgsqlParameter("cnames", query.Containers.ToArray()));
            }

            if (!String.IsNullOrEmpty(query.Prefix))
            {
                // A byte range the key index serves: keys at or after the prefix and before its byte successor
                // (no upper bound when the prefix is all 0xFF).
                where.Append(" AND e.object_key >= @prefixlo AND (@prefixhi IS NULL OR e.object_key < @prefixhi)");
                PostgresqlKeys.AddPrefixRange(parameters, "prefixlo", "prefixhi", query.Prefix);
            }
            if (!String.IsNullOrEmpty(query.Suffix))
            {
                // bytea LIKE with the default backslash escape.
                where.Append(" AND e.object_key LIKE @suffix");
                parameters.Add(PostgresqlKeys.Bytes("suffix", PostgresqlKeys.SuffixPattern(query.Suffix)));
            }
            if (query.KeyAfter != null)
            {
                where.Append(" AND e.object_key > @kafter");
                parameters.Add(PostgresqlKeys.Param("kafter", query.KeyAfter));
            }
            if (query.KeyAtOrAfter != null)
            {
                where.Append(" AND e.object_key >= @kfrom");
                parameters.Add(PostgresqlKeys.Param("kfrom", query.KeyAtOrAfter));
            }
            if (query.CreatedAfterUtc.HasValue)
            {
                where.Append(" AND e.created_utc > @after");
                parameters.Add(new NpgsqlParameter("after", Converters.AsUtc(query.CreatedAfterUtc.Value)));
            }
            if (query.CreatedBeforeUtc.HasValue)
            {
                where.Append(" AND e.created_utc < @before");
                parameters.Add(new NpgsqlParameter("before", Converters.AsUtc(query.CreatedBeforeUtc.Value)));
            }

            if (query.ValueTypes != null && query.ValueTypes.Count > 0)
            {
                short[] types = new short[query.ValueTypes.Count];
                for (int i = 0; i < types.Length; i++) types[i] = (short)query.ValueTypes[i];
                where.Append(" AND e.value_type = ANY(@vtypes)");
                parameters.Add(new NpgsqlParameter("vtypes", types));
            }

            AppendLabelFilter(where, parameters, query);
            AppendTagFilter(where, parameters, query);

            bool walk = CanWalk(containerId, query);
            // F25: the stored keys a range read selects on are brought up to date first while a move covers the range (the walk
            // reads the entry tree; only its count reads stored keys).
            if (!walk || query.IncludeTotals) await CatchUpAsync(containerId, query.Prefix, token).ConfigureAwait(false);
            if (walk) return await WalkAsync(containerId!, query, includeExpired, where.ToString(), parameters, token).ConfigureAwait(false);

            // FP4.9: a hard-linked file is listed under every name it has. A container without one pays one index probe.
            bool linked = await HasLinksAsync(containerId, token).ConfigureAwait(false);
            long total = await CountAsync(where.ToString(), parameters, token, linked).ConfigureAwait(false);

            // A keyset page starts after the token, so the rows still ahead of it are the rows in that
            // window -- not the total minus this page, which ignored every page already consumed.
            bool useKeyset = !String.IsNullOrEmpty(query.ContinuationToken)
                && (query.Ordering == EnumerationOrderEnum.CreatedAscending || query.Ordering == EnumerationOrderEnum.CreatedDescending);
            string keysetClause = query.Ordering == EnumerationOrderEnum.CreatedDescending ? " AND e.id < @token" : " AND e.id > @token";
            string? tokenKey = null;
            string? tokenId = query.ContinuationToken;
            if (useKeyset && TryReadLinkToken(tokenId!, out string splitId, out string splitKey))
            {
                // The page before ended between two names of one object.
                tokenId = splitId;
                tokenKey = splitKey;
                keysetClause = " AND (" + keysetClause.Substring(5) + " OR (e.id = @token AND e.object_key > @tokenkey))";
            }
            long available = total - query.Skip;
            if (useKeyset)
            {
                parameters.Add(new NpgsqlParameter("token", tokenId!));
                if (tokenKey != null) parameters.Add(PostgresqlKeys.Param("tokenkey", tokenKey));
                available = await CountAsync(where.ToString() + keysetClause, parameters, token, linked).ConfigureAwait(false);
            }

            string filter = useKeyset ? where.ToString() + keysetClause : where.ToString();
            string order = OrderByClause(query.Ordering, linked);
            StringBuilder sql = new StringBuilder("SELECT " + PrefixColumns() + " FROM extents e");
            if (linked)
            {
                // Each branch stops at the end of the page, so the first still reads along its index.
                parameters.Add(new NpgsqlParameter("reach", (long)query.MaxResults + (useKeyset ? 0 : query.Skip)));
                sql = new StringBuilder("SELECT * FROM ((" + sql + filter + order + " LIMIT @reach) UNION ALL (" + LinkedNamesSelect(filter) + ")) e");
            }
            else
            {
                sql.Append(filter);
            }

            sql.Append(order);
            sql.Append(" LIMIT @limit");
            parameters.Add(new NpgsqlParameter("limit", query.MaxResults));
            if (!useKeyset && query.Skip > 0)
            {
                sql.Append(" OFFSET @skip");
                parameters.Add(new NpgsqlParameter("skip", query.Skip));
            }

            List<Extent> results = new List<Extent>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(sql.ToString()))
            {
                foreach (NpgsqlParameter p in parameters) cmd.Parameters.Add(p);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) results.Add(Converters.ReadExtent(reader));
                }
            }

            // Listings carry user metadata but not the part layout (up to 10000 rows per object).
            await HydrateAsync(results, false, token).ConfigureAwait(false);
            return BuildResult(query, total, available, results);
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<Extent>> ListDeletingAsync(int limit, CancellationToken token = default)
        {
            if (limit < 1) limit = 1;

            List<Extent> results = new List<Extent>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT " + Columns + " FROM extents WHERE state = 'Deleting' ORDER BY id ASC LIMIT @limit;"))
            {
                cmd.Parameters.AddWithValue("limit", limit);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) results.Add(Converters.ReadExtent(reader));
                }
            }

            return results;
        }

        /// <inheritdoc />
        public async Task<long> CountActiveAsync(string? containerId, CancellationToken token = default)
        {
            string sql = String.IsNullOrEmpty(containerId)
                ? "SELECT COUNT(*) FROM extents WHERE state = 'Active' AND " + _Live + ";"
                : "SELECT COUNT(*) FROM extents WHERE state = 'Active' AND " + _Live + " AND container_id = @cid;";

            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(sql))
            {
                if (!String.IsNullOrEmpty(containerId)) cmd.Parameters.AddWithValue("cid", containerId);
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result == null || result == DBNull.Value ? 0 : Convert.ToInt64(result);
            }
        }

        /// <inheritdoc />
        public async Task<ExpiryUpdateResult> UpdateExpiryAsync(string containerId, string key, DateTime? expiresUtc, ExpiryConditionEnum condition, Func<Extent, DateTime?, CancellationToken, Task>? beforeCommit, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (key == null) throw new ArgumentNullException(nameof(key));

            ExpiryUpdateResult result = new ExpiryUpdateResult();

            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                // The same per-key advisory lock as ReplaceAsync: an expiry change and a concurrent overwrite
                // of the same key are serialized, so the change lands on exactly one extent and the sidecar
                // written in beforeCommit matches the committed row.
                await LockKeyAsync(connection, tx, containerId, key, token).ConfigureAwait(false);

                Extent? extent = null;
                await using (NpgsqlCommand select = new NpgsqlCommand(
                    "SELECT " + KeyedColumns + " FROM extents WHERE " + NamespaceSql.LiveKey + " AND state = 'Active' AND " + _Live + " LIMIT 1 FOR UPDATE;",
                    connection, tx))
                {
                    select.Parameters.AddWithValue("cid", containerId);
                    select.Parameters.Add(PostgresqlKeys.Param("key", key));
                    await using (NpgsqlDataReader reader = await select.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        if (await reader.ReadAsync(token).ConfigureAwait(false)) extent = Converters.ReadExtent(reader);
                    }
                }

                if (extent == null)
                {
                    await tx.RollbackAsync(token).ConfigureAwait(false);
                    return result;
                }

                result.Found = true;
                result.Extent = extent;
                result.PreviousExpiresUtc = extent.ExpiresUtc;
                result.ExpiresUtc = extent.ExpiresUtc;

                if (!ConditionMet(condition, extent.ExpiresUtc, expiresUtc))
                {
                    await tx.RollbackAsync(token).ConfigureAwait(false);
                    return result;
                }

                await using (NpgsqlCommand update = new NpgsqlCommand(
                    "UPDATE extents SET expires_utc = @exp, version = version + 1, last_update_utc = " + Queries.StructuredValueQueries.ChangedUtc + " WHERE id = @id RETURNING version;", connection, tx))
                {
                    update.Parameters.Add(new NpgsqlParameter("exp", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = expiresUtc.HasValue ? Converters.AsUtc(expiresUtc.Value) : DBNull.Value });
                    update.Parameters.AddWithValue("id", extent.Id);
                    object? bumped = await update.ExecuteScalarAsync(token).ConfigureAwait(false);
                    if (bumped != null && bumped != DBNull.Value) extent.Version = Convert.ToInt64(bumped);
                }

                if (beforeCommit != null) await beforeCommit(extent, expiresUtc, token).ConfigureAwait(false);

                await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);

                result.Applied = true;
                result.ExpiresUtc = expiresUtc;
                extent.ExpiresUtc = expiresUtc;
                return result;
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<Extent>> ClaimExpiredAsync(int limit, CancellationToken token = default)
        {
            if (limit < 1) limit = 1;

            // Claimed rows move to Deleting, which hides them from every reader and hands physical destruction to the same
            // path deletes use. Several nodes can sweep at once. A key that a command, a batch, or a script holds is left
            // for a later pass (E5.1): its transaction may have read the key while it was alive.
            List<Extent> results = new List<Extent>();
            DateTime? after = null;
            string afterId = String.Empty;
            bool more = true;
            while (more && results.Count < limit)
            {
                int page = Math.Min(limit - results.Count, _SweepLocks);
                List<string> ids = new List<string>(page);
                List<long> locks = new List<long>(page);
                await using (NpgsqlCommand cmd = _DataSource.CreateCommand(Queries.ExpirySweepQueries.Candidates))
                {
                    cmd.Parameters.Add(new NpgsqlParameter("after", NpgsqlDbType.TimestampTz) { Value = after.HasValue ? after.Value : DBNull.Value });
                    cmd.Parameters.AddWithValue("afterid", afterId);
                    cmd.Parameters.AddWithValue("limit", page);
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            ids.Add(reader.GetString(0));
                            locks.Add(PepperX.Core.DataTypes.KeyLockOrder.LockId(reader.GetString(1), PostgresqlKeys.Read(reader, 2)));
                            after = reader.GetFieldValue<DateTime>(3);
                            afterId = reader.GetString(0);
                        }
                    }
                }

                more = ids.Count == page;
                if (ids.Count == 0) break;
                await using (NpgsqlCommand cmd = _DataSource.CreateCommand(Queries.ExpirySweepQueries.ClaimStart + PrefixColumns().Replace("e.object_key,", "c.k AS object_key,", StringComparison.Ordinal) + Queries.ExpirySweepQueries.ClaimEnd))
                {
                    cmd.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Varchar) { Value = ids.ToArray() });
                    cmd.Parameters.Add(new NpgsqlParameter("locks", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = locks.ToArray() });
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false)) results.Add(Converters.ReadExtent(reader));
                    }
                }
            }

            if (results.Count < limit) await ClaimExpiredVersionedAsync(limit - results.Count, results, token).ConfigureAwait(false);
            return results;
        }

        /// <inheritdoc />
        public async Task<long> CountExpiredAsync(string? containerId, CancellationToken token = default)
        {
            string sql = String.IsNullOrEmpty(containerId)
                ? "SELECT COUNT(*) FROM extents WHERE state = 'Active' AND expires_utc IS NOT NULL AND expires_utc <= now();"
                : "SELECT COUNT(*) FROM extents WHERE state = 'Active' AND expires_utc IS NOT NULL AND expires_utc <= now() AND container_id = @cid;";

            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(sql))
            {
                if (!String.IsNullOrEmpty(containerId)) cmd.Parameters.AddWithValue("cid", containerId);
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result == null || result == DBNull.Value ? 0 : Convert.ToInt64(result);
            }
        }

        /// <inheritdoc />
        public async Task<Extent?> SetPosixAsync(string containerId, string key, PosixAttributes posix, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (posix == null) throw new ArgumentNullException(nameof(posix));
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                Extent? row = null;
                await using (NpgsqlCommand cmd = new NpgsqlCommand(
                    "UPDATE extents SET mode = @pmode, uid = @puid, gid = @pgid, dos_attributes = @pdos, atime_utc = COALESCE(@patime, atime_utc), " +
                    "mtime_utc = COALESCE(@pmtime, mtime_utc), birth_utc = COALESCE(birth_utc, created_utc), ctime_utc = now(), version = version + 1, " +
                    "last_update_utc = now(), manifested = true WHERE " + NamespaceSql.LiveKey + " AND state = 'Active' AND value_type = 0 " +
                    "RETURNING " + KeyedColumns + ";", connection, tx))
                {
                    cmd.Parameters.AddWithValue("cid", containerId);
                    cmd.Parameters.Add(PostgresqlKeys.Param("key", key));
                    cmd.Parameters.AddWithValue("pmode", posix.Mode);
                    cmd.Parameters.AddWithValue("puid", posix.Uid);
                    cmd.Parameters.AddWithValue("pgid", posix.Gid);
                    cmd.Parameters.AddWithValue("pdos", posix.DosAttributes);
                    cmd.Parameters.Add(new NpgsqlParameter("patime", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = posix.AccessedUtc.HasValue ? Converters.AsUtc(posix.AccessedUtc.Value) : DBNull.Value });
                    cmd.Parameters.Add(new NpgsqlParameter("pmtime", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = posix.ModifiedUtc.HasValue ? Converters.AsUtc(posix.ModifiedUtc.Value) : DBNull.Value });
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        if (await reader.ReadAsync(token).ConfigureAwait(false)) row = Converters.ReadExtent(reader);
                    }
                }
                if (row == null)
                {
                    await tx.RollbackAsync(token).ConfigureAwait(false);
                    return null;
                }

                row.Labels = new List<string>();
                row.Tags = new Dictionary<string, string>();
                Dictionary<string, Extent> byId = new Dictionary<string, Extent> { { row.Id, row } };
                await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT label FROM extent_labels WHERE extent_id = @id;", connection, tx))
                {
                    cmd.Parameters.AddWithValue("id", row.Id);
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false)) row.Labels.Add(reader.GetString(0));
                    }
                }
                await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT tag_key, tag_value FROM extent_tags WHERE extent_id = @id;", connection, tx))
                {
                    cmd.Parameters.AddWithValue("id", row.Id);
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false)) row.Tags[reader.GetString(0)] = reader.GetString(1);
                    }
                }
                await PostgresqlObjectAttributes.HydrateAsync(sql => new NpgsqlCommand(sql, connection, tx), byId, false, token).ConfigureAwait(false);

                List<ContentPiece> pieces = new List<ContentPiece>();
                if (row.ContentForm == ContentFormEnum.Pieces)
                {
                    await using (NpgsqlCommand cmd = new NpgsqlCommand(Queries.ContentPieceQueries.ReadPieces, connection, tx))
                    {
                        cmd.Parameters.AddWithValue("id", row.Id);
                        await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                        {
                            while (await reader.ReadAsync(token).ConfigureAwait(false)) pieces.Add(Queries.ContentPieceQueries.Read(reader));
                        }
                    }
                }
                await using (NpgsqlCommand queue = new NpgsqlCommand(Queries.ContentPieceQueries.QueueRecord, connection, tx))
                {
                    queue.Parameters.AddWithValue("cid", row.ContainerId);
                    queue.Parameters.AddWithValue("oid", row.ObjectId);
                    queue.Parameters.AddWithValue("rec", _Json.SerializeJson(Storage.Manifest.ManifestRecord.ForVersion(row, row.ContentForm == ContentFormEnum.Pieces ? pieces : null), false) ?? "{}");
                    await queue.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
                await tx.CommitAsync(token).ConfigureAwait(false);
                return row;
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<long>> ListPiecedObjectsAsync(long afterObjectId, TimeSpan quiet, int limit, CancellationToken token = default)
        {
            List<long> ids = new List<long>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT object_id FROM extents WHERE content_form = 2 AND state = 'Active' AND object_id > @after AND last_update_utc < now() - @quiet ORDER BY object_id LIMIT @limit;"))
            {
                cmd.Parameters.AddWithValue("after", afterObjectId);
                cmd.Parameters.AddWithValue("quiet", quiet);
                cmd.Parameters.AddWithValue("limit", limit);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) ids.Add(reader.GetInt64(0));
                }
            }
            return ids;
        }

        /// <inheritdoc />
        public async Task<List<ContentPiece>> ReadPiecesAsync(string versionRowId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(versionRowId)) throw new ArgumentNullException(nameof(versionRowId));
            List<ContentPiece> pieces = new List<ContentPiece>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(Queries.ContentPieceQueries.ReadPieces))
            {
                cmd.Parameters.AddWithValue("id", versionRowId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) pieces.Add(Queries.ContentPieceQueries.Read(reader));
                }
            }
            return pieces;
        }

        /// <inheritdoc />
        public async Task<long> AllocateObjectIdAsync(CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT nextval('object_id_seq');"))
            {
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return Convert.ToInt64(value);
            }
        }

        /// <inheritdoc />
        public async Task<bool> RecordPendingAsync(Extent pending, CancellationToken token = default)
        {
            if (pending == null) throw new ArgumentNullException(nameof(pending));
            if (String.IsNullOrEmpty(pending.StorageLocation)) throw new ArgumentException("An intent row needs the file's storage location.", nameof(pending));

            await using (NpgsqlCommand cmd = _IntentSource.CreateCommand(Queries.ExtentReferenceQueries.InsertPending))
            {
                cmd.Parameters.AddWithValue("id", pending.Id);
                cmd.Parameters.AddWithValue("cid", pending.ContainerId);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", pending.Key));
                cmd.Parameters.AddWithValue("driver", pending.StorageDriver.ToString());
                cmd.Parameters.AddWithValue("loc", pending.StorageLocation);
                cmd.Parameters.AddWithValue("vt", (short)pending.ValueType);
                cmd.Parameters.AddWithValue("ver", pending.Version);
                cmd.Parameters.Add(new NpgsqlParameter("src", NpgsqlTypes.NpgsqlDbType.Varchar) { Value = (object?)pending.SourceExtentId ?? DBNull.Value });
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    // The object ID the intent took (migration 22): the key's prior object, or a new one.
                    if (await reader.ReadAsync(token).ConfigureAwait(false) && !reader.IsDBNull(1))
                    {
                        pending.ObjectId = reader.GetInt64(1);
                        pending.PriorFound = !reader.IsDBNull(7);
                        PosixAttributes prior = new PosixAttributes
                        {
                            Mode = reader.GetInt32(2),
                            Uid = reader.GetInt64(3),
                            Gid = reader.GetInt64(4),
                            LinkCount = Math.Max(1, reader.GetInt32(5)),
                            DosAttributes = reader.GetInt32(6)
                        };
                        if (!prior.IsDefault()) prior.BirthUtc = reader.IsDBNull(7) ? null : DateTime.SpecifyKind(reader.GetDateTime(7), DateTimeKind.Utc);
                        pending.Posix = PosixAttributes.NullIfDefault(prior);
                    }
                }
            }
            return true;
        }

        /// <inheritdoc />
        public async Task DiscardPendingAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            await using (NpgsqlCommand cmd = _IntentSource.CreateCommand(Queries.ExtentReferenceQueries.DiscardPending))
            {
                cmd.Parameters.AddWithValue("id", id);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<bool> AbandonPendingAsync(string id, Func<CancellationToken, Task> destroyFile, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            if (destroyFile == null) throw new ArgumentNullException(nameof(destroyFile));

            await using (NpgsqlConnection connection = await _IntentSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                // The write's transaction deletes the intent row as it makes the extent live. If that transaction is
                // still being settled by the server (the connection dropped during COMMIT), this waits for it; when it
                // committed, the intent is gone and another row carries its id, and the file belongs to that row. No row at
                // all means the write never committed and a database crash lost its intent: the file goes.
                await using (NpgsqlCommand cmd = new NpgsqlCommand(Queries.ExtentReferenceQueries.LockPending, connection, tx))
                {
                    cmd.Parameters.AddWithValue("id", id);
                    object? pending = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                    if (pending == null)
                    {
                        // A statement of its own, so its snapshot is taken after the wait above.
                        await using (NpgsqlCommand exists = new NpgsqlCommand(Queries.ExtentReferenceQueries.AnyRow, connection, tx))
                        {
                            exists.Parameters.AddWithValue("id", id);
                            if (await exists.ExecuteScalarAsync(token).ConfigureAwait(false) != null)
                            {
                                await tx.RollbackAsync(token).ConfigureAwait(false);
                                return false;
                            }
                        }
                    }
                }

                // The file goes before the row: a file never outlives the row that names it (D37).
                await destroyFile(token).ConfigureAwait(false);
                await using (NpgsqlCommand cmd = new NpgsqlCommand(Queries.ExtentReferenceQueries.DiscardPending, connection, tx))
                {
                    cmd.Parameters.AddWithValue("id", id);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
                await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
                return true;
            }
        }

        /// <summary>
        /// Of the given extent identifiers, return those that have a row in any state, in one query.
        /// </summary>
        /// <param name="ids">Extent identifiers.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The identifiers that exist.</returns>
        public async Task<HashSet<string>> ReadExistingIdsAsync(IReadOnlyCollection<string> ids, CancellationToken token = default)
        {
            if (ids == null) throw new ArgumentNullException(nameof(ids));
            HashSet<string> found = new HashSet<string>(StringComparer.Ordinal);
            if (ids.Count == 0) return found;

            string[] values = new string[ids.Count];
            int i = 0;
            foreach (string id in ids) values[i++] = id ?? String.Empty;

            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(Queries.StructuredValueQueries.ExistingIds))
            {
                cmd.Parameters.Add(new NpgsqlParameter("ids", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Varchar) { Value = values });
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) found.Add(reader.GetString(0));
                }
            }
            return found;
        }

        #endregion

        #region Private-Methods

        private async Task ClaimExpiredVersionedAsync(int limit, List<Extent> results, CancellationToken token)
        {
            // Versioned containers (D2): TTL expiry is a delete without a version ID. Each expired key is handled in its
            // own transaction under the key's lock: the value, string or structured, becomes a noncurrent version (D10)
            // and a delete marker is added.
            List<KeyValuePair<string, string>> keys = new List<KeyValuePair<string, string>>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT e.container_id, " + NamespaceSql.CurrentKeyE + " FROM extents e JOIN containers c ON c.id = e.container_id " +
                "WHERE e.state = 'Active' AND e.expires_utc IS NOT NULL AND e.expires_utc <= now() AND c.versioning_state <> 'Unversioned' " +
                "ORDER BY e.expires_utc ASC LIMIT @limit;"))
            {
                cmd.Parameters.AddWithValue("limit", limit);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                        keys.Add(new KeyValuePair<string, string>(reader.GetString(0), PostgresqlKeys.Read(reader, 1)));
                }
            }

            foreach (KeyValuePair<string, string> pair in keys)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
                    await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
                    {
                        await LockKeyAsync(connection, tx, pair.Key, pair.Value, token).ConfigureAwait(false);
                        ContainerVersioningStateEnum versioning = await PostgresqlVersioning.ReadStateAsync(connection, tx, pair.Key, token).ConfigureAwait(false);
                        if (!PostgresqlVersioning.IsVersioned(versioning))
                        {
                            await tx.RollbackAsync(token).ConfigureAwait(false);
                            continue;
                        }

                        VersionRetireOutcome outcome = await PostgresqlVersioning.RetireAsync(
                            connection, tx, pair.Key, pair.Value, versioning, RetireScopeEnum.ExpiredOnly, false, false, true, token).ConfigureAwait(false);
                        if (outcome.ActiveCount > 0)
                            await AdjustCountersAsync(connection, tx, pair.Key, -outcome.ActiveCount, -outcome.ActiveBytes, token).ConfigureAwait(false);
                        await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
                        PostgresqlVersioning.Record(outcome, versioning);
                        results.AddRange(outcome.Retired);
                        results.AddRange(outcome.ReclaimedCurrent);
                    }
                }
                catch (PostgresException ex) when (ex.SqlState == _UniqueViolation || ex.SqlState == _DeadlockDetected || ex.SqlState == _SerializationFailure)
                {
                    // A concurrent writer won the key; a later pass picks it up if it is still expired.
                }
            }
        }

        /// <inheritdoc />
        public async Task<int> RestoreNoncurrentVersionsAsync(string containerId, string key, IReadOnlyList<Extent> versions, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (versions == null) throw new ArgumentNullException(nameof(versions));
            if (versions.Count == 0) return 0;

            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await LockKeyAsync(connection, tx, containerId, key, token).ConfigureAwait(false);
                long bytes = 0;
                foreach (Extent version in versions)
                {
                    version.State = ExtentStateEnum.Noncurrent;
                    version.IsDeleteMarker = false;
                    if (!version.NoncurrentSinceUtc.HasValue) version.NoncurrentSinceUtc = DateTime.UtcNow;
                    await InsertExtentAsync(connection, tx, version, token).ConfigureAwait(false);
                    bytes += version.SizeBytes;
                }
                await PostgresqlVersioning.AdjustCountersAsync(connection, tx, containerId, versions.Count, bytes, 0, token).ConfigureAwait(false);

                // Re-order the key's versions: the current version newest, the rest by creation time.
                List<string> ordered = new List<string>();
                await using (NpgsqlCommand list = new NpgsqlCommand(
                    "SELECT id FROM extents WHERE " + NamespaceSql.HistoryKey + " AND state IN ('Active', 'Noncurrent', 'DeleteMarker') " +
                    "ORDER BY (state = 'Active'), created_utc, version_seq;", connection, tx))
                {
                    list.Parameters.AddWithValue("cid", containerId);
                    list.Parameters.Add(PostgresqlKeys.Param("key", key));
                    await using (NpgsqlDataReader reader = await list.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false)) ordered.Add(reader.GetString(0));
                    }
                }
                foreach (string id in ordered)
                {
                    await using (NpgsqlCommand seq = new NpgsqlCommand("UPDATE extents SET version_seq = nextval('extents_version_seq') WHERE id = @id;", connection, tx))
                    {
                        seq.Parameters.AddWithValue("id", id);
                        await seq.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }
                }

                await Jobs.JobFence.CheckAsync(connection, tx, token).ConfigureAwait(false);
                await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            }

            return versions.Count;
        }

        /// <inheritdoc />
        public async Task<Extent?> UpdateNoncurrentLabelsAndTagsAsync(string containerId, string key, string versionId, List<string>? labels, Dictionary<string, string>? tags, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (versionId == null) throw new ArgumentNullException(nameof(versionId));
            string? id = null;
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await using (NpgsqlCommand find = new NpgsqlCommand(
                    "UPDATE extents SET last_update_utc = now() WHERE id = (SELECT id FROM extents WHERE " + NamespaceSql.HistoryKey + " AND version_id = @vid AND state = 'Noncurrent' LIMIT 1 FOR UPDATE) RETURNING id;",
                    connection, tx))
                {
                    find.Parameters.AddWithValue("cid", containerId);
                    find.Parameters.Add(PostgresqlKeys.Param("key", key));
                    find.Parameters.AddWithValue("vid", versionId);
                    object? found = await find.ExecuteScalarAsync(token).ConfigureAwait(false);
                    if (found == null || found is DBNull)
                    {
                        await tx.RollbackAsync(token).ConfigureAwait(false);
                        return null;
                    }
                    id = (string)found;
                }

                if (labels != null)
                {
                    await using (NpgsqlCommand clear = new NpgsqlCommand("DELETE FROM extent_labels WHERE extent_id = @eid;", connection, tx))
                    {
                        clear.Parameters.AddWithValue("eid", id);
                        await clear.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }
                    foreach (string label in labels)
                    {
                        await using (NpgsqlCommand cmd = new NpgsqlCommand("INSERT INTO extent_labels (extent_id, container_id, label) VALUES (@eid, @cid, @label);", connection, tx))
                        {
                            cmd.Parameters.AddWithValue("eid", id);
                            cmd.Parameters.AddWithValue("cid", containerId);
                            cmd.Parameters.AddWithValue("label", label);
                            await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                        }
                    }
                }

                if (tags != null)
                {
                    await using (NpgsqlCommand clear = new NpgsqlCommand("DELETE FROM extent_tags WHERE extent_id = @eid;", connection, tx))
                    {
                        clear.Parameters.AddWithValue("eid", id);
                        await clear.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }
                    foreach (KeyValuePair<string, string> tag in tags)
                    {
                        await using (NpgsqlCommand cmd = new NpgsqlCommand("INSERT INTO extent_tags (extent_id, container_id, tag_key, tag_value) VALUES (@eid, @cid, @k, @v);", connection, tx))
                        {
                            cmd.Parameters.AddWithValue("eid", id);
                            cmd.Parameters.AddWithValue("cid", containerId);
                            cmd.Parameters.AddWithValue("k", tag.Key);
                            cmd.Parameters.AddWithValue("v", tag.Value);
                            await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                        }
                    }
                }

                await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            }

            return await ReadByIdAsync(id, token).ConfigureAwait(false);
        }

        private static async Task<bool> IsCurrentVersionAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string containerId, string key, string versionId, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "SELECT 1 FROM extents WHERE " + NamespaceSql.LiveKey + " AND state = 'Active' AND version_id = @vid AND (expires_utc IS NULL OR expires_utc > now()) LIMIT 1;",
                connection, tx))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", key));
                cmd.Parameters.AddWithValue("vid", versionId);
                object? found = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return found != null && !(found is DBNull);
            }
        }

        /// <summary>
        /// Take the key's advisory lock and, in the same round trip (S31.4: one batch, each statement run after the one
        /// before it with its own snapshot), check a condition and read the container's versioning state.
        /// <para>
        /// S13.1: with a condition, throw <see cref="ConditionalWriteConflictException"/> unless the key's live current
        /// row satisfies it. The row is read under the lock and <c>FOR UPDATE</c>, so a concurrent change made without
        /// that lock (a data-type command bumping the row's change counter) is waited for and seen.
        /// </para>
        /// <para>
        /// FP6.8: with an access, and while the request checks share modes (<see cref="FileState.ShareModeScope"/>), throw
        /// <see cref="ShareModeConflictException"/> when another client's open of the file does not share it.
        /// </para>
        /// </summary>
        /// <returns>The versioning state when <paramref name="readVersioning"/>, otherwise
        /// <see cref="ContainerVersioningStateEnum.Unversioned"/>.</returns>
        private static async Task<ContainerVersioningStateEnum> LockKeyAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string containerId, string key, ObjectWriteCondition? condition, bool readVersioning, CancellationToken token, FileShareAccessEnum? access = null)
        {
            await using (NpgsqlBatch batch = new NpgsqlBatch(connection, tx))
            {
                NpgsqlBatchCommand advisory = new NpgsqlBatchCommand(Queries.SnapshotQueries.FenceKeyAndFolderLock);
                advisory.Parameters.AddWithValue("fence", containerId);
                advisory.Parameters.AddWithValue("id", PepperX.Core.DataTypes.KeyLockOrder.LockId(containerId, key));
                advisory.Parameters.Add(PostgresqlKeys.Param("key", key));
                batch.BatchCommands.Add(advisory);
                if (condition != null)
                {
                    NpgsqlBatchCommand current = new NpgsqlBatchCommand(
                        "SELECT id, version FROM extents WHERE " + NamespaceSql.LiveKey + " AND state = 'Active' AND " + _Live + " LIMIT 1 FOR UPDATE;");
                    current.Parameters.AddWithValue("cid", containerId);
                    current.Parameters.Add(PostgresqlKeys.Param("key", key));
                    batch.BatchCommands.Add(current);
                }

                if (readVersioning)
                {
                    NpgsqlBatchCommand state = new NpgsqlBatchCommand("SELECT versioning_state FROM containers WHERE id = @cid;");
                    state.Parameters.AddWithValue("cid", containerId);
                    batch.BatchCommands.Add(state);
                }

                string? shareClient = access.HasValue ? FileState.ShareModeScope.Client : null;
                if (shareClient != null) batch.BatchCommands.Add(PostgresqlShareModes.ByKey(containerId, key, access!.Value, shareClient));

                string? currentId = null;
                long currentVersion = 0;
                object? versioning = null;
                await using (NpgsqlDataReader reader = await batch.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (condition != null)
                    {
                        await reader.NextResultAsync(token).ConfigureAwait(false);
                        if (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            currentId = reader.GetString(0);
                            currentVersion = reader.GetInt64(1);
                        }
                    }

                    if (readVersioning)
                    {
                        await reader.NextResultAsync(token).ConfigureAwait(false);
                        if (await reader.ReadAsync(token).ConfigureAwait(false)) versioning = reader.GetValue(0);
                    }

                    if (shareClient != null)
                    {
                        await reader.NextResultAsync(token).ConfigureAwait(false);
                        await PostgresqlShareModes.RequireNoneAsync(reader, key, access!.Value, token).ConfigureAwait(false);
                    }
                }

                if (condition != null && !condition.IsSatisfiedBy(currentId, currentVersion)) throw new ConditionalWriteConflictException(key);
                return readVersioning ? PostgresqlVersioning.Parse(versioning) : ContainerVersioningStateEnum.Unversioned;
            }
        }

        /// <summary>
        /// S13.3: tombstone a key's live current row in an unversioned container only when it satisfies the condition,
        /// under the key lock, and release its counters, in one transaction.
        /// </summary>
        private async Task<Extent?> MarkDeletingConditionalAsync(string containerId, string key, bool liveOnly, ObjectWriteCondition condition, ExtentCurrentDeleteResult oneName, CancellationToken token)
        {
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await LockKeyAsync(connection, tx, containerId, key, condition, false, token, FileShareAccessEnum.Delete).ConfigureAwait(false);

                if (await UnlinkLinkedNameAsync(connection, tx, containerId, key, token).ConfigureAwait(false) == true)
                {
                    await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
                    oneName.Found = true;
                    return null;
                }

                Extent? extent = await TombstoneAsync(connection, tx, containerId, key, liveOnly, token).ConfigureAwait(false);

                if (extent == null)
                {
                    await tx.RollbackAsync(token).ConfigureAwait(false);
                    return null;
                }

                await AdjustCountersAsync(connection, tx, containerId, -1, -extent.SizeBytes, token).ConfigureAwait(false);
                await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
                return extent;
            }
        }

        /// <summary>
        /// Serialize writers of one key until the transaction ends, with the lock every data-type command takes
        /// (<see cref="PepperX.Core.DataTypes.KeyLockOrder.LockId"/>), so a REST, S3, WebSocket, or MCP write and a
        /// command such as <c>INCR</c> or <c>APPEND</c> on the same key exclude each other on every node.
        /// </summary>
        internal static async Task LockKeyAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string containerId, string key, CancellationToken token)
        {
            await using (NpgsqlCommand advisory = new NpgsqlCommand(Queries.SnapshotQueries.FenceKeyAndFolderLock, connection, tx))
            {
                advisory.Parameters.AddWithValue("fence", containerId);
                advisory.Parameters.AddWithValue("id", PepperX.Core.DataTypes.KeyLockOrder.LockId(containerId, key));
                advisory.Parameters.Add(PostgresqlKeys.Param("key", key));
                await advisory.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        private async Task<long> ReadVersionSequenceAsync(string containerId, string key, string versionId, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT version_seq FROM extents WHERE " + NamespaceSql.HistoryKey + " AND version_id = @vid AND state IN ('Active', 'Noncurrent', 'DeleteMarker') ORDER BY version_seq DESC LIMIT 1;"))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", key));
                cmd.Parameters.AddWithValue("vid", versionId);
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                // An unknown version ID marker starts after the whole key.
                return value == null || value == DBNull.Value ? 0 : Convert.ToInt64(value);
            }
        }

        private async Task<List<Extent>> ReadVersionPageAsync(string containerId, string prefix, string? afterKey, long afterSeq, byte[]? fromBytes, bool linked, int limit, CancellationToken token)
        {
            await CatchUpAsync(containerId, prefix, token).ConfigureAwait(false);
            List<NpgsqlParameter> parameters = new List<NpgsqlParameter>();
            StringBuilder where = new StringBuilder("e.container_id = @cid AND ((e.state = 'Active' AND (e.expires_utc IS NULL OR e.expires_utc > now())) OR e.state IN ('Noncurrent', 'DeleteMarker'))");
            parameters.Add(new NpgsqlParameter("cid", containerId));
            if (prefix.Length > 0)
            {
                where.Append(" AND e.object_key >= @prefixlo AND (@prefixhi IS NULL OR e.object_key < @prefixhi)");
                PostgresqlKeys.AddPrefixRange(parameters, "prefixlo", "prefixhi", prefix);
            }

            if (fromBytes != null)
            {
                where.Append(" AND e.object_key >= @kfrom");
                parameters.Add(PostgresqlKeys.Bytes("kfrom", fromBytes));
            }
            else if (afterKey != null)
            {
                if (afterSeq > 0)
                {
                    where.Append(" AND (e.object_key > @kafter OR (e.object_key = @kafter AND e.version_seq < @safter))");
                    parameters.Add(new NpgsqlParameter("safter", afterSeq));
                }
                else
                {
                    where.Append(" AND e.object_key > @kafter");
                }

                parameters.Add(PostgresqlKeys.Param("kafter", afterKey));
            }

            string sql = "SELECT " + PrefixColumns() + ", " + _IsLatest + " AS is_latest FROM extents e WHERE " + where.ToString() +
                " ORDER BY e.object_key ASC, e.version_seq DESC LIMIT @limit";
            // FP4.9: every name of a hard-linked file lists the file's versions.
            if (linked)
            {
                sql = "SELECT * FROM ((" + sql + ") UNION ALL (SELECT " + PrefixColumns().Replace("e.object_key,", "nm.k AS object_key,", StringComparison.Ordinal) + ", " + _IsLatest + " AS is_latest" +
                    _OtherNames + " WHERE " + where.ToString().Replace("e.object_key", "nm.k", StringComparison.Ordinal) +
                    " AND e.object_id IN (SELECT x.object_id FROM extents x WHERE x.container_id = @cid AND x.nlink > 1 AND x.state = 'Active'))) v ORDER BY v.object_key ASC, v.version_seq DESC LIMIT @limit";
            }
            sql += ";";
            parameters.Add(new NpgsqlParameter("limit", limit));

            List<Extent> rows = new List<Extent>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(sql))
            {
                foreach (NpgsqlParameter parameter in parameters) cmd.Parameters.Add(parameter);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        Extent extent = Converters.ReadExtent(reader);
                        extent.IsLatest = reader.GetBoolean(reader.GetOrdinal("is_latest"));
                        rows.Add(extent);
                    }
                }
            }

            return rows;
        }

        private static bool ConditionMet(ExpiryConditionEnum condition, DateTime? current, DateTime? requested)
        {
            switch (condition)
            {
                case ExpiryConditionEnum.IfNoExpiry:
                    return !current.HasValue;
                case ExpiryConditionEnum.IfHasExpiry:
                    return current.HasValue;
                case ExpiryConditionEnum.IfGreater:
                    // No current expiry is an infinite TTL: nothing is greater, so GT never applies to it.
                    if (!current.HasValue) return false;
                    if (!requested.HasValue) return true;
                    return requested.Value > current.Value;
                case ExpiryConditionEnum.IfLess:
                    // No current expiry is an infinite TTL: any finite expiry is less.
                    if (!requested.HasValue) return false;
                    if (!current.HasValue) return true;
                    return requested.Value < current.Value;
                default:
                    return true;
            }
        }

        internal static async Task<long> TombstoneExpiredAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string containerId, string key, CancellationToken token)
        {
            long size = -1;
            long version = -1;
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "UPDATE extents SET state = 'Deleting', version = version + 1, last_update_utc = now() WHERE " + NamespaceSql.LiveKey + " AND state = 'Active' " +
                "AND expires_utc IS NOT NULL AND expires_utc <= now() RETURNING size_bytes, version;", connection, tx))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", key));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        size = reader.GetInt64(0);
                        version = reader.GetInt64(1);
                    }
                }
            }

            if (size >= 0) await AdjustCountersAsync(connection, tx, containerId, -1, -size, token).ConfigureAwait(false);
            return version;
        }

        internal static long NextVersion(long requested, long priorVersion)
        {
            // A new extent for a key continues the key's change counter, so a WATCH on the key sees the
            // overwrite even though the extent id changed. A brand-new key starts at 1; version 0 is reserved
            // for rows written before v0.2.0.
            long next = priorVersion >= 0 ? priorVersion + 1 : 1;
            return Math.Max(requested, next);
        }

        private static async Task<long> NextObjectIdAsync(NpgsqlConnection connection, NpgsqlTransaction tx, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT nextval('object_id_seq');", connection, tx))
            {
                return Convert.ToInt64(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false));
            }
        }

        /// <summary>
        /// The rest of a content commit (FILE_PROTOCOLS_PLAN.md FP1.3), in the transaction that inserts the version row: the
        /// data extents written for it become state Piece, its pieces are inserted, and its manifest record is queued. One
        /// round trip; nothing for a whole-object write.
        /// </summary>
        private static async Task CommitContentAsync(NpgsqlConnection connection, NpgsqlTransaction tx, Extent extent, ExtentStateEnum state, CancellationToken token)
        {
            bool data = extent.CommitDataExtents != null && extent.CommitDataExtents.Count > 0;
            bool pieces = extent.CommitPieces != null && extent.CommitPieces.Count > 0;
            bool record = extent.Manifested && state == ExtentStateEnum.Active;
            if (!data && !pieces && !record) return;

            await using (NpgsqlBatch batch = new NpgsqlBatch(connection, tx))
            {
                NpgsqlBatchCommand? promote = null;
                if (data)
                {
                    promote = new NpgsqlBatchCommand(Queries.ContentPieceQueries.PromoteData);
                    Queries.ContentPieceQueries.AddDataParameters(promote, extent.CommitDataExtents!);
                    batch.BatchCommands.Add(promote);
                }
                if (pieces)
                {
                    NpgsqlBatchCommand insert = new NpgsqlBatchCommand(Queries.ContentPieceQueries.InsertPieces);
                    Queries.ContentPieceQueries.AddPieceParameters(insert, extent.Id, extent.CommitPieces!);
                    batch.BatchCommands.Add(insert);
                }
                if (record)
                {
                    NpgsqlBatchCommand queue = new NpgsqlBatchCommand(Queries.ContentPieceQueries.QueueRecord);
                    queue.Parameters.AddWithValue("cid", extent.ContainerId);
                    queue.Parameters.AddWithValue("oid", extent.ObjectId);
                    queue.Parameters.AddWithValue("rec", _Json.SerializeJson(Storage.Manifest.ManifestRecord.ForVersion(extent, extent.CommitPieces), false) ?? "{}");
                    batch.BatchCommands.Add(queue);
                    if (extent.CommitReplaced != null && extent.CommitReplaced.Count > 0)
                    {
                        NpgsqlBatchCommand wait = new NpgsqlBatchCommand(Queries.ExtentReferenceQueries.WaitForContent);
                        wait.Parameters.AddWithValue("ids", extent.CommitReplaced.ToArray());
                        wait.Parameters.AddWithValue("oid", extent.ObjectId);
                        batch.BatchCommands.Add(wait);
                    }
                }
                await batch.ExecuteNonQueryAsync(token).ConfigureAwait(false);

                // A data extent's intent the janitor reclaimed (with its file) cannot be committed.
                if (promote != null && promote.RecordsAffected != extent.CommitDataExtents!.Count)
                    throw new ConcurrentModificationException("A data extent of key '" + PepperX.Core.DataTypes.RedisKeyCodec.Display(extent.Key) + "' was reclaimed before the write committed; retry the operation.");
            }
        }

        private static string PrefixKeyedColumns()
        {
            return PrefixColumns().Replace("e.object_key,", "@key AS object_key,", StringComparison.Ordinal);
        }

        private static string PrefixColumns()
        {
            return "e.id, e.container_id, e.object_key, e.state, e.size_bytes, e.sha256, e.md5, e.etag, e.content_type, e.storage_driver, e.storage_location, e.has_metadata_object, e.created_utc, e.last_update_utc, e.expires_utc, e.value_type, e.version, e.member_count, e.member_bytes, e.snapshot_utc, e.encoding_hint, e.source_extent_id, e.file_extent_id, e.version_id, e.version_seq, e.is_delete_marker, e.noncurrent_since_utc, " +
                "e.content_disposition, e.content_encoding, e.content_language, e.cache_control, e.expires_header, e.checksum_algorithm, e.checksum_value, e.checksum_type, " +
                PostgresqlContentColumns.PrefixedColumns;
        }

        internal static async Task InsertExtentAsync(NpgsqlConnection connection, NpgsqlTransaction tx, Extent extent, CancellationToken token)
        {
            // A write that recorded an intent row before its file (D37) consumes it here, in the transaction that
            // makes the extent live. If the janitor already reclaimed the intent (and the file with it), the
            // write must fail rather than commit a row with no file.
            ExtentStateEnum state = extent.State;
            bool pending = state == ExtentStateEnum.Pending;
            if (pending)
            {
                // The row goes in live. The in-memory extent keeps saying Pending so a retried transaction (the
                // consume above rolled back with it) consumes the intent again; the caller marks it Active once
                // the write commits.
                state = ExtentStateEnum.Active;
            }

            // A piece list has no whole-object digest: its entity tag is its object ID and change counter, so a new object
            // takes its object ID first.
            if (extent.ContentForm == ContentFormEnum.Pieces)
            {
                if (extent.ObjectId == 0) extent.ObjectId = await NextObjectIdAsync(connection, tx, token).ConfigureAwait(false);
                // Unless its writer set one to keep (FP2.5, FP2.6, FP2.7).
                if (!extent.ExplicitEtag) extent.Etag = Helpers.ContentEtag.For(extent.ObjectId, extent.Version);
            }

            // One round trip: the intent row becomes the live row, or (a structured value) is consumed and a row inserted.
            bool promote = pending && extent.ValueType == ValueTypeEnum.String;
            await using (NpgsqlBatch batch = new NpgsqlBatch(connection, tx))
            {
                NpgsqlBatchCommand? consume = null;
                if (pending && !promote)
                {
                    consume = new NpgsqlBatchCommand(Queries.ExtentReferenceQueries.ConsumePending);
                    consume.Parameters.AddWithValue("id", extent.Id);
                    batch.BatchCommands.Add(consume);
                }
                NpgsqlBatchCommand cmd = new NpgsqlBatchCommand(promote ? Queries.ExtentReferenceQueries.PromotePending : Queries.ExtentReferenceQueries.InsertExtent);
                batch.BatchCommands.Add(cmd);
                cmd.Parameters.AddWithValue("id", extent.Id);
                cmd.Parameters.AddWithValue("cid", extent.ContainerId);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", extent.Key));
                cmd.Parameters.AddWithValue("state", state.ToString());
                cmd.Parameters.AddWithValue("size", extent.SizeBytes);
                cmd.Parameters.AddWithValue("sha", extent.Sha256);
                cmd.Parameters.Add(new NpgsqlParameter("md5", NpgsqlTypes.NpgsqlDbType.Varchar) { Value = (object?)extent.Md5 ?? DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("etag", NpgsqlTypes.NpgsqlDbType.Varchar) { Value = (object?)extent.Etag ?? DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("ct", NpgsqlTypes.NpgsqlDbType.Varchar) { Value = (object?)extent.ContentType ?? DBNull.Value });
                cmd.Parameters.AddWithValue("driver", extent.StorageDriver.ToString());
                cmd.Parameters.AddWithValue("loc", extent.StorageLocation);
                cmd.Parameters.AddWithValue("hasobj", extent.HasMetadataObject);
                cmd.Parameters.AddWithValue("cu", Converters.AsUtc(extent.CreatedUtc));
                cmd.Parameters.AddWithValue("lu", Converters.AsUtc(extent.LastUpdateUtc));
                cmd.Parameters.Add(new NpgsqlParameter("exp", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = extent.ExpiresUtc.HasValue ? Converters.AsUtc(extent.ExpiresUtc.Value) : DBNull.Value });
                cmd.Parameters.AddWithValue("vt", (short)extent.ValueType);
                cmd.Parameters.AddWithValue("ver", extent.Version);
                cmd.Parameters.AddWithValue("mc", extent.MemberCount);
                cmd.Parameters.AddWithValue("mb", extent.MemberBytes);
                cmd.Parameters.Add(new NpgsqlParameter("snap", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = extent.SnapshotUtc.HasValue ? Converters.AsUtc(extent.SnapshotUtc.Value) : DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("hint", NpgsqlTypes.NpgsqlDbType.Varchar) { Value = (object?)extent.EncodingHint ?? DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("src", NpgsqlTypes.NpgsqlDbType.Varchar) { Value = (object?)extent.SourceExtentId ?? DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("file", NpgsqlTypes.NpgsqlDbType.Varchar) { Value = (object?)extent.FileExtentId ?? DBNull.Value });
                cmd.Parameters.AddWithValue("vid", extent.VersionId);
                cmd.Parameters.AddWithValue("dm", extent.IsDeleteMarker);
                cmd.Parameters.Add(new NpgsqlParameter("ncs", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = extent.NoncurrentSinceUtc.HasValue ? Converters.AsUtc(extent.NoncurrentSinceUtc.Value) : DBNull.Value });
                PostgresqlObjectAttributes.AddParameters(cmd.Parameters, extent.Attributes);
                PostgresqlContentColumns.AddParameters(cmd.Parameters, extent);
                object? sequence = null;
                await using (NpgsqlDataReader reader = await batch.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    do
                    {
                        if (sequence == null && await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            sequence = reader.GetValue(0);
                            if (reader.FieldCount > 1 && !reader.IsDBNull(1)) extent.ObjectId = reader.GetInt64(1);
                        }
                    }
                    while (await reader.NextResultAsync(token).ConfigureAwait(false));
                }
                if (promote && sequence == null)
                {
                    bool exists;
                    await using (NpgsqlCommand check = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM containers WHERE id = @cid);", connection, tx))
                    {
                        check.Parameters.AddWithValue("cid", extent.ContainerId);
                        exists = await check.ExecuteScalarAsync(token).ConfigureAwait(false) is true;
                    }
                    if (!exists) throw new ContainerNotFoundException(extent.ContainerId);
                }
                if ((promote && sequence == null) || (consume != null && consume.RecordsAffected != 1))
                    throw new ConcurrentModificationException("The intent record of extent " + extent.Id + " was reclaimed before the write committed; retry the operation.");

                // The extents table no longer has a foreign key to containers (an extent a backup references can
                // outlive its container), so the insert itself checks the container before making a row live.
                if (sequence == null || sequence == DBNull.Value) throw new ContainerNotFoundException(extent.ContainerId);

                // The version order (migration v8): the database sequence assigns it when the row is inserted.
                extent.VersionSequence = Convert.ToInt64(sequence);
            }

            await CommitContentAsync(connection, tx, extent, state, token).ConfigureAwait(false);

            foreach (string label in extent.Labels)
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand(
                    "INSERT INTO extent_labels (extent_id, container_id, label) VALUES (@eid, @cid, @label);", connection, tx))
                {
                    cmd.Parameters.AddWithValue("eid", extent.Id);
                    cmd.Parameters.AddWithValue("cid", extent.ContainerId);
                    cmd.Parameters.AddWithValue("label", label);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }

            foreach (KeyValuePair<string, string> tag in extent.Tags)
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand(
                    "INSERT INTO extent_tags (extent_id, container_id, tag_key, tag_value) VALUES (@eid, @cid, @k, @v);", connection, tx))
                {
                    cmd.Parameters.AddWithValue("eid", extent.Id);
                    cmd.Parameters.AddWithValue("cid", extent.ContainerId);
                    cmd.Parameters.AddWithValue("k", tag.Key);
                    cmd.Parameters.AddWithValue("v", tag.Value);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }

            // User metadata and the part layout (migration v9, S06).
            await PostgresqlObjectAttributes.InsertRowsAsync(connection, tx, extent, token).ConfigureAwait(false);
        }

        internal static async Task AdjustCountersAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string containerId, long objectDelta, long byteDelta, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                Queries.ContainerCounterQueries.Adjust, connection, tx))
            {
                cmd.Parameters.AddWithValue("od", objectDelta);
                cmd.Parameters.AddWithValue("bd", byteDelta);
                cmd.Parameters.AddWithValue("cid", containerId);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        private static void AppendLabelFilter(StringBuilder where, List<NpgsqlParameter> parameters, EnumerationQuery query)
        {
            if (query.Labels == null || query.Labels.Count == 0) return;

            string expr = query.CaseInsensitive ? "lower(label)" : "label";
            string match = query.CaseInsensitive ? "lower(label) = ANY(@labels)" : "label = ANY(@labels)";
            string[] values = query.CaseInsensitive ? LowerAll(query.Labels) : query.Labels.ToArray();

            where.Append(" AND e.id IN (SELECT extent_id FROM extent_labels WHERE " + match + " GROUP BY extent_id HAVING COUNT(DISTINCT " + expr + ") = @labelcount)");
            parameters.Add(new NpgsqlParameter("labels", values));
            parameters.Add(new NpgsqlParameter("labelcount", (long)query.Labels.Count));
        }

        private static void AppendTagFilter(StringBuilder where, List<NpgsqlParameter> parameters, EnumerationQuery query)
        {
            if (query.Tags == null || query.Tags.Count == 0) return;

            StringBuilder ors = new StringBuilder();
            int index = 0;
            foreach (KeyValuePair<string, string> tag in query.Tags)
            {
                if (index > 0) ors.Append(" OR ");
                string keyParam = "tk" + index;
                string valueParam = "tv" + index;
                if (query.CaseInsensitive)
                {
                    ors.Append("(lower(tag_key) = @" + keyParam + " AND lower(tag_value) = @" + valueParam + ")");
                    parameters.Add(new NpgsqlParameter(keyParam, tag.Key.ToLowerInvariant()));
                    parameters.Add(new NpgsqlParameter(valueParam, tag.Value.ToLowerInvariant()));
                }
                else
                {
                    ors.Append("(tag_key = @" + keyParam + " AND tag_value = @" + valueParam + ")");
                    parameters.Add(new NpgsqlParameter(keyParam, tag.Key));
                    parameters.Add(new NpgsqlParameter(valueParam, tag.Value));
                }
                index++;
            }

            string keyExpr = query.CaseInsensitive ? "lower(tag_key)" : "tag_key";
            where.Append(" AND e.id IN (SELECT extent_id FROM extent_tags WHERE (" + ors + ") GROUP BY extent_id HAVING COUNT(DISTINCT " + keyExpr + ") = @tagcount)");
            parameters.Add(new NpgsqlParameter("tagcount", (long)query.Tags.Count));
        }

        /// <summary>
        /// Whether a container (or, without one, any container) has a file with more than one name. Reads an index that holds only
        /// such files.
        /// </summary>
        private async Task<bool> HasLinksAsync(string? containerId, CancellationToken token)
        {
            bool one = !String.IsNullOrEmpty(containerId);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT EXISTS (SELECT 1 FROM extents WHERE nlink > 1 AND state = 'Active'" + (one ? " AND container_id = @cid" : String.Empty) + ");"))
            {
                if (one) cmd.Parameters.AddWithValue("cid", containerId!);
                return (bool)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!;
            }
        }

        // The names a hard-linked file has besides the one its row is stored under, as rows of a listing with that name as the key.
        private const string _OtherNames = " FROM extents e CROSS JOIN LATERAL (SELECT p.path AS k FROM (SELECT pepperx_entry_path(n.entry_id) AS path FROM entries n " +
            "WHERE n.object_id = e.object_id AND n.container_id = e.container_id AND NOT n.is_marker) p WHERE p.path IS NOT NULL AND p.path <> e.object_key) nm";

        private static string LinkedNamesSelect(string where)
        {
            return "SELECT " + PrefixColumns().Replace("e.object_key,", "nm.k AS object_key,", StringComparison.Ordinal) + _OtherNames + where.Replace("e.object_key", "nm.k", StringComparison.Ordinal) + " AND e.nlink > 1";
        }

        // A continuation token between two names of one object: its row ID and the last key listed.
        private static string LinkToken(Extent last)
        {
            return last.Id + ":" + PepperX.Core.DataTypes.RedisKeyCodec.ToBase64(last.Key);
        }

        private static bool TryReadLinkToken(string text, out string id, out string key)
        {
            id = text;
            key = String.Empty;
            int at = text.IndexOf(':', StringComparison.Ordinal);
            if (at < 0 || !PepperX.Core.DataTypes.RedisKeyCodec.TryFromBase64(text.Substring(at + 1), out string? decoded) || decoded == null) return false;
            id = text.Substring(0, at);
            key = decoded;
            return true;
        }

        private async Task<long> CountAsync(string where, List<NpgsqlParameter> parameters, CancellationToken token, bool linked = false)
        {
            string sql = "SELECT COUNT(*) FROM extents e" + where;
            if (linked) sql = "SELECT (" + sql + ") + (SELECT COUNT(*)" + _OtherNames + where.Replace("e.object_key", "nm.k", StringComparison.Ordinal) + " AND e.nlink > 1)";
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(sql + ";"))
            {
                foreach (NpgsqlParameter p in parameters) cmd.Parameters.Add(p.Clone());
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result == null || result == DBNull.Value ? 0 : Convert.ToInt64(result);
            }
        }

        private async Task HydrateAsync(List<Extent> extents, bool includeParts, CancellationToken token)
        {
            if (extents.Count == 0) return;

            string[] ids = new string[extents.Count];
            Dictionary<string, Extent> byId = new Dictionary<string, Extent>();
            List<Extent>? again = null;
            for (int i = 0; i < extents.Count; i++)
            {
                ids[i] = extents[i].Id;
                extents[i].Labels = new List<string>();
                extents[i].Tags = new Dictionary<string, string>();
                // Two names of one hard-linked file are two entries of one row.
                if (!byId.TryAdd(extents[i].Id, extents[i])) (again ??= new List<Extent>()).Add(extents[i]);
            }

            // One round trip: file protocols read an object several times for each open, so four of them were most of its cost.
            await using (NpgsqlBatch batch = _DataSource.CreateBatch())
            {
                NpgsqlBatchCommand labels = new NpgsqlBatchCommand("SELECT extent_id, label FROM extent_labels WHERE extent_id = ANY(@ids)");
                labels.Parameters.AddWithValue("ids", ids);
                batch.BatchCommands.Add(labels);
                NpgsqlBatchCommand tags = new NpgsqlBatchCommand("SELECT extent_id, tag_key, tag_value FROM extent_tags WHERE extent_id = ANY(@ids)");
                tags.Parameters.AddWithValue("ids", ids);
                batch.BatchCommands.Add(tags);
                PostgresqlObjectAttributes.AddHydrate(batch, byId, includeParts);
                await using (NpgsqlDataReader reader = await batch.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        if (byId.TryGetValue(reader.GetString(0), out Extent? extent)) extent.Labels.Add(reader.GetString(1));
                    }
                    await reader.NextResultAsync(token).ConfigureAwait(false);
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        if (byId.TryGetValue(reader.GetString(0), out Extent? extent)) extent.Tags[reader.GetString(1)] = reader.GetString(2);
                    }
                    await reader.NextResultAsync(token).ConfigureAwait(false);
                    await PostgresqlObjectAttributes.ReadHydratedAsync(reader, byId, token, includeParts).ConfigureAwait(false);
                }
            }
            if (again == null) return;
            foreach (Extent extent in again)
            {
                Extent first = byId[extent.Id];
                extent.Labels = new List<string>(first.Labels);
                extent.Tags = new Dictionary<string, string>(first.Tags);
                extent.Attributes = ObjectAttributes.CloneOrNull(first.Attributes);
            }
        }

        private static string OrderByClause(EnumerationOrderEnum ordering, bool linked)
        {
            // With hard links a row ID is not unique in a listing, so the key breaks the tie.
            switch (ordering)
            {
                case EnumerationOrderEnum.CreatedAscending:
                    return linked ? " ORDER BY e.id ASC, e.object_key ASC" : " ORDER BY e.id ASC";
                case EnumerationOrderEnum.KeyAscending:
                    return " ORDER BY e.object_key ASC, e.id ASC";
                case EnumerationOrderEnum.KeyDescending:
                    return " ORDER BY e.object_key DESC, e.id DESC";
                default:
                    return linked ? " ORDER BY e.id DESC, e.object_key ASC" : " ORDER BY e.id DESC";
            }
        }

        // FP3.7: a key-ordered listing of one container with no filter but a prefix and a start key reads the entry tree.
        // Brings the stored keys of a prefix range (the whole container without a prefix; every moving container without one) up to
        // date while a rename job covers it (F25).
        private Task CatchUpAsync(string? containerId, string? prefix, CancellationToken token)
        {
            byte[]? lo = String.IsNullOrEmpty(prefix) ? null : PostgresqlKeys.PrefixLow(prefix);
            byte[]? hi = lo == null ? null : PostgresqlKeys.PrefixHigh(lo);
            return PostgresqlRenameCatchUp.EnsureAsync(_DataSource, String.IsNullOrEmpty(containerId) ? null : containerId, lo, hi, token);
        }

        private static bool CanWalk(string? containerId, EnumerationQuery query)
        {
            return !String.IsNullOrEmpty(containerId)
                && query.Ordering == EnumerationOrderEnum.KeyAscending
                && String.IsNullOrEmpty(query.Suffix)
                && !query.CreatedAfterUtc.HasValue
                && !query.CreatedBeforeUtc.HasValue
                && (query.ValueTypes == null || query.ValueTypes.Count == 0)
                && (query.Labels == null || query.Labels.Count == 0)
                && (query.Tags == null || query.Tags.Count == 0)
                && (query.Names == null || query.Names.Count == 0)
                && query.Skip == 0;
        }

        // The byte-ordered walk of the entry tree (pepperx_walk) joined to each key's current row, with the keys the tree
        // gives (layout 4.9 and 7.5). A walked key whose row is expired is passed over, so the walk goes on until the page is full.
        private async Task<EnumerationResult<Extent>> WalkAsync(string containerId, EnumerationQuery query, bool includeExpired, string where, List<NpgsqlParameter> countParameters, CancellationToken token)
        {
            int want = query.MaxResults + 1;
            // An inclusive start (KeyAtOrAfter) holds for the first query only; later ones resume after the last key walked.
            bool inclusive = query.KeyAfter == null && query.KeyAtOrAfter != null;
            string? after = inclusive ? query.KeyAtOrAfter : query.KeyAfter;
            if (query.KeyAfter != null && query.KeyAtOrAfter != null && PepperX.Core.DataTypes.RedisKeyComparer.Instance.Compare(query.KeyAtOrAfter, query.KeyAfter) > 0)
            {
                after = query.KeyAtOrAfter;
                inclusive = true;
            }
            List<Extent> results = new List<Extent>();
            string sql = "SELECT " + PrefixColumns().Replace("e.object_key,", "w.k AS object_key,", StringComparison.Ordinal) +
                ", w.k AS walked_key FROM pepperx_walk(@cid, @pfx, @after, @n, @incl) WITH ORDINALITY w(oid, k, ord) " +
                "LEFT JOIN extents e ON e.object_id = w.oid AND e.container_id = @cid AND e.state = 'Active'" +
                (includeExpired ? String.Empty : " AND (e.expires_utc IS NULL OR e.expires_utc > now())") +
                " ORDER BY w.ord;";
            while (results.Count < want)
            {
                int n = want - results.Count;
                int walked = 0;
                await using (NpgsqlCommand cmd = _DataSource.CreateCommand(sql))
                {
                    cmd.Parameters.AddWithValue("cid", containerId);
                    cmd.Parameters.Add(PostgresqlKeys.ParamOrNull("pfx", String.IsNullOrEmpty(query.Prefix) ? null : query.Prefix));
                    cmd.Parameters.Add(PostgresqlKeys.ParamOrNull("after", after));
                    cmd.Parameters.AddWithValue("n", n);
                    cmd.Parameters.AddWithValue("incl", inclusive);
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        int idOrdinal = reader.GetOrdinal("id");
                        int walkedOrdinal = reader.GetOrdinal("walked_key");
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            walked++;
                            after = PostgresqlKeys.Read(reader, walkedOrdinal);
                            inclusive = false;
                            if (reader.IsDBNull(idOrdinal)) continue;
                            results.Add(Converters.ReadExtent(reader));
                        }
                    }
                }
                if (walked < n) break;
            }

            bool more = results.Count > query.MaxResults;
            if (more) results.RemoveAt(results.Count - 1);
            await HydrateAsync(results, false, token).ConfigureAwait(false);
            if (query.IncludeTotals)
            {
                bool linked = await HasLinksAsync(containerId, token).ConfigureAwait(false);
                long total = await CountAsync(where, countParameters, token, linked).ConfigureAwait(false);
                return BuildResult(query, total, total, results);
            }
            EnumerationResult<Extent> result = new EnumerationResult<Extent>
            {
                MaxResults = query.MaxResults,
                TotalRecords = results.Count,
                Objects = results,
                RecordsRemaining = more ? 1 : 0,
                EndOfResults = !more
            };
            result.EndUtc = DateTime.UtcNow;
            return result;
        }

        private static EnumerationResult<Extent> BuildResult(EnumerationQuery query, long total, long available, List<Extent> results)
        {
            EnumerationResult<Extent> result = new EnumerationResult<Extent>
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
            {
                Extent last = results[results.Count - 1];
                result.ContinuationToken = last.Posix != null && last.Posix.LinkCount > 1 ? LinkToken(last) : last.Id;
            }

            result.EndUtc = DateTime.UtcNow;
            return result;
        }

        private static string[] LowerAll(List<string> values)
        {
            string[] result = new string[values.Count];
            for (int i = 0; i < values.Count; i++) result[i] = values[i].ToLowerInvariant();
            return result;
        }

        #endregion
    }
}
