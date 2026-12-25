namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// <see cref="INamespaceMethods"/> over the entry tree (FILE_PROTOCOLS_PLAN.md FP3). This type is thread-safe.
    /// </summary>
    internal sealed class PostgresqlNamespaceMethods : INamespaceMethods
    {
        #region Private-Members

        private const string _UniqueViolation = "23505";
        private const string _DeadlockDetected = "40P01";
        private const string _EntryColumns = "e.entry_id, e.object_id, e.name, e.kind, e.symlink_target";
        private readonly NpgsqlDataSource _DataSource;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="dataSource">Data source.</param>
        internal PostgresqlNamespaceMethods(NpgsqlDataSource dataSource)
        {
            _DataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<FsEntry?> LookupAsync(string containerId, string path, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (path == null) throw new ArgumentNullException(nameof(path));
            if (path.Length == 0)
            {
                await using (NpgsqlCommand root = _DataSource.CreateCommand("SELECT root_object_id FROM containers WHERE id = @cid;"))
                {
                    root.Parameters.AddWithValue("cid", containerId);
                    object? id = await root.ExecuteScalarAsync(token).ConfigureAwait(false);
                    if (id == null || id is DBNull) return null;
                    return new FsEntry { ObjectId = Convert.ToInt64(id), Kind = FsEntryKindEnum.Directory };
                }
            }
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT " + _EntryColumns + " FROM entries e WHERE e.entry_id = COALESCE(pepperx_entry_at(@cid, @key), pepperx_entry_at(@cid, @key || '\\x2f'::bytea));"))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", path));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
                    return ReadEntry(reader, path);
                }
            }
        }

        /// <inheritdoc />
        public async Task<bool> HasChildrenAsync(string containerId, string path, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (path == null) throw new ArgumentNullException(nameof(path));
            string folder = path.Length == 0
                ? "(SELECT root_object_id FROM containers WHERE id = @cid)"
                : "(SELECT f.object_id FROM entries f WHERE f.entry_id = pepperx_entry_at(@cid, @key || '\\x2f'::bytea))";
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT EXISTS (SELECT 1 FROM entries c WHERE c.container_id = @cid AND c.parent_id = " + folder + " AND NOT c.is_marker);"))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", path));
                return (bool)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!;
            }
        }

        /// <inheritdoc />
        public async Task<long> LinkAsync(string containerId, string sourcePath, string targetPath, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (sourcePath == null) throw new ArgumentNullException(nameof(sourcePath));
            if (targetPath == null) throw new ArgumentNullException(nameof(targetPath));
            try
            {
                await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT pepperx_fs_link(@cid, @src, @dst);"))
                {
                    cmd.Parameters.AddWithValue("cid", containerId);
                    cmd.Parameters.Add(PostgresqlKeys.Param("src", sourcePath));
                    cmd.Parameters.Add(PostgresqlKeys.Param("dst", targetPath));
                    return Convert.ToInt64(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false));
                }
            }
            catch (PostgresException ex) when (PostgresqlNamespaceErrors.IsNamespaceError(ex))
            {
                throw PostgresqlNamespaceErrors.Translate(ex, null)!;
            }
        }

        /// <inheritdoc />
        public async Task<bool> UnlinkNameAsync(string containerId, string path, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (path == null) throw new ArgumentNullException(nameof(path));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT pepperx_fs_unlink_name(@cid, @key);"))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", path));
                return (bool)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!;
            }
        }

        /// <inheritdoc />
        public async Task<bool> MarkSymlinkAsync(string containerId, string path, string target, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (path == null) throw new ArgumentNullException(nameof(path));
            if (target == null) throw new ArgumentNullException(nameof(target));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT pepperx_fs_mark_symlink(@cid, @key, @target);"))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", path));
                cmd.Parameters.Add(PostgresqlKeys.Param("target", target));
                return (bool)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!;
            }
        }

        /// <inheritdoc />
        public bool RenamesInPlace => true;

        /// <inheritdoc />
        public async Task<long> RenameAsync(string containerId, string sourcePath, string targetPath, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (sourcePath == null) throw new ArgumentNullException(nameof(sourcePath));
            if (targetPath == null) throw new ArgumentNullException(nameof(targetPath));
            try
            {
                await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT pepperx_fs_rename(@cid, @src, @dst, false);"))
                {
                    cmd.Parameters.AddWithValue("cid", containerId);
                    cmd.Parameters.Add(PostgresqlKeys.Param("src", sourcePath));
                    cmd.Parameters.Add(PostgresqlKeys.Param("dst", targetPath));
                    return Convert.ToInt64(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false), CultureInfo.InvariantCulture);
                }
            }
            catch (PostgresException ex) when (PostgresqlNamespaceErrors.IsNamespaceError(ex))
            {
                throw PostgresqlNamespaceErrors.Translate(ex, null)!;
            }
        }

        /// <inheritdoc />
        public async Task<ExtentCurrentDeleteResult> RenameReplacingAsync(string containerId, string sourcePath, string targetPath, bool targetIsDirectory, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (sourcePath == null) throw new ArgumentNullException(nameof(sourcePath));
            if (targetPath == null) throw new ArgumentNullException(nameof(targetPath));
            ExtentCurrentDeleteResult result = new ExtentCurrentDeleteResult();
            string targetKey = targetIsDirectory ? targetPath + "/" : targetPath;
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                try
                {
                    // The target's key lock, as a delete of it takes, then its removal and the rename in the same transaction.
                    await PostgresqlExtentMethods.LockKeyAsync(connection, tx, containerId, targetKey, token).ConfigureAwait(false);
                    ContainerVersioningStateEnum versioning = await PostgresqlVersioning.ReadStateAsync(connection, tx, containerId, token).ConfigureAwait(false);
                    bool unlinked = false;
                    if (!targetIsDirectory)
                    {
                        await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT pepperx_fs_unlink_name(@cid, @key);", connection, tx))
                        {
                            cmd.Parameters.AddWithValue("cid", containerId);
                            cmd.Parameters.Add(PostgresqlKeys.Param("key", targetPath));
                            unlinked = (bool)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!;
                        }
                    }

                    if (!unlinked && !PostgresqlVersioning.IsVersioned(versioning))
                    {
                        // F26: a target a file client holds open is unlinked (its content stays for the handle), not tombstoned.
                        Extent? removed = null;
                        await using (NpgsqlCommand cmd = new NpgsqlCommand(PostgresqlExtentMethods.TombstoneSql(false, true), connection, tx))
                        {
                            cmd.Parameters.AddWithValue("cid", containerId);
                            cmd.Parameters.Add(PostgresqlKeys.Param("key", targetKey));
                            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                            {
                                if (await reader.ReadAsync(token).ConfigureAwait(false)) removed = Converters.ReadExtent(reader);
                            }
                        }
                        if (removed != null)
                        {
                            result.Found = true;
                            result.Deferred = removed.State == ExtentStateEnum.Unlinked;
                            if (!result.Deferred) result.Reclaimed.Add(removed);
                            await PostgresqlExtentMethods.AdjustCountersAsync(connection, tx, containerId, -1, -removed.SizeBytes, token).ConfigureAwait(false);
                        }
                    }
                    else if (!unlinked)
                    {
                        VersionRetireOutcome outcome = await PostgresqlVersioning.RetireAsync(
                            connection, tx, containerId, targetKey, versioning, RetireScopeEnum.LiveOnly, false, false, true, token).ConfigureAwait(false);
                        if (outcome.ActiveCount > 0)
                            await PostgresqlExtentMethods.AdjustCountersAsync(connection, tx, containerId, -outcome.ActiveCount, -outcome.ActiveBytes, token).ConfigureAwait(false);
                        PostgresqlVersioning.Record(outcome, versioning);
                        result.Found = outcome.ActiveCount > 0;
                        result.Noncurrent = outcome.Retired.Count > 0 ? outcome.Retired[0] : null;
                        result.Reclaimed = outcome.AllReclaimed();
                        result.Marker = outcome.Marker;
                    }
                    else
                    {
                        result.Found = true;
                    }

                    await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT pepperx_fs_rename(@cid, @src, @dst, true);", connection, tx))
                    {
                        cmd.Parameters.AddWithValue("cid", containerId);
                        cmd.Parameters.Add(PostgresqlKeys.Param("src", sourcePath));
                        cmd.Parameters.Add(PostgresqlKeys.Param("dst", targetPath));
                        await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                    }
                    await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
                    return result;
                }
                catch (PostgresException ex) when (PostgresqlNamespaceErrors.IsNamespaceError(ex))
                {
                    throw PostgresqlNamespaceErrors.Translate(ex, null)!;
                }
                catch (PostgresException ex) when (ex.SqlState == _UniqueViolation || ex.SqlState == _DeadlockDetected)
                {
                    throw new PepperX.Core.Exceptions.ConcurrentModificationException("A concurrent change to '" + RedisKeyCodec.Display(targetPath) + "' occurred; retry the rename.");
                }
            }
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<FsEntry>> ReadDirectoryAsync(string containerId, string path, string? continuationToken, int maxResults, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (path == null) throw new ArgumentNullException(nameof(path));
            if (maxResults < 1) throw new ArgumentOutOfRangeException(nameof(maxResults));
            long after = 0;
            if (!String.IsNullOrEmpty(continuationToken) && !Int64.TryParse(continuationToken, NumberStyles.None, CultureInfo.InvariantCulture, out after))
                throw new ArgumentException("The continuation token is not one this listing returned.");
            string folder = path.Length == 0
                ? "(SELECT root_object_id FROM containers WHERE id = @cid)"
                : "(SELECT f.object_id FROM entries f WHERE f.entry_id = pepperx_entry_at(@cid, @key || '\\x2f'::bytea))";
            EnumerationResult<FsEntry> result = new EnumerationResult<FsEntry> { MaxResults = maxResults };
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT " + _EntryColumns + " FROM entries e WHERE e.parent_id = " + folder + " AND NOT e.is_marker AND e.entry_id > @after " +
                "ORDER BY e.parent_id, e.entry_id LIMIT @limit;"))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", path));
                cmd.Parameters.AddWithValue("after", after);
                cmd.Parameters.AddWithValue("limit", maxResults + 1);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        string name = RedisKeyCodec.Decode(reader.GetFieldValue<byte[]>(2));
                        result.Objects.Add(ReadEntry(reader, path.Length == 0 ? name : path + "/" + name));
                    }
                }
            }
            result.EndOfResults = result.Objects.Count <= maxResults;
            if (!result.EndOfResults)
            {
                result.Objects.RemoveAt(result.Objects.Count - 1);
                result.ContinuationToken = result.Objects[result.Objects.Count - 1].EntryId.ToString(CultureInfo.InvariantCulture);
            }
            result.TotalRecords = result.Objects.Count;
            result.RecordsRemaining = result.EndOfResults ? 0 : 1;
            result.EndUtc = DateTime.UtcNow;
            return result;
        }

        /// <inheritdoc />
        public async Task<List<string>> KeysUnderAsync(string containerId, string folderPrefix, string? afterKey, int limit, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (folderPrefix == null) throw new ArgumentNullException(nameof(folderPrefix));
            List<string> keys = new List<string>();
            if (limit < 1) return keys;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT w.k FROM pepperx_walk(@cid, @pfx, @after, @n, false) WITH ORDINALITY w(oid, k, ord) ORDER BY w.ord;"))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(PostgresqlKeys.ParamOrNull("pfx", folderPrefix.Length == 0 ? null : folderPrefix));
                cmd.Parameters.Add(PostgresqlKeys.ParamOrNull("after", afterKey));
                cmd.Parameters.AddWithValue("n", limit);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) keys.Add(PostgresqlKeys.Read(reader, 0));
                }
            }
            return keys;
        }

        /// <inheritdoc />
        public async Task<List<string>> NamesOfAsync(string containerId, long objectId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            List<string> keys = new List<string>();
            if (objectId <= 0) return keys;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT p.k FROM (SELECT pepperx_entry_path(e.entry_id) AS k FROM entries e WHERE e.container_id = @cid AND e.object_id = @oid AND NOT e.is_marker) p " +
                "WHERE p.k IS NOT NULL ORDER BY p.k;"))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.AddWithValue("oid", objectId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) keys.Add(PostgresqlKeys.Read(reader, 0));
                }
            }
            return keys;
        }

        /// <inheritdoc />
        public async Task<string?> PathOfAsync(string containerId, long objectId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (objectId <= 0) return null;
            // The root first; otherwise the oldest live entry of the object, which must be in this container.
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT CASE WHEN c.root_object_id = @oid THEN ''::bytea ELSE (SELECT pepperx_object_path(@oid, false) FROM entries e " +
                "WHERE e.object_id = @oid AND e.container_id = @cid AND NOT e.is_marker LIMIT 1) END FROM containers c WHERE c.id = @cid;"))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.AddWithValue("oid", objectId);
                object? found = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                if (found == null || found is DBNull) return null;
                string path = RedisKeyCodec.Decode((byte[])found);
                return path.EndsWith('/') ? path.Substring(0, path.Length - 1) : path;
            }
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Read an entry row selected with the entry columns.
        /// </summary>
        /// <param name="reader">Reader on the row.</param>
        /// <param name="path">The entry's path.</param>
        /// <returns>The entry.</returns>
        internal static FsEntry ReadEntry(NpgsqlDataReader reader, string path)
        {
            return new FsEntry
            {
                EntryId = reader.GetInt64(0),
                ObjectId = reader.GetInt64(1),
                Name = RedisKeyCodec.Decode(reader.GetFieldValue<byte[]>(2)),
                Kind = (FsEntryKindEnum)reader.GetInt16(3),
                SymlinkTarget = reader.IsDBNull(4) ? null : RedisKeyCodec.Decode(reader.GetFieldValue<byte[]>(4)),
                Path = path
            };
        }

        #endregion
    }
}
