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
    using PepperX.Core.Database.Postgresql.Queries;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Storage;

    /// <summary>
    /// PostgreSQL implementation of backups and extent references (D37). A file is destroyed only by
    /// <see cref="ReclaimAsync"/>, which holds the extent's row lock while it checks for references, deletes the
    /// files, and drops the row; a backup reference takes a key-share lock on the extent row (its foreign key),
    /// which conflicts with that lock, so no reference can appear while a file is being destroyed.
    /// </summary>
    public sealed class PostgresqlBackupMethods : IBackupMethods
    {
        #region Public-Members

        /// <summary>
        /// Rows read per page while a backup captures its objects. Default 500.
        /// </summary>
        public int PageSize
        {
            get
            {
                return _PageSize;
            }
            set
            {
                _PageSize = Math.Clamp(value, 1, 10000);
            }
        }

        /// <summary>
        /// Attempts at a backup's point-in-time read before it fails (a concurrent change can force a restart).
        /// Default 3.
        /// </summary>
        public int CaptureAttempts
        {
            get
            {
                return _CaptureAttempts;
            }
            set
            {
                _CaptureAttempts = Math.Clamp(value, 1, 20);
            }
        }

        /// <summary>
        /// Longest a container backup holds the container's writers while it fixes its point in time, in milliseconds
        /// (the host sets it from <c>Snapshots.MaxCaptureStallMs</c>). Default 200.
        /// </summary>
        public int FenceStallMs
        {
            get
            {
                return _FenceStallMs;
            }
            set
            {
                _FenceStallMs = Math.Clamp(value, 10, 10000);
            }
        }

        #endregion

        #region Private-Members

        private const int _FileParallelism = 16;
        private const string _SerializationFailure = "40001";
        private const string _DeadlockDetected = "40P01";
        private const string _ForeignKeyViolation = "23503";
        private readonly NpgsqlDataSource _DataSource;
        private readonly PostgresqlStructuredValueMethods _Structured;
        private int _PageSize = 500;
        private int _CaptureAttempts = 3;
        private int _FenceStallMs = 200;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate backup methods.
        /// </summary>
        /// <param name="dataSource">Data source.</param>
        /// <param name="structured">Structured value methods (whole-value reads for snapshots).</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public PostgresqlBackupMethods(NpgsqlDataSource dataSource, PostgresqlStructuredValueMethods structured)
        {
            _DataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
            _Structured = structured ?? throw new ArgumentNullException(nameof(structured));
        }

        #endregion

        #region Public-Methods-References

        /// <inheritdoc />
        public async Task<ExtentReclaimResult> ReclaimAsync(string extentId, Func<Extent, CancellationToken, Task> destroyFiles, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(extentId)) throw new ArgumentNullException(nameof(extentId));
            if (destroyFiles == null) throw new ArgumentNullException(nameof(destroyFiles));

            ExtentReclaimResult result = new ExtentReclaimResult();
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                Extent? row = null;
                await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT " + PostgresqlExtentMethods.Columns + ExtentReferenceQueries.LockForReclaimWhere, connection, tx))
                {
                    cmd.Parameters.AddWithValue("id", extentId);
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        if (await reader.ReadAsync(token).ConfigureAwait(false)) row = Converters.ReadExtent(reader);
                    }
                }

                // Gone (another node reclaimed it), or live or a current snapshot: nothing to reclaim.
                if (row == null || row.State == ExtentStateEnum.Active || row.State == ExtentStateEnum.Snapshot
                    || row.State == ExtentStateEnum.Noncurrent || row.State == ExtentStateEnum.DeleteMarker)
                {
                    await tx.RollbackAsync(token).ConfigureAwait(false);
                    result.Extent = row;
                    return result;
                }
                result.Extent = row;

                if (await IsReferencedAsync(connection, tx, row.Id, token).ConfigureAwait(false))
                {
                    if (row.State != ExtentStateEnum.Retained)
                    {
                        await using (NpgsqlCommand retain = new NpgsqlCommand(ExtentReferenceQueries.MarkRetained, connection, tx))
                        {
                            retain.Parameters.AddWithValue("id", row.Id);
                            await retain.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                        }
                        row.State = ExtentStateEnum.Retained;
                    }
                    result.ForBackupsOnly.Add(row.Id);
                    await tx.CommitAsync(token).ConfigureAwait(false);
                    result.Outcome = ExtentReclaimOutcomeEnum.Retained;
                    return result;
                }

                // Nothing references it and the lock keeps it that way: destroy the files, then the row, in this
                // transaction. A crash after the files go leaves the row (still not live) for the next pass.
                await destroyFiles(row, token).ConfigureAwait(false);

                await using (NpgsqlCommand leases = new NpgsqlCommand(ExtentReferenceQueries.DeleteLeases, connection, tx))
                {
                    leases.Parameters.AddWithValue("id", row.Id);
                    await leases.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }

                if (row.ValueType != ValueTypeEnum.String && String.IsNullOrEmpty(row.SourceExtentId))
                {
                    // A structured value going away releases its current snapshot, which is reclaimed (or retained
                    // for a backup) on its own.
                    await using (NpgsqlCommand release = new NpgsqlCommand(ExtentReferenceQueries.ReleaseSnapshotsReturning + PostgresqlExtentMethods.Columns + "; " + ExtentReferenceQueries.RetainedSnapshots, connection, tx))
                    {
                        release.Parameters.AddWithValue("id", row.Id);
                        release.Parameters.AddWithValue("ids", new string[] { row.Id });
                        await ReadReleasedAsync(release, result.Released, result.ForBackupsOnly, token).ConfigureAwait(false);
                    }
                }

                await using (NpgsqlCommand delete = new NpgsqlCommand(ExtentReferenceQueries.DeleteRow, connection, tx))
                {
                    delete.Parameters.AddWithValue("id", row.Id);
                    await delete.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }

                if (!String.IsNullOrEmpty(row.FileExtentId))
                {
                    // This row shared another extent's file; if that extent is retained and this was its last
                    // reference, it can go now.
                    await using (NpgsqlCommand release = new NpgsqlCommand(ExtentReferenceQueries.ReleaseRetainedReturning + PostgresqlExtentMethods.Columns + ";", connection, tx))
                    {
                        release.Parameters.AddWithValue("id", row.FileExtentId);
                        await ReadExtentsAsync(release, result.Released, token).ConfigureAwait(false);
                    }
                    if (result.Released.Count == 0) result.ForBackupsOnly.Add(row.FileExtentId);
                }

                await tx.CommitAsync(token).ConfigureAwait(false);
                result.Outcome = ExtentReclaimOutcomeEnum.Destroyed;
                return result;
            }
        }

        /// <inheritdoc />
        public async Task<ExtentReclaimBatch> ReclaimSimpleAsync(IReadOnlyCollection<string> extentIds, Func<Extent, CancellationToken, Task> destroyFiles, CancellationToken token = default)
        {
            if (extentIds == null) throw new ArgumentNullException(nameof(extentIds));
            if (destroyFiles == null) throw new ArgumentNullException(nameof(destroyFiles));

            ExtentReclaimBatch batch = new ExtentReclaimBatch();
            if (extentIds.Count == 0) return batch;
            List<Extent> rows = new List<Extent>();
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT " + PostgresqlExtentMethods.Columns + ExtentReferenceQueries.LockManyForReclaimWhere, connection, tx))
                {
                    cmd.Parameters.AddWithValue("ids", new List<string>(extentIds).ToArray());
                    await ReadExtentsAsync(cmd, rows, token).ConfigureAwait(false);
                }
                if (rows.Count == 0) return batch;

                // Asked once the rows are locked: from here on no reference to them can appear.
                HashSet<string> declined = new HashSet<string>(StringComparer.Ordinal);
                await using (NpgsqlCommand cmd = new NpgsqlCommand(ExtentReferenceQueries.ReferencedAmong, connection, tx))
                {
                    cmd.Parameters.AddWithValue("ids", rows.ConvertAll(r => r.Id).ToArray());
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false)) declined.Add(reader.GetString(0));
                    }
                }
                foreach (Extent row in rows)
                {
                    if (!String.IsNullOrEmpty(row.FileExtentId)) declined.Add(row.Id);
                }
                batch.Declined.AddRange(declined);
                rows.RemoveAll(r => declined.Contains(r.Id));
                if (rows.Count == 0) return batch;

                ParallelOptions options = new ParallelOptions { MaxDegreeOfParallelism = _FileParallelism, CancellationToken = token };
                await Parallel.ForEachAsync(rows, options, async (row, ct) => await destroyFiles(row, ct).ConfigureAwait(false)).ConfigureAwait(false);

                List<Extent> released = new List<Extent>();
                List<string> forBackups = new List<string>();
                List<string> values = rows.FindAll(r => r.ValueType != ValueTypeEnum.String && String.IsNullOrEmpty(r.SourceExtentId)).ConvertAll(r => r.Id);
                if (values.Count > 0)
                {
                    await using (NpgsqlCommand cmd = new NpgsqlCommand(ExtentReferenceQueries.ReleaseSnapshotsOfManyReturning + PostgresqlExtentMethods.Columns + "; " + ExtentReferenceQueries.RetainedSnapshots, connection, tx))
                    {
                        cmd.Parameters.AddWithValue("ids", values.ToArray());
                        await ReadReleasedAsync(cmd, released, forBackups, token).ConfigureAwait(false);
                    }
                }
                await using (NpgsqlCommand cmd = new NpgsqlCommand(ExtentReferenceQueries.DeleteRows, connection, tx))
                {
                    cmd.Parameters.AddWithValue("ids", rows.ConvertAll(r => r.Id).ToArray());
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
                await tx.CommitAsync(token).ConfigureAwait(false);
                batch.Destroyed.AddRange(rows);
                batch.Released.AddRange(released);
                batch.ForBackupsOnly.AddRange(forBackups);
            }
            return batch;
        }

        /// <inheritdoc />
        public async Task<List<string>> ListRetainedOfObjectsAsync(string containerId, IReadOnlyCollection<long> objectIds, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (objectIds == null) throw new ArgumentNullException(nameof(objectIds));
            List<string> ids = new List<string>();
            if (objectIds.Count == 0) return ids;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(ExtentReferenceQueries.RetainedOfObjects))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.AddWithValue("oids", new List<long>(objectIds).ToArray());
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) ids.Add(reader.GetString(0));
                }
            }
            return ids;
        }

        /// <inheritdoc />
        public async Task MarkForBackupsOnlyAsync(IReadOnlyCollection<string> extentIds, Func<Extent, CancellationToken, Task> markFile, CancellationToken token = default)
        {
            if (extentIds == null) throw new ArgumentNullException(nameof(extentIds));
            if (markFile == null) throw new ArgumentNullException(nameof(markFile));
            if (extentIds.Count == 0) return;
            string[] ids = new List<string>(extentIds).ToArray();
            List<Extent> rows = new List<Extent>();
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT " + PostgresqlExtentMethods.Columns + ExtentReferenceQueries.LockRetainedWhere, connection, tx))
                {
                    cmd.Parameters.AddWithValue("ids", ids);
                    await ReadExtentsAsync(cmd, rows, token).ConfigureAwait(false);
                }
                if (rows.Count == 0) return;

                // A statement of its own: it sees the rows that were committed while the lock was awaited.
                HashSet<string> shared = new HashSet<string>(StringComparer.Ordinal);
                await using (NpgsqlCommand cmd = new NpgsqlCommand(ExtentReferenceQueries.SharedAmong, connection, tx))
                {
                    cmd.Parameters.AddWithValue("ids", ids);
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false)) shared.Add(reader.GetString(0));
                    }
                }
                rows.RemoveAll(row => shared.Contains(row.Id));
                ParallelOptions options = new ParallelOptions { MaxDegreeOfParallelism = _FileParallelism, CancellationToken = token };
                await Parallel.ForEachAsync(rows, options, async (row, ct) => await markFile(row, ct).ConfigureAwait(false)).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<bool> CanShareFileAsync(string extentId, string containerId, string key, bool versioned, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(extentId)) return false;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(ExtentReferenceQueries.CanShareFile))
            {
                cmd.Parameters.AddWithValue("id", extentId);
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", key));
                cmd.Parameters.AddWithValue("versioned", versioned);
                return (bool)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!;
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<string>> ListTombstoneContainersAsync(CancellationToken token = default)
        {
            List<string> containers = new List<string>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(ExtentReferenceQueries.TombstoneContainers))
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false)) containers.Add(reader.GetString(0));
            }
            return containers;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<Extent>> ListTombstonesAsync(string containerId, Extent? after, int limit, bool leased, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            List<Extent> results = new List<Extent>();
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand(EngineQueries.InKeyOrder + "SELECT " + PostgresqlExtentMethods.Columns + ExtentReferenceQueries.TombstonesWhere, connection, tx))
                {
                    cmd.Parameters.AddWithValue("cid", containerId);
                    cmd.Parameters.Add(PostgresqlKeys.Param("key", after?.Key ?? String.Empty));
                    cmd.Parameters.AddWithValue("id", after?.Id ?? String.Empty);
                    cmd.Parameters.AddWithValue("leased", leased);
                    cmd.Parameters.AddWithValue("limit", Math.Max(1, limit));
                    await ReadExtentsAsync(cmd, results, token).ConfigureAwait(false);
                }
                await tx.CommitAsync(token).ConfigureAwait(false);
            }
            return results;
        }

        /// <inheritdoc />
        public async Task<bool> IsReferencedAsync(string extentId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(extentId)) throw new ArgumentNullException(nameof(extentId));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(ExtentReferenceQueries.IsReferenced))
            {
                cmd.Parameters.AddWithValue("id", extentId);
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return value is bool b && b;
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<Extent>> ListStalePendingAsync(TimeSpan olderThan, int limit, CancellationToken token = default)
        {
            if (limit < 1) limit = 1;
            if (olderThan < TimeSpan.Zero) olderThan = TimeSpan.Zero;
            List<Extent> results = new List<Extent>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + PostgresqlExtentMethods.Columns + ExtentReferenceQueries.ListStalePendingWhere))
            {
                cmd.Parameters.AddWithValue("age", olderThan);
                cmd.Parameters.AddWithValue("limit", limit);
                await ReadExtentsAsync(cmd, results, token).ConfigureAwait(false);
            }
            return results;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<Extent>> ReleaseUnreferencedRetainedAsync(int limit, CancellationToken token = default)
        {
            if (limit < 1) limit = 1;
            List<string> ids = new List<string>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(ExtentReferenceQueries.ListUnreferencedRetained))
            {
                cmd.Parameters.AddWithValue("limit", limit);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) ids.Add(reader.GetString(0));
                }
            }

            return await ReleaseRetainedAsync(ids, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<Extent>> ReleaseRetainedAsync(IReadOnlyCollection<string> extentIds, CancellationToken token = default)
        {
            if (extentIds == null) throw new ArgumentNullException(nameof(extentIds));
            List<Extent> released = new List<Extent>();
            if (extentIds.Count == 0) return released;

            // The release re-checks the references in the same statement, so a reference added since the scan
            // keeps the extent retained.
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(BackupQueries.ReleaseRetainedManyReturning + PostgresqlExtentMethods.Columns + ";"))
            {
                cmd.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Varchar) { Value = new List<string>(extentIds).ToArray() });
                await ReadExtentsAsync(cmd, released, token).ConfigureAwait(false);
            }
            return released;
        }

        /// <inheritdoc />
        public async Task<ExtentReferenceSummary> ReadSummaryAsync(CancellationToken token = default)
        {
            ExtentReferenceSummary summary = new ExtentReferenceSummary();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(ExtentReferenceQueries.Summary))
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                if (await reader.ReadAsync(token).ConfigureAwait(false))
                {
                    summary.RetainedExtents = reader.GetInt64(0);
                    summary.RetainedBytes = reader.GetInt64(1);
                    summary.PendingExtents = reader.GetInt64(2);
                    summary.SnapshotExtents = reader.GetInt64(3);
                }
            }

            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(BackupQueries.Summary))
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                if (await reader.ReadAsync(token).ConfigureAwait(false))
                {
                    summary.BackupCount = reader.GetInt64(0);
                    summary.CompletedBackups = reader.GetInt64(1);
                    summary.LastBackupUtc = reader.IsDBNull(2) ? (DateTime?)null : DateTime.SpecifyKind(reader.GetDateTime(2), DateTimeKind.Utc);
                    summary.ReferencedExtents = reader.GetInt64(3);
                }
            }
            return summary;
        }

        /// <inheritdoc />
        public async Task<long> CountContainerRowsAsync(string containerId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(ExtentReferenceQueries.CountContainerRows))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return value == null || value == DBNull.Value ? 0 : Convert.ToInt64(value);
            }
        }

        /// <inheritdoc />
        public async Task<Extent?> ReadCurrentSnapshotAsync(string liveExtentId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(liveExtentId)) throw new ArgumentNullException(nameof(liveExtentId));
            List<Extent> rows = new List<Extent>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + PostgresqlExtentMethods.Columns + ExtentReferenceQueries.CurrentSnapshotWhere))
            {
                cmd.Parameters.AddWithValue("live", liveExtentId);
                await ReadExtentsAsync(cmd, rows, token).ConfigureAwait(false);
            }
            return rows.Count > 0 ? rows[0] : null;
        }

        /// <inheritdoc />
        public async Task<SnapshotRecordResult> RecordSnapshotAsync(string liveExtentId, long version, string snapshotExtentId, ExtentWriteResult written, string? backupId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(liveExtentId)) throw new ArgumentNullException(nameof(liveExtentId));
            if (String.IsNullOrEmpty(snapshotExtentId)) throw new ArgumentNullException(nameof(snapshotExtentId));
            if (written == null) throw new ArgumentNullException(nameof(written));

            Func<NpgsqlConnection, NpgsqlTransaction, CancellationToken, Task>? reference = null;
            if (!String.IsNullOrEmpty(backupId)) reference = (c, t, ct) => InsertReferenceAsync(c, t, backupId, snapshotExtentId, ct);
            return await RecordSnapshotCoreAsync(_DataSource, liveExtentId, version, snapshotExtentId, written, reference, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Record a structured-value snapshot file written for a capture (a backup or a container snapshot) or by the snapshot writer:
        /// in one transaction, make the capture's reference (when given), then make the file the value's current snapshot if the value
        /// is still at the version written, otherwise settle it as <c>Retained</c> when referenced or <c>Deleting</c> when not.
        /// </summary>
        /// <param name="dataSource">Data source.</param>
        /// <param name="liveExtentId">The live value.</param>
        /// <param name="version">The value's version the file holds.</param>
        /// <param name="snapshotExtentId">The file's extent.</param>
        /// <param name="written">What the write reported.</param>
        /// <param name="reference">Records the capture's reference to the file in the transaction, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The outcome, with extents to reclaim.</returns>
        internal static async Task<SnapshotRecordResult> RecordSnapshotCoreAsync(NpgsqlDataSource dataSource, string liveExtentId, long version, string snapshotExtentId, ExtentWriteResult written, Func<NpgsqlConnection, NpgsqlTransaction, CancellationToken, Task>? reference, CancellationToken token)
        {
            SnapshotRecordResult result = new SnapshotRecordResult();
            await using (NpgsqlConnection connection = await dataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                if (reference != null) await reference(connection, tx, token).ConfigureAwait(false);

                bool liveActive = false;
                long liveVersion = -1;
                string? sharedFileExtentId = null;
                await using (NpgsqlCommand cmd = new NpgsqlCommand(ExtentReferenceQueries.LockLive, connection, tx))
                {
                    cmd.Parameters.AddWithValue("live", liveExtentId);
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        if (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            liveActive = String.Equals(reader.GetString(0), ExtentStateEnum.Active.ToString(), StringComparison.Ordinal);
                            liveVersion = reader.GetInt64(1);
                            if (!reader.IsDBNull(2)) sharedFileExtentId = reader.GetString(2);
                        }
                    }
                }

                if (liveActive && liveVersion == version)
                {
                    int promoted;
                    await using (NpgsqlCommand cmd = new NpgsqlCommand(ExtentReferenceQueries.PromoteSnapshot, connection, tx))
                    {
                        cmd.Parameters.AddWithValue("sid", snapshotExtentId);
                        AddWritten(cmd, written);
                        object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                        promoted = value == null || value == DBNull.Value ? 0 : 1;
                    }

                    if (promoted == 0)
                    {
                        // The intent row was reclaimed (and its file with it) before the record. A capture that needs it must
                        // fail, or it would end without this value; the snapshot writer has nothing to record.
                        if (reference != null) throw Reclaimed(snapshotExtentId);
                        await tx.RollbackAsync(token).ConfigureAwait(false);
                        return result;
                    }

                    await using (NpgsqlCommand cmd = new NpgsqlCommand(ExtentReferenceQueries.MarkLiveSnapshot, connection, tx))
                    {
                        cmd.Parameters.AddWithValue("live", liveExtentId);
                        cmd.Parameters.AddWithValue("loc", written.Location);
                        await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }

                    await using (NpgsqlCommand cmd = new NpgsqlCommand(ExtentReferenceQueries.SupersedeSnapshotsReturning + PostgresqlExtentMethods.Columns + ";", connection, tx))
                    {
                        cmd.Parameters.AddWithValue("live", liveExtentId);
                        cmd.Parameters.AddWithValue("sid", snapshotExtentId);
                        await ReadExtentsAsync(cmd, result.Released, token).ConfigureAwait(false);
                    }

                    if (!String.IsNullOrEmpty(sharedFileExtentId))
                    {
                        // The value shared another extent's file (a promoted noncurrent structured copy, M7) and now
                        // has a snapshot of its own. If that extent is retained and this was its last reference, it
                        // can go now; another copy, a restored row, or a backup that references it keeps it retained.
                        await using (NpgsqlCommand cmd = new NpgsqlCommand(ExtentReferenceQueries.ReleaseRetainedReturning + PostgresqlExtentMethods.Columns + ";", connection, tx))
                        {
                            cmd.Parameters.AddWithValue("id", sharedFileExtentId);
                            await ReadExtentsAsync(cmd, result.Released, token).ConfigureAwait(false);
                        }
                        result.ForBackupsOnly.Add(sharedFileExtentId);
                    }
                    result.Current = true;
                }
                else
                {
                    // The value changed (or went away) since it was read, or the source is a noncurrent structured
                    // version (D10, V25), whose snapshot never becomes a current one. A backup still needs the snapshot
                    // as of its point in time; nothing else does.
                    string state = reference == null ? ExtentStateEnum.Deleting.ToString() : ExtentStateEnum.Retained.ToString();
                    List<Extent> settled = new List<Extent>();
                    await using (NpgsqlCommand cmd = new NpgsqlCommand(ExtentReferenceQueries.SettleSnapshotReturning + PostgresqlExtentMethods.Columns + ";", connection, tx))
                    {
                        cmd.Parameters.AddWithValue("sid", snapshotExtentId);
                        cmd.Parameters.AddWithValue("state", state);
                        AddWritten(cmd, written);
                        await ReadExtentsAsync(cmd, settled, token).ConfigureAwait(false);
                    }
                    if (reference != null && settled.Count == 0) throw Reclaimed(snapshotExtentId);
                    if (reference == null) result.Released.AddRange(settled);
                }

                await tx.CommitAsync(token).ConfigureAwait(false);
                return result;
            }
        }

        private static InvalidOperationException Reclaimed(string snapshotExtentId)
        {
            return new InvalidOperationException("The file of a structured value (" + snapshotExtentId + ") was reclaimed before the capture could record it; try again, or raise Storage.PendingExtentTimeoutSeconds.");
        }

        #endregion

        #region Public-Methods-Backups

        /// <inheritdoc />
        public async Task<Backup> CreateAsync(Backup backup, CancellationToken token = default)
        {
            if (backup == null) throw new ArgumentNullException(nameof(backup));
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                await InsertAsync(connection, null, backup, token).ConfigureAwait(false);
            }
            return backup;
        }

        /// <inheritdoc />
        public async Task<JobCreateResult> CreateAsync(Backup backup, JobCreate job, CancellationToken token = default)
        {
            if (backup == null) throw new ArgumentNullException(nameof(backup));
            if (job == null) throw new ArgumentNullException(nameof(job));
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await InsertAsync(connection, tx, backup, token).ConfigureAwait(false);
                JobCreateResult created = await PostgresqlJobMethods.CreateAsync(connection, tx, job, token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return created;
            }
        }

        /// <inheritdoc />
        public async Task<Backup?> RestartAsync(string id, List<Extent> released, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            if (released == null) throw new ArgumentNullException(nameof(released));
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await Jobs.JobFence.CheckAsync(connection, tx, token).ConfigureAwait(false);
                await using (NpgsqlCommand cmd = new NpgsqlCommand(BackupQueries.Restart, connection, tx))
                {
                    cmd.Parameters.AddWithValue("id", id);
                    if (await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) == 0)
                    {
                        await tx.RollbackAsync(token).ConfigureAwait(false);
                        return await ReadAsync(id, token).ConfigureAwait(false);
                    }
                }
                List<string> dropped = await DeleteReferencesAsync(connection, tx, id, token).ConfigureAwait(false);
                await ReleaseRetainedAsync(connection, tx, dropped, released, token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
            }
            return await ReadAsync(id, token).ConfigureAwait(false);
        }

        private static async Task InsertAsync(NpgsqlConnection connection, NpgsqlTransaction? tx, Backup backup, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(BackupQueries.Insert, connection, tx))
            {
                cmd.Parameters.AddWithValue("id", backup.Id);
                cmd.Parameters.AddWithValue("name", backup.Name);
                cmd.Parameters.Add(new NpgsqlParameter("cid", NpgsqlDbType.Varchar) { Value = (object?)backup.ContainerId ?? DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("cname", NpgsqlDbType.Varchar) { Value = (object?)backup.ContainerName ?? DBNull.Value });
                cmd.Parameters.AddWithValue("state", backup.State.ToString());
                cmd.Parameters.Add(new NpgsqlParameter("node", NpgsqlDbType.Varchar) { Value = (object?)backup.NodeId ?? DBNull.Value });
                cmd.Parameters.AddWithValue("cu", Converters.AsUtc(backup.CreatedUtc));
                cmd.Parameters.Add(new NpgsqlParameter("exp", NpgsqlDbType.TimestampTz) { Value = backup.ExpiresUtc.HasValue ? Converters.AsUtc(backup.ExpiresUtc.Value) : DBNull.Value });
                cmd.Parameters.AddWithValue("iv", backup.IncludeVersions);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<Backup?> ReadAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + BackupQueries.Columns + BackupQueries.ReadWhere))
            {
                cmd.Parameters.AddWithValue("id", id);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(token).ConfigureAwait(false)) return ReadBackup(reader);
                }
            }
            return null;
        }

        /// <inheritdoc />
        public Task<EnumerationResult<Backup>> EnumerateAsync(int maxResults, string? continuationToken, string? containerName, CancellationToken token = default)
        {
            return EnumerateAsync(maxResults, continuationToken, containerName, null, token);
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<Backup>> EnumerateAsync(int maxResults, string? continuationToken, string? containerName, IReadOnlyCollection<string>? containerNames, CancellationToken token = default)
        {
            maxResults = Math.Clamp(maxResults, 1, 1000);
            string? after = String.IsNullOrEmpty(continuationToken) ? null : continuationToken;
            string? cname = String.IsNullOrEmpty(containerName) ? null : containerName;
            string[]? cnames = containerNames != null ? new List<string>(containerNames).ToArray() : null;

            long total = await CountAsync(BackupQueries.Count, null, cname, cnames, token).ConfigureAwait(false);
            long available = after == null ? total : await CountAsync(BackupQueries.CountAfter, after, cname, cnames, token).ConfigureAwait(false);

            List<Backup> page = new List<Backup>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + BackupQueries.Columns + BackupQueries.PageWhere))
            {
                cmd.Parameters.Add(new NpgsqlParameter("after", NpgsqlDbType.Varchar) { Value = (object?)after ?? DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("cname", NpgsqlDbType.Varchar) { Value = (object?)cname ?? DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("cnames", NpgsqlDbType.Array | NpgsqlDbType.Varchar) { Value = (object?)cnames ?? DBNull.Value });
                cmd.Parameters.AddWithValue("limit", maxResults);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) page.Add(ReadBackup(reader));
                }
            }

            EnumerationResult<Backup> result = new EnumerationResult<Backup>
            {
                MaxResults = maxResults,
                TotalRecords = total,
                Objects = page
            };
            long remaining = available - page.Count;
            result.RecordsRemaining = remaining > 0 ? remaining : 0;
            result.EndOfResults = remaining <= 0;
            if (!result.EndOfResults && page.Count > 0) result.ContinuationToken = page[page.Count - 1].Id;
            result.EndUtc = DateTime.UtcNow;
            return result;
        }

        /// <inheritdoc />
        public async Task<Backup?> CompleteAsync(string id, string exportLocation, long objectCount, long totalBytes, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await Jobs.JobFence.CheckAsync(connection, tx, token).ConfigureAwait(false);
                Backup? completed = null;
                await using (NpgsqlCommand cmd = new NpgsqlCommand(BackupQueries.Complete, connection, tx))
                {
                    cmd.Parameters.AddWithValue("id", id);
                    cmd.Parameters.AddWithValue("loc", exportLocation ?? String.Empty);
                    cmd.Parameters.AddWithValue("oc", objectCount);
                    cmd.Parameters.AddWithValue("tb", totalBytes);
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        if (await reader.ReadAsync(token).ConfigureAwait(false)) completed = ReadBackup(reader);
                    }
                }
                await tx.CommitAsync(token).ConfigureAwait(false);
                return completed;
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
                await using (NpgsqlCommand cmd = new NpgsqlCommand(BackupQueries.Fail, connection, tx))
                {
                    cmd.Parameters.AddWithValue("id", id);
                    cmd.Parameters.AddWithValue("err", error ?? String.Empty);
                    // A completed backup keeps its extents, whoever calls it failed.
                    if (await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) == 0) return released;
                }
                List<string> ids = await DeleteReferencesAsync(connection, tx, id, token).ConfigureAwait(false);
                await ReleaseRetainedAsync(connection, tx, ids, released, token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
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
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                List<string> ids = await DeleteReferencesAsync(connection, tx, id, token).ConfigureAwait(false);
                bool found;
                await using (NpgsqlCommand cmd = new NpgsqlCommand(BackupQueries.Delete, connection, tx))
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
                await ReleaseRetainedAsync(connection, tx, ids, released, token).ConfigureAwait(false);
                JobCreateResult? created = job == null ? null : await PostgresqlJobMethods.CreateAsync(connection, tx, job, token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return new ReleasedDelete(released, created);
            }
        }

        /// <inheritdoc />
        public async Task<BackupCaptureResult> CaptureAsync(Backup backup, IBackupCaptureSink sink, CancellationToken token = default)
        {
            if (backup == null) throw new ArgumentNullException(nameof(backup));
            if (sink == null) throw new ArgumentNullException(nameof(sink));

            List<BackupSnapshotCapture> captures = new List<BackupSnapshotCapture>();
            BackupCaptureResult result = new BackupCaptureResult();
            for (int attempt = 1; ; attempt++)
            {
                result = new BackupCaptureResult();
                List<BackupSnapshotCapture> attemptCaptures = new List<BackupSnapshotCapture>();
                try
                {
                    if (attempt > 1)
                    {
                        // Start the references over too, so the backup references exactly what it exports.
                        await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
                        await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
                        {
                            List<string> dropped = await DeleteReferencesAsync(connection, tx, backup.Id, token).ConfigureAwait(false);
                            await ReleaseRetainedAsync(connection, tx, dropped, result.Released, token).ConfigureAwait(false);
                            await tx.CommitAsync(token).ConfigureAwait(false);
                        }
                    }
                    await CaptureOnceAsync(backup, sink, result, attemptCaptures, token).ConfigureAwait(false);
                    captures.AddRange(attemptCaptures);
                    break;
                }
                catch (Exception ex) when (attempt < _CaptureAttempts && PostgresqlSnapshotMethods.IsRetryable(ex))
                {
                    // A concurrent change reclaimed an extent between the snapshot and its reference: start over.
                    // Snapshots written so far are settled without the backup (they may still become current).
                    foreach (BackupSnapshotCapture capture in attemptCaptures)
                    {
                        SnapshotRecordResult settled = await RecordSnapshotAsync(capture.LiveExtentId, capture.Version, capture.SnapshotExtentId, capture.Written!, null, token).ConfigureAwait(false);
                        result.Released.AddRange(settled.Released);
                    }
                    List<Extent> carried = result.Released;
                    await sink.OnRestartAsync(token).ConfigureAwait(false);
                    result = new BackupCaptureResult { Released = carried };
                }
            }

            // After the point-in-time read: record each snapshot written for the backup, with its reference.
            foreach (BackupSnapshotCapture capture in captures)
            {
                SnapshotRecordResult recorded = await RecordSnapshotAsync(capture.LiveExtentId, capture.Version, capture.SnapshotExtentId, capture.Written!, backup.Id, token).ConfigureAwait(false);
                result.Released.AddRange(recorded.Released);
                result.SnapshotsWritten++;
            }
            return result;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<string>> ListRetentionCandidatesAsync(int maxBackups, CancellationToken token = default)
        {
            List<string> ids = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(BackupQueries.Expired))
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false))
                {
                    string id = reader.GetString(0);
                    if (seen.Add(id)) ids.Add(id);
                }
            }

            if (maxBackups > 0)
            {
                await using (NpgsqlCommand cmd = _DataSource.CreateCommand(BackupQueries.BeyondCount))
                {
                    cmd.Parameters.AddWithValue("keep", (long)maxBackups);
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            string id = reader.GetString(0);
                            if (seen.Add(id)) ids.Add(id);
                        }
                    }
                }
            }
            return ids;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<string>> ListStaleCreatingAsync(TimeSpan unchangedFor, CancellationToken token = default)
        {
            List<string> ids = new List<string>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(BackupQueries.StaleCreating))
            {
                cmd.Parameters.AddWithValue("age", unchangedFor < TimeSpan.Zero ? TimeSpan.Zero : unchangedFor);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) ids.Add(reader.GetString(0));
                }
            }
            return ids;
        }

        /// <inheritdoc />
        public async Task<int> RegisterAsync(Backup backup, IReadOnlyList<Extent> extents, CancellationToken token = default)
        {
            if (backup == null) throw new ArgumentNullException(nameof(backup));
            if (extents == null) throw new ArgumentNullException(nameof(extents));

            int inserted = 0;
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand(BackupQueries.InsertComplete, connection, tx))
                {
                    cmd.Parameters.AddWithValue("id", backup.Id);
                    cmd.Parameters.AddWithValue("name", backup.Name);
                    cmd.Parameters.Add(new NpgsqlParameter("cid", NpgsqlDbType.Varchar) { Value = (object?)backup.ContainerId ?? DBNull.Value });
                    cmd.Parameters.Add(new NpgsqlParameter("cname", NpgsqlDbType.Varchar) { Value = (object?)backup.ContainerName ?? DBNull.Value });
                    cmd.Parameters.AddWithValue("state", backup.State.ToString());
                    cmd.Parameters.Add(new NpgsqlParameter("node", NpgsqlDbType.Varchar) { Value = (object?)backup.NodeId ?? DBNull.Value });
                    cmd.Parameters.AddWithValue("cu", Converters.AsUtc(backup.CreatedUtc));
                    cmd.Parameters.Add(new NpgsqlParameter("done", NpgsqlDbType.TimestampTz) { Value = backup.CompletedUtc.HasValue ? Converters.AsUtc(backup.CompletedUtc.Value) : DBNull.Value });
                    cmd.Parameters.Add(new NpgsqlParameter("exp", NpgsqlDbType.TimestampTz) { Value = backup.ExpiresUtc.HasValue ? Converters.AsUtc(backup.ExpiresUtc.Value) : DBNull.Value });
                    cmd.Parameters.AddWithValue("oc", backup.ObjectCount);
                    cmd.Parameters.AddWithValue("tb", backup.TotalBytes);
                    cmd.Parameters.AddWithValue("ec", backup.ExtentCount);
                    cmd.Parameters.AddWithValue("po", backup.PlannedObjects);
                    cmd.Parameters.AddWithValue("pr", backup.ProcessedObjects);
                    cmd.Parameters.Add(new NpgsqlParameter("loc", NpgsqlDbType.Text) { Value = (object?)backup.ExportLocation ?? DBNull.Value });
                    cmd.Parameters.Add(new NpgsqlParameter("err", NpgsqlDbType.Text) { Value = (object?)backup.Error ?? DBNull.Value });
                    cmd.Parameters.AddWithValue("iv", backup.IncludeVersions);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }

                foreach (Extent extent in extents)
                {
                    bool exists;
                    await using (NpgsqlCommand cmd = new NpgsqlCommand(BackupQueries.ExtentExists, connection, tx))
                    {
                        cmd.Parameters.AddWithValue("eid", extent.Id);
                        object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                        exists = value != null && value != DBNull.Value;
                    }
                    if (!exists)
                    {
                        await PostgresqlExtentMethods.InsertExtentAsync(connection, tx, extent, token).ConfigureAwait(false);
                        inserted++;
                    }
                    await InsertReferenceAsync(connection, tx, backup.Id, extent.Id, token).ConfigureAwait(false);
                }
                await tx.CommitAsync(token).ConfigureAwait(false);
            }
            return inserted;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<Extent>> RestoreStructuredAsync(Extent extent, ValueEnvelope value, CancellationToken token = default)
        {
            if (extent == null) throw new ArgumentNullException(nameof(extent));
            if (value == null) throw new ArgumentNullException(nameof(value));
            try
            {
                return await _Structured.RestoreReplacingAsync(extent, value, token).ConfigureAwait(false);
            }
            catch (PostgresException ex) when (ex.SqlState == "23505" || ex.SqlState == _DeadlockDetected || ex.SqlState == _SerializationFailure)
            {
                throw new Exceptions.ConcurrentModificationException("A concurrent write to key '" + PepperX.Core.DataTypes.RedisKeyCodec.Display(extent.Key) + "' occurred; retry the operation.");
            }
        }

        /// <inheritdoc />
        public async Task<HashSet<string>> ReadReferencesAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(BackupQueries.References))
            {
                cmd.Parameters.AddWithValue("id", id);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) ids.Add(reader.GetString(0));
                }
            }
            return ids;
        }

        #endregion

        #region Private-Methods

        private async Task CaptureOnceAsync(Backup backup, IBackupCaptureSink sink, BackupCaptureResult result, List<BackupSnapshotCapture> captures, CancellationToken token)
        {
            // Current snapshots of structured values are referenced after the read, in one short transaction; one
            // reclaimed meanwhile fails that insert (foreign key) and the capture starts over.
            List<string> snapshotRefs = new List<string>();

            // archive/SNAPSHOTS_AND_CLONES_PLAN.md SN3.6: one point in time for strings and structured values alike. A container backup
            // fences the container's writers while its REPEATABLE READ snapshot is fixed, as a container snapshot does; a node
            // backup fixes its snapshot without a fence. While the backup is Creating no extent in its scope is reclaimed
            // (ExtentReferenceQueries.Referenced), so every string the snapshot sees can still be referenced in it.
            // The references are written on a connection of their own: in the REPEATABLE READ transaction, the foreign key check of
            // an object overwritten since the instant is a serialization failure.
            // F25: a backup records stored keys; the open rename jobs of its scope run to the end first.
            await PostgresqlRenameCatchUp.EnsureAsync(_DataSource, backup.ContainerId, null, null, token).ConfigureAwait(false);
            await using (NpgsqlConnection referencing = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = (await PostgresqlSnapshotMethods.BeginFencedAsync(connection, backup.ContainerId, backup.ContainerName, _FenceStallMs, token).ConfigureAwait(false)).Transaction)
            {
                long strings;
                await using (NpgsqlCommand cmd = new NpgsqlCommand(BackupQueries.CountLiveStrings, connection, tx))
                {
                    cmd.Parameters.AddWithValue("versions", backup.IncludeVersions);
                    cmd.Parameters.Add(new NpgsqlParameter("cid", NpgsqlDbType.Varchar) { Value = (object?)backup.ContainerId ?? DBNull.Value });
                    strings = Convert.ToInt64(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false));
                }

                long structured;
                await using (NpgsqlCommand cmd = new NpgsqlCommand(BackupQueries.CountLiveStructured, connection, tx))
                {
                    cmd.Parameters.AddWithValue("versions", backup.IncludeVersions);
                    cmd.Parameters.Add(new NpgsqlParameter("cid", NpgsqlDbType.Varchar) { Value = (object?)backup.ContainerId ?? DBNull.Value });
                    object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                    structured = value == null || value == DBNull.Value ? 0 : Convert.ToInt64(value);
                }

                long planned = strings + structured;
                long processed = 0;
                await sink.OnProgressAsync(planned, 0, token).ConfigureAwait(false);
                Dictionary<string, string> containerNames = new Dictionary<string, string>(StringComparer.Ordinal);

                // Strings: the rows themselves, each page referenced as it is read.
                string after = String.Empty;
                while (true)
                {
                    List<Extent> page = new List<Extent>();
                    await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT " + PrefixedColumns() + BackupQueries.LiveStringsPageWhere, connection, tx))
                    {
                        cmd.Parameters.AddWithValue("versions", backup.IncludeVersions);
                        cmd.Parameters.Add(new NpgsqlParameter("cid", NpgsqlDbType.Varchar) { Value = (object?)backup.ContainerId ?? DBNull.Value });
                        cmd.Parameters.AddWithValue("after", after);
                        cmd.Parameters.AddWithValue("limit", _PageSize);
                        await ReadExtentsAsync(cmd, page, token).ConfigureAwait(false);
                    }
                    if (page.Count == 0) break;

                    await using (NpgsqlTransaction refer = await referencing.BeginTransactionAsync(token).ConfigureAwait(false))
                    await using (NpgsqlCommand cmd = new NpgsqlCommand(BackupQueries.ReferenceExtents, referencing, refer))
                    {
                        cmd.Parameters.AddWithValue("bid", backup.Id);
                        cmd.Parameters.AddWithValue("ids", page.ConvertAll(e => e.Id).ToArray());
                        await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                        await Jobs.JobFence.CheckAsync(referencing, refer, token).ConfigureAwait(false);
                        await refer.CommitAsync(token).ConfigureAwait(false);
                    }

                    await HydrateAsync(connection, tx, page, token).ConfigureAwait(false);
                    await ResolveContainerNamesAsync(connection, tx, page, containerNames, token).ConfigureAwait(false);
                    foreach (Extent extent in page)
                    {
                        BackupObjectRecord record = BackupObjectRecord.FromExtent(extent, NameOf(containerNames, extent.ContainerId));
                        await AddContentAsync(connection, tx, extent, record, token).ConfigureAwait(false);
                        await sink.OnObjectAsync(record, token).ConfigureAwait(false);
                        result.ObjectCount++;
                        result.TotalBytes += extent.SizeBytes;
                        processed++;
                    }
                    await sink.OnProgressAsync(planned, processed, token).ConfigureAwait(false);
                    after = page[page.Count - 1].Id;
                    if (page.Count < _PageSize) break;
                }

                // Object versioning (V5): with IncludeVersions, the delete markers as of this point in time.
                after = String.Empty;
                while (backup.IncludeVersions)
                {
                    List<Extent> page = new List<Extent>();
                    await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT " + PrefixedColumns() + BackupQueries.DeleteMarkersPageWhere, connection, tx))
                    {
                        cmd.Parameters.Add(new NpgsqlParameter("cid", NpgsqlDbType.Varchar) { Value = (object?)backup.ContainerId ?? DBNull.Value });
                        cmd.Parameters.AddWithValue("after", after);
                        cmd.Parameters.AddWithValue("limit", _PageSize);
                        await ReadExtentsAsync(cmd, page, token).ConfigureAwait(false);
                    }
                    if (page.Count == 0) break;

                    await ResolveContainerNamesAsync(connection, tx, page, containerNames, token).ConfigureAwait(false);
                    foreach (Extent extent in page)
                    {
                        await sink.OnObjectAsync(BackupObjectRecord.FromExtent(extent, NameOf(containerNames, extent.ContainerId)), token).ConfigureAwait(false);
                        result.ObjectCount++;
                    }
                    after = page[page.Count - 1].Id;
                    if (page.Count < _PageSize) break;
                }

                // Structured values: referenced through a snapshot as of this point in time. With IncludeVersions,
                // every noncurrent structured version too (D10, V25): its own member rows are read and written to a
                // snapshot file of its own, which the backup references (Retained, since the version is not current).
                after = String.Empty;
                while (true)
                {
                    List<StructuredRow> page = new List<StructuredRow>();
                    await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT " + PrefixedColumns() + BackupQueries.LiveStructuredPageWhere, connection, tx))
                    {
                        cmd.Parameters.AddWithValue("versions", backup.IncludeVersions);
                        cmd.Parameters.Add(new NpgsqlParameter("cid", NpgsqlDbType.Varchar) { Value = (object?)backup.ContainerId ?? DBNull.Value });
                        cmd.Parameters.AddWithValue("after", after);
                        cmd.Parameters.AddWithValue("limit", _PageSize);
                        await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                        {
                            while (await reader.ReadAsync(token).ConfigureAwait(false)) page.Add(StructuredRow.Read(reader));
                        }
                    }
                    if (page.Count == 0) break;

                    List<Extent> rows = new List<Extent>(page.Count);
                    foreach (StructuredRow r in page) rows.Add(r.Live);
                    await HydrateAsync(connection, tx, rows, token).ConfigureAwait(false);
                    await ResolveContainerNamesAsync(connection, tx, rows, containerNames, token).ConfigureAwait(false);

                    foreach (StructuredRow r in page)
                    {
                        Extent live = r.Live;
                        BackupObjectRecord record = BackupObjectRecord.FromExtent(live, NameOf(containerNames, live.ContainerId));
                        record.LiveExtentId = live.Id;

                        if (r.SnapshotId != null && r.SnapshotVersion == live.Version)
                        {
                            // The current snapshot already holds this version: reference it (after the read).
                            snapshotRefs.Add(r.SnapshotId);
                            record.ExtentId = r.SnapshotId;
                            record.FileExtentId = r.SnapshotId;
                            record.StorageLocation = r.SnapshotLocation ?? String.Empty;
                            record.FileBytes = r.SnapshotSize;
                            record.Sha256 = r.SnapshotSha ?? String.Empty;
                        }
                        else
                        {
                            ValueEnvelope? value = await _Structured.ReadValueAsync(connection, tx, live, token).ConfigureAwait(false);
                            if (value == null)
                            {
                                result.Warnings.Add("Key '" + PepperX.Core.DataTypes.RedisKeyCodec.Display(live.Key) + "' in container '" + record.ContainerName + "' is a " + live.ValueType + ", whose snapshots arrive in a later phase; it is not in the backup.");
                                processed++;
                                continue;
                            }
                            value.Count = value.PresentCount();
                            BackupSnapshotCapture capture = await sink.WriteSnapshotAsync(live, value, token).ConfigureAwait(false);
                            capture.Version = live.Version;
                            capture.LiveExtentId = live.Id;
                            captures.Add(capture);
                            record.ExtentId = capture.SnapshotExtentId;
                            record.FileExtentId = capture.SnapshotExtentId;
                            record.StorageLocation = capture.Written!.Location;
                            record.FileBytes = capture.Written.SizeBytes;
                            record.Sha256 = capture.Written.Sha256;
                        }

                        await sink.OnObjectAsync(record, token).ConfigureAwait(false);
                        result.ObjectCount++;
                        result.TotalBytes += live.SizeBytes;
                        processed++;
                    }
                    await sink.OnProgressAsync(planned, processed, token).ConfigureAwait(false);
                    after = page[page.Count - 1].Live.Id;
                    if (page.Count < _PageSize) break;
                }

                await tx.CommitAsync(token).ConfigureAwait(false);
            }

            if (snapshotRefs.Count == 0) return;
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                foreach (string snapshotId in snapshotRefs)
                {
                    await InsertReferenceAsync(connection, tx, backup.Id, snapshotId, token).ConfigureAwait(false);
                }
                await Jobs.JobFence.CheckAsync(connection, tx, token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
            }
        }

        private static async Task<bool> IsReferencedAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string extentId, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(ExtentReferenceQueries.IsReferenced, connection, tx))
            {
                cmd.Parameters.AddWithValue("id", extentId);
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return value is bool b && b;
            }
        }

        private static async Task InsertReferenceAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string backupId, string extentId, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(ExtentReferenceQueries.InsertBackupReference, connection, tx))
            {
                cmd.Parameters.AddWithValue("bid", backupId);
                cmd.Parameters.AddWithValue("eid", extentId);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        private static async Task<List<string>> DeleteReferencesAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string backupId, CancellationToken token)
        {
            List<string> ids = new List<string>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(BackupQueries.DeleteReferences, connection, tx))
            {
                cmd.Parameters.AddWithValue("id", backupId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) ids.Add(reader.GetString(0));
                }
            }
            return ids;
        }

        private static async Task ReadReleasedAsync(NpgsqlCommand cmd, List<Extent> released, List<string> forBackups, CancellationToken token)
        {
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false)) released.Add(Converters.ReadExtent(reader));
                await reader.NextResultAsync(token).ConfigureAwait(false);
                while (await reader.ReadAsync(token).ConfigureAwait(false)) forBackups.Add(reader.GetString(0));
            }
        }

        internal static async Task ReleaseRetainedAsync(NpgsqlConnection connection, NpgsqlTransaction tx, List<string> ids, List<Extent> released, CancellationToken token)
        {
            if (ids.Count == 0) return;
            await using (NpgsqlCommand cmd = new NpgsqlCommand(BackupQueries.ReleaseRetainedManyReturning + PostgresqlExtentMethods.Columns + ";", connection, tx))
            {
                cmd.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Varchar) { Value = ids.ToArray() });
                await ReadExtentsAsync(cmd, released, token).ConfigureAwait(false);
            }
        }

        internal static async Task ReadExtentsAsync(NpgsqlCommand cmd, List<Extent> into, CancellationToken token)
        {
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false)) into.Add(Converters.ReadExtent(reader));
            }
        }

        internal static async Task HydrateAsync(NpgsqlConnection connection, NpgsqlTransaction tx, List<Extent> rows, CancellationToken token)
        {
            if (rows.Count == 0) return;
            Dictionary<string, Extent> byId = new Dictionary<string, Extent>(StringComparer.Ordinal);
            string[] ids = new string[rows.Count];
            for (int i = 0; i < rows.Count; i++)
            {
                ids[i] = rows[i].Id;
                rows[i].Labels = new List<string>();
                rows[i].Tags = new Dictionary<string, string>();
                byId[rows[i].Id] = rows[i];
            }

            await using (NpgsqlCommand cmd = new NpgsqlCommand(BackupQueries.LabelsMany, connection, tx))
            {
                cmd.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Varchar) { Value = ids });
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        if (byId.TryGetValue(reader.GetString(0), out Extent? extent)) extent.Labels.Add(reader.GetString(1));
                    }
                }
            }
            await using (NpgsqlCommand cmd = new NpgsqlCommand(BackupQueries.TagsMany, connection, tx))
            {
                cmd.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Varchar) { Value = ids });
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        if (byId.TryGetValue(reader.GetString(0), out Extent? extent)) extent.Tags[reader.GetString(1)] = reader.GetString(2);
                    }
                }
            }

            // User metadata and the part layout (S06) travel in the backup with the rest of the object.
            await PostgresqlObjectAttributes.HydrateAsync(sql => new NpgsqlCommand(sql, connection, tx), byId, true, token).ConfigureAwait(false);
        }

        private static async Task ResolveContainerNamesAsync(NpgsqlConnection connection, NpgsqlTransaction tx, List<Extent> rows, Dictionary<string, string> names, CancellationToken token)
        {
            List<string> missing = new List<string>();
            foreach (Extent extent in rows)
            {
                if (!names.ContainsKey(extent.ContainerId) && !missing.Contains(extent.ContainerId)) missing.Add(extent.ContainerId);
            }
            if (missing.Count == 0) return;

            await using (NpgsqlCommand cmd = new NpgsqlCommand(BackupQueries.ContainerNames, connection, tx))
            {
                cmd.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Varchar) { Value = missing.ToArray() });
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) names[reader.GetString(0)] = reader.GetString(1);
                }
            }
        }

        private static string NameOf(Dictionary<string, string> names, string containerId)
        {
            return names.TryGetValue(containerId, out string? name) ? name : String.Empty;
        }

        private async Task<long> CountAsync(string sql, string? after, string? cname, string[]? cnames, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(sql))
            {
                if (sql.Contains("@after", StringComparison.Ordinal)) cmd.Parameters.Add(new NpgsqlParameter("after", NpgsqlDbType.Varchar) { Value = (object?)after ?? DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("cname", NpgsqlDbType.Varchar) { Value = (object?)cname ?? DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("cnames", NpgsqlDbType.Array | NpgsqlDbType.Varchar) { Value = (object?)cnames ?? DBNull.Value });
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return value == null || value == DBNull.Value ? 0 : Convert.ToInt64(value);
            }
        }

        private static void AddWritten(NpgsqlCommand cmd, ExtentWriteResult written)
        {
            cmd.Parameters.AddWithValue("size", written.SizeBytes);
            cmd.Parameters.AddWithValue("sha", written.Sha256 ?? String.Empty);
            cmd.Parameters.Add(new NpgsqlParameter("md5", NpgsqlDbType.Varchar) { Value = (object?)written.Md5 ?? DBNull.Value });
        }

        /// <summary>
        /// FP1.9: put the content of an inline or piece-list version in its record (export format 2), so a database that has
        /// never seen the version can restore it from the export.
        /// </summary>
        private static async Task AddContentAsync(NpgsqlConnection connection, NpgsqlTransaction tx, Extent extent, BackupObjectRecord record, CancellationToken token)
        {
            if (extent.ContentForm == ContentFormEnum.Inline)
            {
                record.InlineContent = extent.InlineContent ?? Array.Empty<byte>();
                return;
            }
            if (extent.ContentForm != ContentFormEnum.Pieces) return;
            List<BackupPieceRecord> pieces = new List<BackupPieceRecord>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(Queries.ContentPieceQueries.ReadPieces, connection, tx))
            {
                cmd.Parameters.AddWithValue("id", extent.Id);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) pieces.Add(BackupPieceRecord.From(Queries.ContentPieceQueries.Read(reader)));
                }
            }
            record.Pieces = pieces;
        }

        internal static string PrefixedColumns()
        {
            string[] names = PostgresqlExtentMethods.Columns.Split(',');
            for (int i = 0; i < names.Length; i++) names[i] = "e." + names[i].Trim();
            return String.Join(", ", names);
        }

        private static Backup ReadBackup(NpgsqlDataReader reader)
        {
            Backup backup = new Backup
            {
                Id = reader.GetString(reader.GetOrdinal("id")),
                Name = reader.GetString(reader.GetOrdinal("name")),
                State = Enum.Parse<BackupStateEnum>(reader.GetString(reader.GetOrdinal("state"))),
                CreatedUtc = DateTime.SpecifyKind(reader.GetDateTime(reader.GetOrdinal("created_utc")), DateTimeKind.Utc),
                ObjectCount = reader.GetInt64(reader.GetOrdinal("object_count")),
                TotalBytes = reader.GetInt64(reader.GetOrdinal("total_bytes")),
                ExtentCount = reader.GetInt64(reader.GetOrdinal("extent_count")),
                PlannedObjects = reader.GetInt64(reader.GetOrdinal("planned_objects")),
                ProcessedObjects = reader.GetInt64(reader.GetOrdinal("processed_objects")),
                LastUpdateUtc = DateTime.SpecifyKind(reader.GetDateTime(reader.GetOrdinal("last_update_utc")), DateTimeKind.Utc)
            };
            backup.ContainerId = NullableString(reader, "container_id");
            backup.ContainerName = NullableString(reader, "container_name");
            backup.NodeId = NullableString(reader, "node_id");
            backup.ExportLocation = NullableString(reader, "export_location");
            backup.Error = NullableString(reader, "error");
            backup.CompletedUtc = NullableTime(reader, "completed_utc");
            backup.ExpiresUtc = NullableTime(reader, "expires_utc");
            backup.IncludeVersions = reader.GetBoolean(reader.GetOrdinal("include_versions"));
            return backup;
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

        #endregion

        #region Private-Classes

        private sealed class StructuredRow
        {
            internal Extent Live { get; private set; } = new Extent();

            internal string? SnapshotId { get; private set; } = null;

            internal long SnapshotVersion { get; private set; } = -1;

            internal long SnapshotSize { get; private set; } = 0;

            internal string? SnapshotSha { get; private set; } = null;

            internal string? SnapshotLocation { get; private set; } = null;

            internal static StructuredRow Read(NpgsqlDataReader reader)
            {
                StructuredRow row = new StructuredRow { Live = Converters.ReadExtent(reader) };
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
}
