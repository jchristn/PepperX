namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Diagnostics;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Database.Postgresql.Queries;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Serialization;

    /// <summary>
    /// PostgreSQL implementation of container snapshots (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN2, SN3). A capture fixes one
    /// <c>REPEATABLE READ</c> snapshot of the container, taken while its writers are fenced for at most
    /// <c>Snapshots.MaxCaptureStallMs</c>, and enters every current object, noncurrent version, and delete marker it sees. Strings are
    /// entered by reference to their own extent; structured values by reference to a snapshot file of the version the capture sees
    /// (the value's current one when it matches, otherwise a new one read in the same transaction). While the capture runs, the
    /// reclaimer keeps every extent of the container (<see cref="ExtentReferenceQueries.Referenced"/>), so nothing the capture's
    /// instant includes is destroyed before its reference exists.
    /// </summary>
    public sealed partial class PostgresqlSnapshotMethods : ISnapshotMethods
    {
        #region Private-Members

        private const string _SerializationFailure = "40001";
        private const string _DeadlockDetected = "40P01";
        private const string _ForeignKeyViolation = "23503";
        private const string _LockNotAvailable = "55P03";
        private static readonly PepperXSerializer _Serializer = new PepperXSerializer();
        private readonly NpgsqlDataSource _DataSource;
        private readonly PostgresqlStructuredValueMethods _Structured;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="dataSource">Data source.</param>
        /// <param name="structured">Structured value methods (whole-value reads for snapshot files).</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public PostgresqlSnapshotMethods(NpgsqlDataSource dataSource, PostgresqlStructuredValueMethods structured)
        {
            _DataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
            _Structured = structured ?? throw new ArgumentNullException(nameof(structured));
        }

        #endregion

        #region Public-Methods-Snapshots

        /// <inheritdoc />
        public async Task<bool> CreateAsync(Snapshot snapshot, CancellationToken token = default)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await Jobs.JobFence.CheckAsync(connection, tx, token).ConfigureAwait(false);
                await using (NpgsqlCommand cmd = new NpgsqlCommand(SnapshotQueries.Insert, connection, tx))
                {
                    cmd.Parameters.AddWithValue("id", snapshot.Id);
                    cmd.Parameters.AddWithValue("cid", snapshot.ContainerId);
                    cmd.Parameters.AddWithValue("cname", snapshot.ContainerName);
                    cmd.Parameters.AddWithValue("name", snapshot.Name);
                    cmd.Parameters.Add(Text("desc", snapshot.Description));
                    cmd.Parameters.AddWithValue("state", snapshot.State.ToString());
                    cmd.Parameters.AddWithValue("kind", snapshot.Kind.ToString());
                    cmd.Parameters.Add(Varchar("node", snapshot.NodeId));
                    cmd.Parameters.Add(Time("exp", snapshot.ExpiresUtc));
                    cmd.Parameters.Add(Varchar("sch", snapshot.ScheduleId));
                    cmd.Parameters.AddWithValue("cu", Converters.AsUtc(snapshot.CreatedUtc));
                    object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                    bool inserted = value != null && value != DBNull.Value;
                    await tx.CommitAsync(token).ConfigureAwait(false);
                    return inserted;
                }
            }
        }

        /// <inheritdoc />
        public Task<Snapshot?> ReadAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            return ReadOneAsync("SELECT " + SnapshotQueries.Columns + SnapshotQueries.ReadWhere, cmd => cmd.Parameters.AddWithValue("id", id), token);
        }

        /// <inheritdoc />
        public Task<Snapshot?> ReadByNameAsync(string containerId, string name, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (String.IsNullOrEmpty(name)) throw new ArgumentNullException(nameof(name));
            return ReadOneAsync("SELECT " + SnapshotQueries.Columns + SnapshotQueries.ReadByNameWhere, cmd =>
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.AddWithValue("name", name);
            }, token);
        }

        /// <inheritdoc />
        public Task<Snapshot?> ReadByContainerNameAsync(string containerName, string nameOrId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerName)) throw new ArgumentNullException(nameof(containerName));
            if (String.IsNullOrEmpty(nameOrId)) throw new ArgumentNullException(nameof(nameOrId));
            return ReadOneAsync("SELECT " + SnapshotQueries.Columns + SnapshotQueries.ReadByContainerNameWhere, cmd =>
            {
                cmd.Parameters.AddWithValue("cname", containerName);
                cmd.Parameters.AddWithValue("name", nameOrId);
            }, token);
        }

        /// <inheritdoc />
        public Task<long> CountByContainerNameAsync(string containerName, string name, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerName)) throw new ArgumentNullException(nameof(containerName));
            if (String.IsNullOrEmpty(name)) throw new ArgumentNullException(nameof(name));
            return ScalarLongAsync(SnapshotQueries.CountByContainerName, cmd =>
            {
                cmd.Parameters.AddWithValue("cname", containerName);
                cmd.Parameters.AddWithValue("name", name);
            }, token);
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<Snapshot>> EnumerateAsync(string? containerId, string? containerName, IReadOnlyCollection<string>? containerNames, SnapshotKindEnum? kind, int maxResults, string? continuationToken, int skip, CancellationToken token = default)
        {
            maxResults = Math.Clamp(maxResults, 1, 1000);
            skip = Math.Max(0, skip);
            string? after = String.IsNullOrEmpty(continuationToken) ? null : continuationToken;
            string[]? names = containerNames != null && containerNames.Count > 0 ? new List<string>(containerNames).ToArray() : null;

            void AddFilter(NpgsqlCommand cmd)
            {
                cmd.Parameters.Add(Varchar("cid", String.IsNullOrEmpty(containerId) ? null : containerId));
                cmd.Parameters.Add(Varchar("cname", String.IsNullOrEmpty(containerName) ? null : containerName));
                cmd.Parameters.Add(new NpgsqlParameter("cnames", NpgsqlDbType.Array | NpgsqlDbType.Varchar) { Value = (object?)names ?? DBNull.Value });
                cmd.Parameters.Add(Varchar("kind", kind?.ToString()));
            }

            long total = await ScalarLongAsync(SnapshotQueries.Count, AddFilter, token).ConfigureAwait(false);
            long available = await ScalarLongAsync(SnapshotQueries.CountAfter, cmd => { AddFilter(cmd); cmd.Parameters.Add(Varchar("after", after)); }, token).ConfigureAwait(false);

            List<Snapshot> page = new List<Snapshot>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + SnapshotQueries.Columns + SnapshotQueries.PageWhere))
            {
                AddFilter(cmd);
                cmd.Parameters.Add(Varchar("after", after));
                cmd.Parameters.AddWithValue("skip", skip);
                cmd.Parameters.AddWithValue("limit", maxResults);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) page.Add(ReadSnapshot(reader));
                }
            }

            EnumerationResult<Snapshot> result = new EnumerationResult<Snapshot> { MaxResults = maxResults, TotalRecords = total, Objects = page };
            long remaining = available - skip - page.Count;
            result.RecordsRemaining = remaining > 0 ? remaining : 0;
            result.EndOfResults = remaining <= 0;
            if (!result.EndOfResults && page.Count > 0) result.ContinuationToken = page[page.Count - 1].Id;
            result.EndUtc = DateTime.UtcNow;
            return result;
        }

        /// <inheritdoc />
        public Task<long> CountLimitedAsync(string containerId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            return ScalarLongAsync(SnapshotQueries.CountLimited, cmd => cmd.Parameters.AddWithValue("cid", containerId), token);
        }

        /// <inheritdoc />
        public async Task<SnapshotCaptureResult> CaptureAsync(Snapshot snapshot, IBackupCaptureSink sink, int maxStallMs, int attempts, int pageSize, CancellationToken token = default)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            if (sink == null) throw new ArgumentNullException(nameof(sink));
            attempts = Math.Max(1, attempts);
            pageSize = Math.Clamp(pageSize, 1, 10000);
            maxStallMs = Math.Max(1, maxStallMs);

            List<Extent> carried = new List<Extent>();
            for (int attempt = 1; ; attempt++)
            {
                SnapshotCaptureResult result = new SnapshotCaptureResult { Attempts = attempt };
                List<DeferredEntry> deferred = new List<DeferredEntry>();
                try
                {
                    if (attempt > 1) await DropEntriesAsync(snapshot.Id, carried, token).ConfigureAwait(false);
                    await CaptureOnceAsync(snapshot, sink, maxStallMs, pageSize, result, deferred, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (attempt < attempts && IsRetryable(ex))
                {
                    // A fence not taken in time, or a conflict with a concurrent change: start over. Snapshot files written so far are
                    // settled without a reference (they may still become a value's current snapshot).
                    foreach (DeferredEntry entry in deferred)
                    {
                        SnapshotRecordResult settled = await PostgresqlBackupMethods.RecordSnapshotCoreAsync(_DataSource, entry.Capture.LiveExtentId, entry.Capture.Version, entry.Capture.SnapshotExtentId, entry.Capture.Written!, null, token).ConfigureAwait(false);
                        carried.AddRange(settled.Released);
                    }
                    await sink.OnRestartAsync(token).ConfigureAwait(false);
                    await Task.Delay(Math.Min(1000, 20 * attempt * attempt), token).ConfigureAwait(false);
                    continue;
                }
                catch (Exception)
                {
                    foreach (DeferredEntry entry in deferred)
                    {
                        try
                        {
                            await PostgresqlBackupMethods.RecordSnapshotCoreAsync(_DataSource, entry.Capture.LiveExtentId, entry.Capture.Version, entry.Capture.SnapshotExtentId, entry.Capture.Written!, null, CancellationToken.None).ConfigureAwait(false);
                        }
                        catch (Exception)
                        {
                            // The janitor reclaims the intent row and its file.
                        }
                    }
                    throw;
                }

                // After the point-in-time read: enter each snapshot file written for the capture, with the value's version made current
                // when it still is, otherwise kept as Retained for this snapshot alone.
                foreach (DeferredEntry entry in deferred)
                {
                    string sid = snapshot.Id;
                    BackupObjectRecord record = entry.Record;
                    SnapshotRecordResult recorded = await PostgresqlBackupMethods.RecordSnapshotCoreAsync(_DataSource, entry.Capture.LiveExtentId, entry.Capture.Version, entry.Capture.SnapshotExtentId, entry.Capture.Written!,
                        (c, t, ct) => InsertEntriesAsync(c, t, sid, new List<BackupObjectRecord> { record }, ct), token).ConfigureAwait(false);
                    result.Released.AddRange(recorded.Released);
                    result.SnapshotsWritten++;
                }
                result.Released.AddRange(carried);
                return result;
            }
        }

        /// <inheritdoc />
        public async Task<Snapshot?> CompleteAsync(Snapshot snapshot, string? manifestLocation, CancellationToken token = default)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await Jobs.JobFence.CheckAsync(connection, tx, token).ConfigureAwait(false);
                Snapshot? completed = null;
                await using (NpgsqlCommand cmd = new NpgsqlCommand(SnapshotQueries.Complete, connection, tx))
                {
                    cmd.Parameters.AddWithValue("id", snapshot.Id);
                    cmd.Parameters.Add(Time("asof", snapshot.AsOfUtc));
                    cmd.Parameters.AddWithValue("oc", snapshot.ObjectCount);
                    cmd.Parameters.AddWithValue("vc", snapshot.VersionCount);
                    cmd.Parameters.AddWithValue("tb", snapshot.TotalBytes);
                    cmd.Parameters.AddWithValue("stall", snapshot.CaptureStallMs);
                    cmd.Parameters.Add(Text("loc", manifestLocation));
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        if (await reader.ReadAsync(token).ConfigureAwait(false)) completed = ReadSnapshot(reader);
                    }
                }
                await tx.CommitAsync(token).ConfigureAwait(false);
                return completed;
            }
        }

        /// <inheritdoc />
        public async Task WriteSearchCatalogAsync(string id, string? catalogJson, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(SnapshotQueries.WriteSearchCatalog))
            {
                cmd.Parameters.AddWithValue("id", id);
                cmd.Parameters.Add(Text("cat", catalogJson));
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<string?> ReadSearchCatalogAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(SnapshotQueries.ReadSearchCatalog))
            {
                cmd.Parameters.AddWithValue("id", id);
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return value is string text ? text : null;
            }
        }

        /// <inheritdoc />
        public async Task<IAsyncDisposable> HoldAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false);
            SnapshotHold hold = new SnapshotHold(connection, id);
            try
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand(SnapshotQueries.HoldAcquire, connection))
                {
                    cmd.Parameters.AddWithValue("id", id);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
                return hold;
            }
            catch (Exception)
            {
                await hold.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<Extent>> FailAsync(string id, string error, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            List<Extent> released = new List<Extent>();
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await Jobs.JobFence.CheckAsync(connection, tx, token).ConfigureAwait(false);
                // The row first: a capture that completed meanwhile is Ready, and keeps its entries.
                await using (NpgsqlCommand cmd = new NpgsqlCommand(SnapshotQueries.Fail, connection, tx))
                {
                    cmd.Parameters.AddWithValue("id", id);
                    cmd.Parameters.AddWithValue("err", error ?? String.Empty);
                    if (await cmd.ExecuteScalarAsync(token).ConfigureAwait(false) == null) return released;
                }
                List<string> ids = await DeleteEntriesAsync(connection, tx, id, token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                await ReleaseAsync(ids, released, token).ConfigureAwait(false);
            }
            return released;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<Extent>?> DeleteAsync(string id, CancellationToken token = default)
        {
            return (await DeleteCoreAsync(id, null, token).ConfigureAwait(false))?.Released;
        }

        /// <inheritdoc />
        public Task<ReleasedDelete?> DeleteAsync(string id, JobCreate job, CancellationToken token = default)
        {
            if (job == null) throw new ArgumentNullException(nameof(job));
            return DeleteCoreAsync(id, job, token);
        }

        private async Task<ReleasedDelete?> DeleteCoreAsync(string id, JobCreate? job, CancellationToken token)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            List<Extent> released = new List<Extent>();
            List<string> ids;
            JobCreateResult? created = null;
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await Jobs.JobFence.CheckAsync(connection, tx, token).ConfigureAwait(false);
                await using (NpgsqlCommand cmd = new NpgsqlCommand(SnapshotQueries.HoldNone, connection, tx))
                {
                    cmd.Parameters.AddWithValue("id", id);
                    if (await cmd.ExecuteScalarAsync(token).ConfigureAwait(false) is not true) throw new SnapshotInUseException(id);
                }
                // The lock says who reads it now; the job says who will go on reading it after a controller died.
                await using (NpgsqlCommand cmd = new NpgsqlCommand(SnapshotQueries.ReadByJob, connection, tx))
                {
                    cmd.Parameters.AddWithValue("id", id);
                    cmd.Parameters.AddWithValue("self", Jobs.JobFence.Current?.JobId ?? String.Empty);
                    if (await cmd.ExecuteScalarAsync(token).ConfigureAwait(false) is true) throw new SnapshotInUseException(id);
                }
                ids = await DeleteEntriesAsync(connection, tx, id, token).ConfigureAwait(false);
                bool found;
                await using (NpgsqlCommand cmd = new NpgsqlCommand(SnapshotQueries.Delete, connection, tx))
                {
                    cmd.Parameters.AddWithValue("id", id);
                    object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                    found = value != null && value != DBNull.Value;
                }
                if (!found)
                {
                    await tx.RollbackAsync(token).ConfigureAwait(false);
                    return null;
                }
                if (job != null) created = await PostgresqlJobMethods.CreateAsync(connection, tx, job, token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
            }

            // After the commit, so that a capture that ends meanwhile cannot see the references as still held.
            await ReleaseAsync(ids, released, token).ConfigureAwait(false);
            return new ReleasedDelete(released, created);
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<BackupObjectRecord>> EnumerateEntriesAsync(string snapshotId, string? prefix, bool includeVersions, int maxResults, string? continuationToken, int skip, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(snapshotId)) throw new ArgumentNullException(nameof(snapshotId));
            maxResults = Math.Clamp(maxResults, 1, 1000);
            skip = Math.Max(0, skip);
            (byte[] afterKey, long afterSeq) = DecodePosition(continuationToken);

            long total = await ScalarLongAsync(SnapshotQueries.EntryCount, cmd => AddEntryFilter(cmd, snapshotId, prefix, !includeVersions), token).ConfigureAwait(false);
            long available = continuationToken == null ? total : await ScalarLongAsync(SnapshotQueries.EntryCountAfter, cmd =>
            {
                AddEntryFilter(cmd, snapshotId, prefix, !includeVersions);
                cmd.Parameters.Add(new NpgsqlParameter("k", NpgsqlDbType.Bytea) { Value = afterKey });
                cmd.Parameters.AddWithValue("seq", afterSeq);
            }, token).ConfigureAwait(false);

            List<BackupObjectRecord> page = new List<BackupObjectRecord>();
            byte[] lastKey = afterKey;
            long lastSeq = afterSeq;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(SnapshotQueries.EntryPage))
            {
                AddEntryFilter(cmd, snapshotId, prefix, !includeVersions);
                cmd.Parameters.Add(new NpgsqlParameter("k", NpgsqlDbType.Bytea) { Value = afterKey });
                cmd.Parameters.AddWithValue("seq", afterSeq);
                cmd.Parameters.AddWithValue("skip", skip);
                cmd.Parameters.AddWithValue("limit", maxResults);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        lastKey = reader.GetFieldValue<byte[]>(0);
                        lastSeq = reader.GetInt64(1);
                        page.Add(ParseRecord(reader.GetString(2)));
                    }
                }
            }

            EnumerationResult<BackupObjectRecord> result = new EnumerationResult<BackupObjectRecord> { MaxResults = maxResults, TotalRecords = total, Objects = page };
            long remaining = available - skip - page.Count;
            result.RecordsRemaining = remaining > 0 ? remaining : 0;
            result.EndOfResults = remaining <= 0;
            if (!result.EndOfResults && page.Count > 0) result.ContinuationToken = EncodePosition(lastKey, lastSeq);
            result.EndUtc = DateTime.UtcNow;
            return result;
        }

        /// <inheritdoc />
        public async Task<BackupObjectRecord?> ReadEntryAsync(string snapshotId, string key, string? versionId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(snapshotId)) throw new ArgumentNullException(nameof(snapshotId));
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (versionId == null)
            {
                await using (NpgsqlCommand cmd = _DataSource.CreateCommand(SnapshotQueries.EntryCurrent))
                {
                    cmd.Parameters.AddWithValue("sid", snapshotId);
                    cmd.Parameters.Add(PostgresqlKeys.Param("key", key));
                    object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                    return value is string json ? ParseRecord(json) : null;
                }
            }

            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(SnapshotQueries.EntryVersions))
            {
                cmd.Parameters.AddWithValue("sid", snapshotId);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", key));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        BackupObjectRecord record = ParseRecord(reader.GetString(0));
                        if (String.Equals(record.VersionId, versionId, StringComparison.Ordinal)) return record;
                    }
                }
            }
            return null;
        }

        /// <inheritdoc />
        public async Task<List<BackupObjectRecord>> ReadEntriesOfKeysAsync(string snapshotId, IReadOnlyCollection<string> keys, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(snapshotId)) throw new ArgumentNullException(nameof(snapshotId));
            if (keys == null) throw new ArgumentNullException(nameof(keys));
            List<BackupObjectRecord> records = new List<BackupObjectRecord>();
            if (keys.Count == 0) return records;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(SnapshotQueries.EntriesOfKeys))
            {
                cmd.Parameters.AddWithValue("sid", snapshotId);
                cmd.Parameters.Add(PostgresqlKeys.Array("keys", new List<string>(keys)));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) records.Add(ParseRecord(reader.GetString(0)));
                }
            }
            return records;
        }

        /// <inheritdoc />
        public async Task<List<BackupObjectRecord>> ReadEntriesBatchAsync(string snapshotId, string? prefix, string? afterKey, long afterSequence, int limit, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(snapshotId)) throw new ArgumentNullException(nameof(snapshotId));
            List<BackupObjectRecord> records = new List<BackupObjectRecord>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(SnapshotQueries.EntryBatch))
            {
                AddEntryFilter(cmd, snapshotId, prefix, false);
                // The first batch starts before every key: the empty key with a sequence below any.
                cmd.Parameters.Add(new NpgsqlParameter("k", NpgsqlDbType.Bytea) { Value = afterKey == null ? Array.Empty<byte>() : RedisKeyCodec.Encode(afterKey) });
                cmd.Parameters.AddWithValue("seq", afterKey == null ? long.MinValue : afterSequence);
                cmd.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 10000));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) records.Add(ParseRecord(reader.GetString(2)));
                }
            }
            return records;
        }

        /// <inheritdoc />
        public Task<long> CountEntriesAsync(string snapshotId, string? prefix, bool currentOnly, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(snapshotId)) throw new ArgumentNullException(nameof(snapshotId));
            return ScalarLongAsync(SnapshotQueries.EntryCountAll, cmd => AddEntryFilter(cmd, snapshotId, prefix, currentOnly), token);
        }

        /// <inheritdoc />
        public async Task<int> RegisterAsync(Snapshot snapshot, IReadOnlyList<Extent> extents, IReadOnlyList<BackupObjectRecord> entries, CancellationToken token = default)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            if (extents == null) throw new ArgumentNullException(nameof(extents));
            if (entries == null) throw new ArgumentNullException(nameof(entries));

            int inserted = 0;
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand(SnapshotQueries.InsertComplete, connection, tx))
                {
                    cmd.Parameters.AddWithValue("id", snapshot.Id);
                    cmd.Parameters.AddWithValue("cid", snapshot.ContainerId);
                    cmd.Parameters.AddWithValue("cname", snapshot.ContainerName);
                    cmd.Parameters.AddWithValue("name", snapshot.Name);
                    cmd.Parameters.Add(Text("desc", snapshot.Description));
                    cmd.Parameters.AddWithValue("state", SnapshotStateEnum.Ready.ToString());
                    cmd.Parameters.AddWithValue("kind", snapshot.Kind.ToString());
                    cmd.Parameters.Add(Varchar("node", snapshot.NodeId));
                    cmd.Parameters.Add(Time("asof", snapshot.AsOfUtc));
                    cmd.Parameters.Add(Time("done", snapshot.CompletedUtc));
                    cmd.Parameters.Add(Time("exp", snapshot.ExpiresUtc));
                    cmd.Parameters.AddWithValue("oc", snapshot.ObjectCount);
                    cmd.Parameters.AddWithValue("vc", snapshot.VersionCount);
                    cmd.Parameters.AddWithValue("tb", snapshot.TotalBytes);
                    cmd.Parameters.Add(Varchar("sch", snapshot.ScheduleId));
                    cmd.Parameters.AddWithValue("stall", snapshot.CaptureStallMs);
                    cmd.Parameters.AddWithValue("cu", Converters.AsUtc(snapshot.CreatedUtc));
                    object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                    if (value == null || value == DBNull.Value)
                    {
                        // Registered already (another node, or an earlier pass).
                        await tx.RollbackAsync(token).ConfigureAwait(false);
                        return 0;
                    }
                }

                inserted = await InsertRegisteredAsync(connection, tx, snapshot, extents, entries, token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
            }
            return inserted;
        }

        /// <inheritdoc />
        public async Task<bool> AddEntriesAsync(Snapshot snapshot, IReadOnlyList<Extent> extents, IReadOnlyList<BackupObjectRecord> entries, CancellationToken token = default)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            if (extents == null) throw new ArgumentNullException(nameof(extents));
            if (entries == null) throw new ArgumentNullException(nameof(entries));
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand(SnapshotQueries.LockRegistered, connection, tx))
                {
                    cmd.Parameters.AddWithValue("id", snapshot.Id);
                    if (await cmd.ExecuteScalarAsync(token).ConfigureAwait(false) == null) return false;
                }
                await InsertRegisteredAsync(connection, tx, snapshot, extents, entries, token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
            }
            return true;
        }

        /// <inheritdoc />
        public async Task AddContentAsync(IReadOnlyList<BackupObjectRecord> records, CancellationToken token = default)
        {
            if (records == null) throw new ArgumentNullException(nameof(records));
            // The names of a hard-linked file have a record each and one version row.
            Dictionary<string, List<BackupObjectRecord>> wanted = new Dictionary<string, List<BackupObjectRecord>>(StringComparer.Ordinal);
            foreach (BackupObjectRecord record in records)
            {
                if (record.IsDeleteMarker || String.IsNullOrEmpty(record.ExtentId)) continue;
                if (record.ContentForm != ContentFormEnum.Inline && record.ContentForm != ContentFormEnum.Pieces) continue;
                if (!wanted.TryGetValue(record.ExtentId, out List<BackupObjectRecord>? same)) wanted[record.ExtentId] = same = new List<BackupObjectRecord>();
                same.Add(record);
            }
            if (wanted.Count == 0) return;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(SnapshotQueries.ContentOfVersions))
            {
                cmd.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Varchar) { Value = new List<string>(wanted.Keys).ToArray() });
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        bool isInline = (ContentFormEnum)reader.GetInt16(1) == ContentFormEnum.Inline;
                        byte[] content = isInline && !reader.IsDBNull(2) ? (byte[])reader.GetValue(2) : Array.Empty<byte>();
                        // A list without pieces is a file that is one hole.
                        List<BackupPieceRecord> pieces = new List<BackupPieceRecord>();
                        foreach (BackupObjectRecord record in wanted[reader.GetString(0)])
                        {
                            if (isInline) record.InlineContent = content;
                            else record.Pieces = pieces;
                        }
                    }
                    await reader.NextResultAsync(token).ConfigureAwait(false);
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                        wanted[reader.GetString(7)][0].Pieces?.Add(BackupPieceRecord.From(ContentPieceQueries.Read(reader)));
                }
            }
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<string>> ListOldManifestsAsync(string? after, int limit, CancellationToken token = default)
        {
            return ListIdsAsync(SnapshotQueries.OldManifests, cmd =>
            {
                cmd.Parameters.Add(Varchar("after", after));
                cmd.Parameters.AddWithValue("limit", Math.Max(1, limit));
            }, token);
        }

        /// <inheritdoc />
        public async Task<bool> IsOldManifestCompleteAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(SnapshotQueries.OldManifestComplete))
            {
                cmd.Parameters.AddWithValue("id", id);
                return await cmd.ExecuteScalarAsync(token).ConfigureAwait(false) is true;
            }
        }

        /// <inheritdoc />
        public async Task MarkManifestAsync(string id, string? location, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(SnapshotQueries.MarkManifest))
            {
                cmd.Parameters.AddWithValue("id", id);
                cmd.Parameters.Add(Text("loc", location));
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<string>> ListExpiredAsync(CancellationToken token = default)
        {
            return ListIdsAsync(SnapshotQueries.Expired, null, token);
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<Snapshot>> ListByScheduleAsync(string scheduleId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(scheduleId)) throw new ArgumentNullException(nameof(scheduleId));
            List<Snapshot> list = new List<Snapshot>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + SnapshotQueries.Columns + SnapshotQueries.ByScheduleWhere))
            {
                cmd.Parameters.AddWithValue("sch", scheduleId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) list.Add(ReadSnapshot(reader));
                }
            }
            return list;
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<string>> ListStaleCapturingAsync(TimeSpan unchangedFor, CancellationToken token = default)
        {
            return ListIdsAsync(SnapshotQueries.StaleCapturing, cmd => cmd.Parameters.AddWithValue("age", unchangedFor < TimeSpan.Zero ? TimeSpan.Zero : unchangedFor), token);
        }

        /// <inheritdoc />
        public async Task TouchAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(SnapshotQueries.Touch))
            {
                cmd.Parameters.AddWithValue("id", id);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<int> ComputeExclusiveBytesAsync(TimeSpan olderThan, int limit, CancellationToken token = default)
        {
            IReadOnlyList<string> due = await ListIdsAsync(SnapshotQueries.ExclusiveDue, cmd =>
            {
                cmd.Parameters.AddWithValue("age", olderThan < TimeSpan.Zero ? TimeSpan.Zero : olderThan);
                cmd.Parameters.AddWithValue("limit", Math.Max(1, limit));
            }, token).ConfigureAwait(false);
            foreach (string id in due)
            {
                await using (NpgsqlCommand cmd = _DataSource.CreateCommand(SnapshotQueries.ComputeExclusive))
                {
                    cmd.Parameters.AddWithValue("id", id);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }
            return due.Count;
        }

        /// <inheritdoc />
        public async Task<SnapshotSummary> ReadSummaryAsync(CancellationToken token = default)
        {
            SnapshotSummary summary = new SnapshotSummary();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(SnapshotQueries.Summary))
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                if (await reader.ReadAsync(token).ConfigureAwait(false))
                {
                    summary.SnapshotCount = reader.GetInt64(0);
                    summary.ReadySnapshots = reader.GetInt64(1);
                    summary.ExclusiveBytes = Convert.ToInt64(reader.GetValue(2));
                    summary.ReferencedExtents = reader.GetInt64(3);
                    summary.ClonesCopying = reader.GetInt64(4);
                    summary.EnabledSchedules = reader.GetInt64(5);
                }
            }
            return summary;
        }

        /// <inheritdoc />
        public async Task<(long SnapshotOnlyBytes, long SharedBytes)> ReadContainerSpaceAsync(string containerId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(SnapshotQueries.ContainerSpace))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(token).ConfigureAwait(false)) return (Convert.ToInt64(reader.GetValue(0)), Convert.ToInt64(reader.GetValue(1)));
                }
            }
            return (0, 0);
        }

        #endregion

        #region Public-Methods-Schedules

        /// <inheritdoc />
        public async Task<bool> UpsertScheduleAsync(SnapshotSchedule schedule, CancellationToken token = default)
        {
            if (schedule == null) throw new ArgumentNullException(nameof(schedule));
            try
            {
                await using (NpgsqlCommand cmd = _DataSource.CreateCommand(SnapshotQueries.UpsertSchedule))
                {
                    cmd.Parameters.AddWithValue("id", schedule.Id);
                    cmd.Parameters.AddWithValue("cid", schedule.ContainerId);
                    cmd.Parameters.AddWithValue("cname", schedule.ContainerName);
                    cmd.Parameters.AddWithValue("name", schedule.Name);
                    cmd.Parameters.AddWithValue("cron", schedule.Cron);
                    cmd.Parameters.Add(Int("kl", schedule.KeepLast));
                    cmd.Parameters.Add(Int("kh", schedule.KeepHourly));
                    cmd.Parameters.Add(Int("kd", schedule.KeepDaily));
                    cmd.Parameters.Add(Int("kw", schedule.KeepWeekly));
                    cmd.Parameters.AddWithValue("en", schedule.Enabled);
                    cmd.Parameters.Add(Time("next", schedule.NextRunUtc));
                    cmd.Parameters.AddWithValue("cu", Converters.AsUtc(schedule.CreatedUtc));
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    return true;
                }
            }
            catch (PostgresException ex) when (ex.SqlState == "23505")
            {
                return false;
            }
        }

        /// <inheritdoc />
        public Task<SnapshotSchedule?> ReadScheduleAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            return ReadOneScheduleAsync("SELECT " + SnapshotQueries.ScheduleColumns + SnapshotQueries.ScheduleReadWhere, cmd => cmd.Parameters.AddWithValue("id", id), token);
        }

        /// <inheritdoc />
        public Task<SnapshotSchedule?> ReadScheduleByNameAsync(string containerId, string name, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (String.IsNullOrEmpty(name)) throw new ArgumentNullException(nameof(name));
            return ReadOneScheduleAsync("SELECT " + SnapshotQueries.ScheduleColumns + SnapshotQueries.ScheduleReadByNameWhere, cmd =>
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.AddWithValue("name", name);
            }, token);
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<SnapshotSchedule>> EnumerateSchedulesAsync(string containerId, int maxResults, string? continuationToken, int skip, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            maxResults = Math.Clamp(maxResults, 1, 1000);
            skip = Math.Max(0, skip);
            string? after = String.IsNullOrEmpty(continuationToken) ? null : continuationToken;
            long total = await ScalarLongAsync(SnapshotQueries.ScheduleCount, cmd => cmd.Parameters.AddWithValue("cid", containerId), token).ConfigureAwait(false);
            long available = await ScalarLongAsync(SnapshotQueries.ScheduleCountAfter, cmd => { cmd.Parameters.AddWithValue("cid", containerId); cmd.Parameters.Add(Varchar("after", after)); }, token).ConfigureAwait(false);
            List<SnapshotSchedule> page = new List<SnapshotSchedule>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + SnapshotQueries.ScheduleColumns + SnapshotQueries.SchedulePageWhere))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(Varchar("after", after));
                cmd.Parameters.AddWithValue("skip", skip);
                cmd.Parameters.AddWithValue("limit", maxResults);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) page.Add(ReadSchedule(reader));
                }
            }
            EnumerationResult<SnapshotSchedule> result = new EnumerationResult<SnapshotSchedule> { MaxResults = maxResults, TotalRecords = total, Objects = page };
            long remaining = available - skip - page.Count;
            result.RecordsRemaining = remaining > 0 ? remaining : 0;
            result.EndOfResults = remaining <= 0;
            if (!result.EndOfResults && page.Count > 0) result.ContinuationToken = page[page.Count - 1].Name;
            result.EndUtc = DateTime.UtcNow;
            return result;
        }

        /// <inheritdoc />
        public async Task<bool> DeleteScheduleAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(SnapshotQueries.DeleteSchedule))
            {
                cmd.Parameters.AddWithValue("id", id);
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return value != null && value != DBNull.Value;
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<SnapshotSchedule>> ListDueSchedulesAsync(DateTime nowUtc, CancellationToken token = default)
        {
            List<SnapshotSchedule> list = new List<SnapshotSchedule>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + SnapshotQueries.ScheduleColumns + SnapshotQueries.DueSchedulesWhere))
            {
                cmd.Parameters.AddWithValue("now", Converters.AsUtc(nowUtc));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) list.Add(ReadSchedule(reader));
                }
            }
            return list;
        }

        /// <inheritdoc />
        public async Task<ReleasedDelete?> ClaimScheduleRunAsync(string id, DateTime expectedNextRunUtc, DateTime? nextRunUtc, JobCreate job, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            ArgumentNullException.ThrowIfNull(job);
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand(SnapshotQueries.ClaimRun, connection, tx))
                {
                    cmd.Parameters.AddWithValue("id", id);
                    cmd.Parameters.AddWithValue("expected", Converters.AsUtc(expectedNextRunUtc));
                    cmd.Parameters.Add(Time("next", nextRunUtc));
                    object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                    if (value == null || value == DBNull.Value)
                    {
                        await tx.RollbackAsync(token).ConfigureAwait(false);
                        return null;
                    }
                }
                JobCreateResult created = await PostgresqlJobMethods.CreateAsync(connection, tx, job, token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return new ReleasedDelete(Array.Empty<Extent>(), created);
            }
        }

        /// <inheritdoc />
        public async Task RecordScheduleRunAsync(string id, string? snapshotId, string? error, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await Jobs.JobFence.CheckAsync(connection, tx, token).ConfigureAwait(false);
                await using (NpgsqlCommand cmd = new NpgsqlCommand(SnapshotQueries.RecordRun, connection, tx))
                {
                    cmd.Parameters.AddWithValue("id", id);
                    cmd.Parameters.Add(Varchar("sid", snapshotId));
                    cmd.Parameters.Add(Text("err", error));
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
                await tx.CommitAsync(token).ConfigureAwait(false);
            }
        }

        #endregion

        #region Public-Methods-Clones

        /// <inheritdoc />
        public async Task CreateCloneAsync(CloneRecord clone, CancellationToken token = default)
        {
            if (clone == null) throw new ArgumentNullException(nameof(clone));
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                await InsertCloneAsync(connection, null, clone, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<JobCreateResult?> CreateCloneAsync(CloneRecord clone, JobCreate job, CancellationToken token = default)
        {
            if (clone == null) throw new ArgumentNullException(nameof(clone));
            if (job == null) throw new ArgumentNullException(nameof(job));
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await InsertCloneAsync(connection, tx, clone, token).ConfigureAwait(false);
                JobCreateResult created = await PostgresqlJobMethods.CreateAsync(connection, tx, job, token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return created;
            }
        }

        private static async Task InsertCloneAsync(NpgsqlConnection connection, NpgsqlTransaction? tx, CloneRecord clone, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SnapshotQueries.InsertClone, connection, tx))
            {
                cmd.Parameters.AddWithValue("cid", clone.ContainerId);
                cmd.Parameters.AddWithValue("cname", clone.ContainerName);
                cmd.Parameters.AddWithValue("scid", clone.SourceContainerId);
                cmd.Parameters.AddWithValue("scname", clone.SourceContainerName);
                cmd.Parameters.AddWithValue("ssid", clone.SourceSnapshotId);
                cmd.Parameters.AddWithValue("ssname", clone.SourceSnapshotName);
                cmd.Parameters.AddWithValue("imp", clone.ImplicitSnapshot);
                cmd.Parameters.AddWithValue("keep", clone.KeepSnapshot);
                cmd.Parameters.AddWithValue("state", clone.State.ToString());
                cmd.Parameters.AddWithValue("total", clone.TotalObjects);
                cmd.Parameters.Add(Varchar("node", clone.NodeId));
                cmd.Parameters.AddWithValue("cu", Converters.AsUtc(clone.CreatedUtc));
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<CloneRecord?> ReadCloneAsync(string containerId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + SnapshotQueries.CloneColumns + SnapshotQueries.CloneReadWhere))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(token).ConfigureAwait(false)) return ReadClone(reader);
                }
            }
            return null;
        }

        /// <inheritdoc />
        public async Task UpdateCloneAsync(CloneRecord clone, CancellationToken token = default)
        {
            if (clone == null) throw new ArgumentNullException(nameof(clone));
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SnapshotQueries.UpdateClone, connection, tx))
            {
                await Jobs.JobFence.CheckAsync(connection, tx, token).ConfigureAwait(false);
                cmd.Parameters.AddWithValue("cid", clone.ContainerId);
                cmd.Parameters.AddWithValue("state", clone.State.ToString());
                cmd.Parameters.AddWithValue("total", clone.TotalObjects);
                cmd.Parameters.AddWithValue("copied", clone.CopiedObjects);
                cmd.Parameters.AddWithValue("bytes", clone.CopiedBytes);
                cmd.Parameters.AddWithValue("failed", clone.FailedObjects);
                cmd.Parameters.Add(Text("err", clone.Error));
                cmd.Parameters.Add(Time("done", clone.CompletedUtc));
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<CloneRecord>> ListClonesOfAsync(string sourceContainerId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(sourceContainerId)) throw new ArgumentNullException(nameof(sourceContainerId));
            List<CloneRecord> list = new List<CloneRecord>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + SnapshotQueries.CloneColumns + SnapshotQueries.ClonesOfWhere))
            {
                cmd.Parameters.AddWithValue("scid", sourceContainerId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) list.Add(ReadClone(reader));
                }
            }
            return list;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<CloneRecord>> ListStaleClonesAsync(TimeSpan unchangedFor, CancellationToken token = default)
        {
            List<CloneRecord> list = new List<CloneRecord>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + SnapshotQueries.CloneColumns + SnapshotQueries.StaleClonesWhere))
            {
                cmd.Parameters.AddWithValue("age", unchangedFor < TimeSpan.Zero ? TimeSpan.Zero : unchangedFor);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) list.Add(ReadClone(reader));
                }
            }
            return list;
        }

        /// <inheritdoc />
        public async Task ForgetContainerAsync(string containerId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(SnapshotQueries.ForgetContainer))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        #endregion

        #region Private-Classes

        /// <summary>
        /// A session-level shared lock on a snapshot, on a connection of its own; PostgreSQL drops it if the node stops.
        /// </summary>
        private sealed class SnapshotHold : IAsyncDisposable
        {
            private readonly NpgsqlConnection _Connection;
            private readonly string _Id;

            internal SnapshotHold(NpgsqlConnection connection, string id)
            {
                _Connection = connection;
                _Id = id;
            }

            public async ValueTask DisposeAsync()
            {
                try
                {
                    await using (NpgsqlCommand cmd = new NpgsqlCommand(SnapshotQueries.HoldRelease, _Connection))
                    {
                        cmd.Parameters.AddWithValue("id", _Id);
                        await cmd.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                }
                catch (Exception)
                {
                    // Never return a pooled connection that may still hold the lock.
                    NpgsqlConnection.ClearPool(_Connection);
                }
                await _Connection.DisposeAsync().ConfigureAwait(false);
            }
        }

        #endregion

        #region Private-Methods-Capture

        private async Task CaptureOnceAsync(Snapshot snapshot, IBackupCaptureSink sink, int maxStallMs, int pageSize, SnapshotCaptureResult result, List<DeferredEntry> deferred, CancellationToken token)
        {
            // Entries are written on a connection of their own. In the REPEATABLE READ transaction that reads the container, the
            // foreign key check of an entry whose object was overwritten since the instant is a serialization failure (40001),
            // so a large container under steady writes could never be captured. While the snapshot is Capturing no extent of the
            // container is reclaimed (ExtentReferenceQueries.Referenced), so every row the snapshot sees can still be entered.
            await using (NpgsqlConnection entering = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                NpgsqlTransaction? tx = null;
                try
                {
                    FencedSnapshot fixedAt = await BeginFencedAsync(connection, snapshot.ContainerId, snapshot.ContainerName, maxStallMs, token).ConfigureAwait(false);
                    tx = fixedAt.Transaction;
                    result.AsOfUtc = fixedAt.AsOfUtc;
                    result.StallMs = fixedAt.StallMs;

                    long planned = await ScalarLongAsync(connection, tx, SnapshotQueries.CaptureCount, cmd => cmd.Parameters.AddWithValue("cid", snapshot.ContainerId), token).ConfigureAwait(false);
                    long processed = 0;
                    await sink.OnProgressAsync(planned, 0, token).ConfigureAwait(false);

                    byte[] afterKey = Array.Empty<byte>();
                    long afterSeq = long.MaxValue;
                    // F25: while a rename job of the container is open, a stored key under an old prefix is entered under the name it
                    // has in this snapshot's entry tree; the capture still pages on the stored key.
                    bool moving = await ScalarLongAsync(connection, tx, "SELECT pepperx_renaming(@cid)::int;", cmd => cmd.Parameters.AddWithValue("cid", snapshot.ContainerId), token).ConfigureAwait(false) > 0;
                    string captureColumns = moving
                        ? PostgresqlBackupMethods.PrefixedColumns().Replace("e.object_key,", "pepperx_key_now(e.container_id, e.object_id, e.object_key) AS object_key,", StringComparison.Ordinal)
                        : PostgresqlBackupMethods.PrefixedColumns();
                    while (true)
                    {
                        List<CaptureRow> page = new List<CaptureRow>();
                        await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT " + captureColumns + ", e.object_key AS stored_key" + SnapshotQueries.CapturePageWhere, connection, tx))
                        {
                            cmd.Parameters.AddWithValue("cid", snapshot.ContainerId);
                            cmd.Parameters.Add(new NpgsqlParameter("k", NpgsqlDbType.Bytea) { Value = afterKey });
                            cmd.Parameters.AddWithValue("seq", afterSeq);
                            cmd.Parameters.AddWithValue("limit", pageSize);
                            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                            {
                                while (await reader.ReadAsync(token).ConfigureAwait(false)) page.Add(CaptureRow.Read(reader));
                            }
                        }
                        if (page.Count == 0) break;

                        List<Extent> rows = new List<Extent>(page.Count);
                        foreach (CaptureRow r in page) rows.Add(r.Row);
                        await PostgresqlBackupMethods.HydrateAsync(connection, tx, rows, token).ConfigureAwait(false);

                        // FP4.9: a file with several names (hard links) is entered under each of them, as the live container lists it.
                        Dictionary<long, List<string>> links = await LinkedNamesAsync(connection, tx, snapshot.ContainerId, rows, token).ConfigureAwait(false);
                        List<BackupObjectRecord> entries = new List<BackupObjectRecord>(page.Count);
                        foreach (CaptureRow r in page)
                        {
                            Extent row = r.Row;
                            BackupObjectRecord record = BackupObjectRecord.FromExtent(row, snapshot.ContainerName);
                            if (row.IsDeleteMarker || row.State == ExtentStateEnum.DeleteMarker)
                            {
                                record.ExtentId = String.Empty;
                                record.FileExtentId = String.Empty;
                                entries.Add(record);
                            }
                            else if (row.ValueType == ValueTypeEnum.String)
                            {
                                if (row.State == ExtentStateEnum.Active && links.TryGetValue(row.ObjectId, out List<string>? names))
                                {
                                    entries.AddRange(BackupObjectRecord.ForNames(record, names));
                                    result.ObjectCount += names.Count - 1;
                                }
                                else
                                {
                                    entries.Add(record);
                                }
                            }
                            else
                            {
                                record.LiveExtentId = row.Id;
                                if (r.SnapshotId != null && r.SnapshotVersion == row.Version)
                                {
                                    // The value's current snapshot file holds this version.
                                    record.ExtentId = r.SnapshotId;
                                    record.FileExtentId = r.SnapshotId;
                                    record.StorageLocation = r.SnapshotLocation ?? String.Empty;
                                    record.FileBytes = r.SnapshotSize;
                                    record.Sha256 = r.SnapshotSha ?? String.Empty;
                                    entries.Add(record);
                                }
                                else
                                {
                                    ValueEnvelope? value = await _Structured.ReadValueAsync(connection, tx, row, token).ConfigureAwait(false);
                                    if (value == null)
                                    {
                                        result.Warnings.Add("Key '" + RedisKeyCodec.Display(row.Key) + "' is a " + row.ValueType + " that cannot be read for a snapshot; it is not in it.");
                                        processed++;
                                        continue;
                                    }
                                    value.Count = value.PresentCount();
                                    BackupSnapshotCapture capture = await sink.WriteSnapshotAsync(row, value, token).ConfigureAwait(false);
                                    capture.Version = row.Version;
                                    capture.LiveExtentId = row.Id;
                                    record.ExtentId = capture.SnapshotExtentId;
                                    record.FileExtentId = capture.SnapshotExtentId;
                                    record.StorageLocation = capture.Written!.Location;
                                    record.StorageDriver = row.StorageDriver;
                                    record.FileBytes = capture.Written.SizeBytes;
                                    record.Sha256 = capture.Written.Sha256;
                                    deferred.Add(new DeferredEntry(capture, record));
                                }
                            }

                            if (record.State == ExtentStateEnum.Active)
                            {
                                result.ObjectCount++;
                                result.TotalBytes += row.SizeBytes;
                            }
                            else
                            {
                                result.VersionCount++;
                            }
                        }

                        // Entries whose payload existed at the snapshot's instant are entered now.
                        await using (NpgsqlTransaction enter = await entering.BeginTransactionAsync(token).ConfigureAwait(false))
                        {
                            await InsertEntriesAsync(entering, enter, snapshot.Id, entries, token).ConfigureAwait(false);
                            await enter.CommitAsync(token).ConfigureAwait(false);
                        }
                        processed += page.Count;
                        await sink.OnProgressAsync(planned, processed, token).ConfigureAwait(false);

                        CaptureRow last = page[page.Count - 1];
                        afterKey = last.StoredKey;
                        afterSeq = last.Row.VersionSequence;
                        if (page.Count < pageSize) break;
                    }

                    // FP25: the folders as they are at the same instant, for file clients that browse the snapshot.
                    await CaptureFoldersAsync(connection, tx, entering, snapshot, token).ConfigureAwait(false);
                    await tx.CommitAsync(token).ConfigureAwait(false);
                }
                finally
                {
                    if (tx != null) await tx.DisposeAsync().ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// Fence a container's writers for at most <paramref name="maxStallMs"/>, begin a <c>REPEATABLE READ</c> transaction, fix
        /// its snapshot, and release the fence, so the transaction sees the container at one instant between writes
        /// (archive/SNAPSHOTS_AND_CLONES_PLAN.md S2). With a null <paramref name="containerId"/> no fence is taken (a node-wide read).
        /// The fence is never left held: a failure before the snapshot is fixed releases it.
        /// </summary>
        /// <param name="connection">An open connection with no transaction.</param>
        /// <param name="containerId">Container to fence, or null.</param>
        /// <param name="containerName">Its name, for messages.</param>
        /// <param name="maxStallMs">Longest writers may wait.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The transaction, its instant, and how long writers were held.</returns>
        /// <exception cref="CaptureFenceTimeoutException">Writers did not finish in time.</exception>
        internal static async Task<FencedSnapshot> BeginFencedAsync(NpgsqlConnection connection, string? containerId, string? containerName, int maxStallMs, CancellationToken token)
        {
            long started = Stopwatch.GetTimestamp();
            bool fenced = false;
            NpgsqlTransaction? tx = null;
            try
            {
                if (containerId != null)
                {
                    // Writers to the container take the fence shared with their key lock, so taking it exclusively waits for the
                    // writes in flight and holds back new ones. It is held only until the snapshot below is fixed.
                    await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT set_config('lock_timeout', @t, false);", connection))
                    {
                        cmd.Parameters.AddWithValue("t", Math.Max(1, maxStallMs).ToString(System.Globalization.CultureInfo.InvariantCulture) + "ms");
                        await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }
                    try
                    {
                        await using (NpgsqlCommand cmd = new NpgsqlCommand(SnapshotQueries.FenceAcquire, connection))
                        {
                            cmd.Parameters.AddWithValue("cid", containerId);
                            await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                        }
                        fenced = true;
                    }
                    catch (PostgresException ex) when (ex.SqlState == _LockNotAvailable)
                    {
                        PepperX.Core.Telemetry.SnapshotTelemetry.FenceTimedOut();
                        throw new CaptureFenceTimeoutException("Writers to container '" + (containerName ?? containerId) + "' did not finish within " + maxStallMs + " ms (Snapshots.MaxCaptureStallMs).");
                    }
                    finally
                    {
                        await using (NpgsqlCommand cmd = new NpgsqlCommand("RESET lock_timeout;", connection))
                        {
                            await cmd.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
                        }
                    }
                }

                tx = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, token).ConfigureAwait(false);
                DateTime asOf = DateTime.UtcNow;
                await using (NpgsqlCommand cmd = new NpgsqlCommand(containerId != null ? SnapshotQueries.FixAndRelease : "SELECT now();", connection, tx))
                {
                    if (containerId != null) cmd.Parameters.AddWithValue("cid", containerId);
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        if (await reader.ReadAsync(token).ConfigureAwait(false)) asOf = DateTime.SpecifyKind(reader.GetDateTime(0), DateTimeKind.Utc);
                    }
                }
                fenced = false;
                return new FencedSnapshot(tx, asOf, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
            catch (Exception)
            {
                if (tx != null) await tx.DisposeAsync().ConfigureAwait(false);
                if (fenced)
                {
                    // Never return a pooled connection that still holds the fence.
                    try
                    {
                        await using (NpgsqlCommand cmd = new NpgsqlCommand(SnapshotQueries.FenceRelease, connection))
                        {
                            cmd.Parameters.AddWithValue("cid", containerId!);
                            await cmd.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
                        }
                    }
                    catch (Exception)
                    {
                        NpgsqlConnection.ClearPool(connection);
                    }
                }
                throw;
            }
        }

        internal static bool IsRetryable(Exception ex)
        {
            if (ex is CaptureFenceTimeoutException) return true;
            return ex is PostgresException pg && (pg.SqlState == _SerializationFailure || pg.SqlState == _DeadlockDetected || pg.SqlState == _ForeignKeyViolation);
        }

        private async Task DropEntriesAsync(string snapshotId, List<Extent> released, CancellationToken token)
        {
            List<string> ids;
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                ids = await DeleteEntriesAsync(connection, tx, snapshotId, token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
            }
            await ReleaseAsync(ids, released, token).ConfigureAwait(false);
        }

        // The names of a page's files that have more than one, read in the capture's own transaction.
        private static async Task<Dictionary<long, List<string>>> LinkedNamesAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string containerId, List<Extent> rows, CancellationToken token)
        {
            Dictionary<long, List<string>> names = new Dictionary<long, List<string>>();
            List<long> ids = new List<long>();
            foreach (Extent row in rows)
            {
                if (row.State == ExtentStateEnum.Active && row.ObjectId > 0 && row.Posix != null && row.Posix.LinkCount > 1) ids.Add(row.ObjectId);
            }
            if (ids.Count == 0) return names;
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "SELECT p.oid, p.k FROM (SELECT e.object_id AS oid, pepperx_entry_path(e.entry_id) AS k FROM entries e WHERE e.container_id = @cid AND e.object_id = ANY(@oids) AND NOT e.is_marker) p " +
                "WHERE p.k IS NOT NULL ORDER BY p.oid, p.k;", connection, tx))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(new NpgsqlParameter("oids", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = ids.ToArray() });
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        long id = reader.GetInt64(0);
                        if (!names.TryGetValue(id, out List<string>? list)) names[id] = list = new List<string>();
                        list.Add(PostgresqlKeys.Read(reader, 1));
                    }
                }
            }
            List<long> single = new List<long>();
            foreach (KeyValuePair<long, List<string>> pair in names)
            {
                if (pair.Value.Count < 2) single.Add(pair.Key);
            }
            foreach (long id in single) names.Remove(id);
            return names;
        }

        private static async Task<int> InsertRegisteredAsync(NpgsqlConnection connection, NpgsqlTransaction tx, Snapshot snapshot, IReadOnlyList<Extent> extents, IReadOnlyList<BackupObjectRecord> entries, CancellationToken token)
        {
            int inserted = 0;
            foreach (Extent extent in extents)
            {
                bool exists;
                await using (NpgsqlCommand cmd = new NpgsqlCommand(BackupQueries.ExtentExists, connection, tx))
                {
                    cmd.Parameters.AddWithValue("eid", extent.Id);
                    object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                    exists = value != null && value != DBNull.Value;
                }
                if (exists) continue;
                await PostgresqlExtentMethods.InsertExtentAsync(connection, tx, extent, token).ConfigureAwait(false);
                inserted++;
            }

            for (int i = 0; i < entries.Count; i += 500)
            {
                List<BackupObjectRecord> batch = new List<BackupObjectRecord>();
                for (int j = i; j < Math.Min(entries.Count, i + 500); j++) batch.Add(entries[j]);
                await InsertEntriesAsync(connection, tx, snapshot.Id, batch, token).ConfigureAwait(false);
            }
            await RegisterFoldersAsync(connection, tx, snapshot, entries, token).ConfigureAwait(false);
            long highest = 0;
            foreach (BackupObjectRecord entry in entries) highest = Math.Max(highest, entry.ObjectId);
            if (highest > 0)
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand(SnapshotQueries.AdvanceObjectIds, connection, tx))
                {
                    cmd.Parameters.AddWithValue("n", highest);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }
            return inserted;
        }

        internal static async Task InsertEntriesAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string snapshotId, List<BackupObjectRecord> records, CancellationToken token)
        {
            if (records.Count == 0) return;
            int n = records.Count;
            byte[][] keys = new byte[n][];
            long[] seqs = new long[n];
            string[] states = new string[n];
            short[] vts = new short[n];
            string[] xids = new string[n];
            long[] sizes = new long[n];
            DateTime?[] exps = new DateTime?[n];
            string[] recs = new string[n];
            for (int i = 0; i < n; i++)
            {
                BackupObjectRecord r = records[i];
                keys[i] = RedisKeyCodec.Encode(r.Key);
                seqs[i] = r.VersionSequence;
                states[i] = (r.IsDeleteMarker ? ExtentStateEnum.DeleteMarker : r.State).ToString();
                vts[i] = (short)r.ValueType;
                xids[i] = r.IsDeleteMarker ? String.Empty : (r.ExtentId ?? String.Empty);
                sizes[i] = r.SizeBytes;
                exps[i] = r.ExpiresUtc.HasValue ? Converters.AsUtc(r.ExpiresUtc.Value) : (DateTime?)null;
                recs[i] = _Serializer.SerializeJson(r) ?? "{}";
            }

            await using (NpgsqlCommand cmd = new NpgsqlCommand(SnapshotQueries.InsertEntries, connection, tx))
            {
                cmd.Parameters.AddWithValue("sid", snapshotId);
                cmd.Parameters.Add(new NpgsqlParameter("keys", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = keys });
                cmd.Parameters.Add(new NpgsqlParameter("seqs", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = seqs });
                cmd.Parameters.Add(new NpgsqlParameter("states", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = states });
                cmd.Parameters.Add(new NpgsqlParameter("vts", NpgsqlDbType.Array | NpgsqlDbType.Smallint) { Value = vts });
                cmd.Parameters.Add(new NpgsqlParameter("xids", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = xids });
                cmd.Parameters.Add(new NpgsqlParameter("sizes", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = sizes });
                cmd.Parameters.Add(new NpgsqlParameter("exps", NpgsqlDbType.Array | NpgsqlDbType.TimestampTz) { Value = exps });
                cmd.Parameters.Add(new NpgsqlParameter("recs", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = recs });
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        private static async Task<List<string>> DeleteEntriesAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string snapshotId, CancellationToken token)
        {
            HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SnapshotTreeQueries.DeleteFolders, connection, tx))
            {
                cmd.Parameters.AddWithValue("id", snapshotId);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SnapshotQueries.DeleteEntries, connection, tx))
            {
                cmd.Parameters.AddWithValue("id", snapshotId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        if (!reader.IsDBNull(0)) ids.Add(reader.GetString(0));
                    }
                }
            }
            return new List<string>(ids);
        }

        private async Task ReleaseAsync(List<string> ids, List<Extent> released, CancellationToken token)
        {
            // Retained extents nothing references any longer become Deleting, in batches, for the reclaimer.
            for (int i = 0; i < ids.Count; i += 1000)
            {
                List<string> batch = ids.GetRange(i, Math.Min(1000, ids.Count - i));
                await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
                await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
                {
                    await PostgresqlBackupMethods.ReleaseRetainedAsync(connection, tx, batch, released, token).ConfigureAwait(false);
                    await tx.CommitAsync(token).ConfigureAwait(false);
                }
            }
        }

        #endregion

        #region Private-Methods-Helpers

        private static void AddEntryFilter(NpgsqlCommand cmd, string snapshotId, string? prefix, bool currentOnly)
        {
            cmd.Parameters.AddWithValue("sid", snapshotId);
            byte[]? lo = String.IsNullOrEmpty(prefix) ? null : PostgresqlKeys.PrefixLow(prefix);
            byte[]? hi = lo == null ? null : PostgresqlKeys.PrefixHigh(lo);
            cmd.Parameters.Add(PostgresqlKeys.Bytes("lo", lo));
            cmd.Parameters.Add(PostgresqlKeys.Bytes("hi", hi));
            cmd.Parameters.AddWithValue("cur", currentOnly);
        }

        private static string EncodePosition(byte[] key, long seq)
        {
            string text = Convert.ToHexString(key) + ":" + seq.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Convert.ToBase64String(Encoding.ASCII.GetBytes(text)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private static (byte[] Key, long Seq) DecodePosition(string? token)
        {
            if (String.IsNullOrEmpty(token)) return (Array.Empty<byte>(), long.MaxValue);
            try
            {
                string padded = token.Replace('-', '+').Replace('_', '/');
                while (padded.Length % 4 != 0) padded += "=";
                string text = Encoding.ASCII.GetString(Convert.FromBase64String(padded));
                int colon = text.LastIndexOf(':');
                byte[] key = Convert.FromHexString(text.Substring(0, colon));
                long seq = Int64.Parse(text.Substring(colon + 1), System.Globalization.CultureInfo.InvariantCulture);
                return (key, seq);
            }
            catch (Exception)
            {
                throw new ArgumentException("The continuation token is not one this listing returned.");
            }
        }

        private static BackupObjectRecord ParseRecord(string json)
        {
            BackupObjectRecord record = _Serializer.DeserializeJson<BackupObjectRecord>(json);
            record.CreatedUtc = ObjectExpiry.ToUtc(record.CreatedUtc);
            if (record.ExpiresUtc.HasValue) record.ExpiresUtc = ObjectExpiry.ToUtc(record.ExpiresUtc.Value);
            if (record.NoncurrentSinceUtc.HasValue) record.NoncurrentSinceUtc = ObjectExpiry.ToUtc(record.NoncurrentSinceUtc.Value);
            return record;
        }

        private async Task<Snapshot?> ReadOneAsync(string sql, Action<NpgsqlCommand> bind, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(sql))
            {
                bind(cmd);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(token).ConfigureAwait(false)) return ReadSnapshot(reader);
                }
            }
            return null;
        }

        private async Task<SnapshotSchedule?> ReadOneScheduleAsync(string sql, Action<NpgsqlCommand> bind, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(sql))
            {
                bind(cmd);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(token).ConfigureAwait(false)) return ReadSchedule(reader);
                }
            }
            return null;
        }

        private async Task<long> ScalarLongAsync(string sql, Action<NpgsqlCommand> bind, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(sql))
            {
                bind(cmd);
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return value == null || value == DBNull.Value ? 0 : Convert.ToInt64(value);
            }
        }

        private static async Task<long> ScalarLongAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string sql, Action<NpgsqlCommand> bind, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(sql, connection, tx))
            {
                bind(cmd);
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return value == null || value == DBNull.Value ? 0 : Convert.ToInt64(value);
            }
        }

        private async Task<IReadOnlyList<string>> ListIdsAsync(string sql, Action<NpgsqlCommand>? bind, CancellationToken token)
        {
            List<string> ids = new List<string>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(sql))
            {
                bind?.Invoke(cmd);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) ids.Add(reader.GetString(0));
                }
            }
            return ids;
        }

        private static NpgsqlParameter Varchar(string name, string? value)
        {
            return new NpgsqlParameter(name, NpgsqlDbType.Varchar) { Value = (object?)value ?? DBNull.Value };
        }

        private static NpgsqlParameter Text(string name, string? value)
        {
            return new NpgsqlParameter(name, NpgsqlDbType.Text) { Value = (object?)value ?? DBNull.Value };
        }

        private static NpgsqlParameter Time(string name, DateTime? value)
        {
            return new NpgsqlParameter(name, NpgsqlDbType.TimestampTz) { Value = value.HasValue ? Converters.AsUtc(value.Value) : DBNull.Value };
        }

        private static NpgsqlParameter Int(string name, int? value)
        {
            return new NpgsqlParameter(name, NpgsqlDbType.Integer) { Value = value.HasValue ? value.Value : DBNull.Value };
        }

        private static string? NullableString(NpgsqlDataReader reader, string column)
        {
            int ordinal = reader.GetOrdinal(column);
            return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
        }

        private static DateTime? NullableTime(NpgsqlDataReader reader, string column)
        {
            int ordinal = reader.GetOrdinal(column);
            return reader.IsDBNull(ordinal) ? (DateTime?)null : DateTime.SpecifyKind(reader.GetDateTime(ordinal), DateTimeKind.Utc);
        }

        private static int? NullableInt(NpgsqlDataReader reader, string column)
        {
            int ordinal = reader.GetOrdinal(column);
            return reader.IsDBNull(ordinal) ? (int?)null : reader.GetInt32(ordinal);
        }

        private static Snapshot ReadSnapshot(NpgsqlDataReader reader)
        {
            Snapshot snapshot = new Snapshot
            {
                Id = reader.GetString(reader.GetOrdinal("id")),
                ContainerId = reader.GetString(reader.GetOrdinal("container_id")),
                ContainerName = reader.GetString(reader.GetOrdinal("container_name")),
                Name = reader.GetString(reader.GetOrdinal("name")),
                Description = NullableString(reader, "description"),
                State = Enum.Parse<SnapshotStateEnum>(reader.GetString(reader.GetOrdinal("state"))),
                Kind = Enum.Parse<SnapshotKindEnum>(reader.GetString(reader.GetOrdinal("kind"))),
                NodeId = NullableString(reader, "node_id"),
                AsOfUtc = NullableTime(reader, "as_of_utc"),
                CompletedUtc = NullableTime(reader, "completed_utc"),
                ExpiresUtc = NullableTime(reader, "expires_utc"),
                ObjectCount = reader.GetInt64(reader.GetOrdinal("object_count")),
                VersionCount = reader.GetInt64(reader.GetOrdinal("version_count")),
                TotalBytes = reader.GetInt64(reader.GetOrdinal("total_bytes")),
                ExclusiveBytesUtc = NullableTime(reader, "exclusive_utc"),
                ScheduleId = NullableString(reader, "schedule_id"),
                CaptureStallMs = reader.GetDouble(reader.GetOrdinal("capture_stall_ms")),
                Error = NullableString(reader, "error"),
                CreatedUtc = DateTime.SpecifyKind(reader.GetDateTime(reader.GetOrdinal("created_utc")), DateTimeKind.Utc),
                LastUpdateUtc = DateTime.SpecifyKind(reader.GetDateTime(reader.GetOrdinal("last_update_utc")), DateTimeKind.Utc)
            };
            int exclusive = reader.GetOrdinal("exclusive_bytes");
            if (!reader.IsDBNull(exclusive)) snapshot.ExclusiveBytes = reader.GetInt64(exclusive);
            return snapshot;
        }

        private static SnapshotSchedule ReadSchedule(NpgsqlDataReader reader)
        {
            return new SnapshotSchedule
            {
                Id = reader.GetString(reader.GetOrdinal("id")),
                ContainerId = reader.GetString(reader.GetOrdinal("container_id")),
                ContainerName = reader.GetString(reader.GetOrdinal("container_name")),
                Name = reader.GetString(reader.GetOrdinal("name")),
                Cron = reader.GetString(reader.GetOrdinal("cron")),
                KeepLast = NullableInt(reader, "keep_last"),
                KeepHourly = NullableInt(reader, "keep_hourly"),
                KeepDaily = NullableInt(reader, "keep_daily"),
                KeepWeekly = NullableInt(reader, "keep_weekly"),
                Enabled = reader.GetBoolean(reader.GetOrdinal("enabled")),
                NextRunUtc = NullableTime(reader, "next_run_utc"),
                LastRunUtc = NullableTime(reader, "last_run_utc"),
                LastSnapshotId = NullableString(reader, "last_snapshot_id"),
                LastError = NullableString(reader, "last_error"),
                CreatedUtc = DateTime.SpecifyKind(reader.GetDateTime(reader.GetOrdinal("created_utc")), DateTimeKind.Utc),
                LastUpdateUtc = DateTime.SpecifyKind(reader.GetDateTime(reader.GetOrdinal("last_update_utc")), DateTimeKind.Utc)
            };
        }

        private static CloneRecord ReadClone(NpgsqlDataReader reader)
        {
            return new CloneRecord
            {
                ContainerId = reader.GetString(reader.GetOrdinal("container_id")),
                ContainerName = reader.GetString(reader.GetOrdinal("container_name")),
                SourceContainerId = reader.GetString(reader.GetOrdinal("source_container_id")),
                SourceContainerName = reader.GetString(reader.GetOrdinal("source_container_name")),
                SourceSnapshotId = reader.GetString(reader.GetOrdinal("source_snapshot_id")),
                SourceSnapshotName = reader.GetString(reader.GetOrdinal("source_snapshot_name")),
                ImplicitSnapshot = reader.GetBoolean(reader.GetOrdinal("implicit_snapshot")),
                KeepSnapshot = reader.GetBoolean(reader.GetOrdinal("keep_snapshot")),
                State = Enum.Parse<CloneStateEnum>(reader.GetString(reader.GetOrdinal("state"))),
                TotalObjects = reader.GetInt64(reader.GetOrdinal("total_objects")),
                CopiedObjects = reader.GetInt64(reader.GetOrdinal("copied_objects")),
                CopiedBytes = reader.GetInt64(reader.GetOrdinal("copied_bytes")),
                FailedObjects = reader.GetInt64(reader.GetOrdinal("failed_objects")),
                Error = NullableString(reader, "error"),
                NodeId = NullableString(reader, "node_id"),
                CreatedUtc = DateTime.SpecifyKind(reader.GetDateTime(reader.GetOrdinal("created_utc")), DateTimeKind.Utc),
                CompletedUtc = NullableTime(reader, "completed_utc"),
                LastUpdateUtc = DateTime.SpecifyKind(reader.GetDateTime(reader.GetOrdinal("last_update_utc")), DateTimeKind.Utc)
            };
        }

        #endregion

        #region Private-Classes

        private sealed class DeferredEntry
        {
            internal BackupSnapshotCapture Capture { get; }

            internal BackupObjectRecord Record { get; }

            internal DeferredEntry(BackupSnapshotCapture capture, BackupObjectRecord record)
            {
                Capture = capture;
                Record = record;
            }
        }

        private sealed class CaptureRow
        {
            internal Extent Row { get; private set; } = new Extent();

            internal string? SnapshotId { get; private set; } = null;

            internal long SnapshotVersion { get; private set; } = -1;

            internal long SnapshotSize { get; private set; } = 0;

            internal string? SnapshotSha { get; private set; } = null;

            internal string? SnapshotLocation { get; private set; } = null;

            internal byte[] StoredKey { get; private set; } = Array.Empty<byte>();

            internal static CaptureRow Read(NpgsqlDataReader reader)
            {
                CaptureRow row = new CaptureRow { Row = Converters.ReadExtent(reader) };
                row.StoredKey = reader.GetFieldValue<byte[]>(reader.GetOrdinal("stored_key"));
                int snapId = reader.GetOrdinal("snap_id");
                if (!reader.IsDBNull(snapId))
                {
                    row.SnapshotId = reader.GetString(snapId);
                    row.SnapshotVersion = reader.GetInt64(reader.GetOrdinal("snap_version"));
                    row.SnapshotSize = reader.GetInt64(reader.GetOrdinal("snap_size"));
                    row.SnapshotSha = reader.GetString(reader.GetOrdinal("snap_sha"));
                    row.SnapshotLocation = reader.GetString(reader.GetOrdinal("snap_location"));
                }
                return row;
            }
        }

        #endregion
    }

    /// <summary>
    /// A transaction whose snapshot a fenced capture fixed.
    /// </summary>
    internal sealed class FencedSnapshot
    {
        internal NpgsqlTransaction Transaction { get; }

        internal DateTime AsOfUtc { get; }

        internal double StallMs { get; }

        internal FencedSnapshot(NpgsqlTransaction transaction, DateTime asOfUtc, double stallMs)
        {
            Transaction = transaction;
            AsOfUtc = asOfUtc;
            StallMs = stallMs;
        }
    }

    /// <summary>
    /// A capture could not fence its container's writers within <c>Snapshots.MaxCaptureStallMs</c>.
    /// </summary>
    public sealed class CaptureFenceTimeoutException : Exception
    {
        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="message">Message.</param>
        public CaptureFenceTimeoutException(string message) : base(message)
        {
        }
    }
}
