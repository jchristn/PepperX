namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;

    /// <summary>
    /// <see cref="INamespaceMethods"/> over the entry tree (FILE_PROTOCOLS_PLAN.md FP3). This type is thread-safe.
    /// </summary>
    internal sealed class PostgresqlNamespaceMethods : INamespaceMethods
    {
        #region Private-Members

        private const string _UniqueViolation = "23505";
        private const string _DeadlockDetected = "40P01";
        // Whether a name is a file or a data type value follows its object's current row: an entry keeps the kind it was made with when a
        // write changes the type of the value (SET over a hash). A FIFO, device, or socket is an entry of a file; its object's content
        // type says which (SpecialFiles, FP6.7).
        private const string _EntryColumns = "e.entry_id, e.object_id, e.name, COALESCE((SELECT CASE WHEN x.value_type <> 0 THEN 4 " +
            "WHEN x.size_bytes = 0 AND x.content_type LIKE 'inode/%' THEN CASE split_part(x.content_type, ';', 1) " +
            "WHEN '" + SpecialFiles.FifoContentType + "' THEN 5 WHEN '" + SpecialFiles.CharacterDeviceContentType + "' THEN 6 WHEN '" + SpecialFiles.BlockDeviceContentType + "' THEN 7 " +
            "WHEN '" + SpecialFiles.SocketContentType + "' THEN 8 ELSE 1 END ELSE 1 END FROM extents x WHERE e.kind IN (1, 4) AND x.object_id = e.object_id AND x.state = 'Active' " +
            "LIMIT 1), e.kind)::smallint, e.symlink_target";
        // A name whose object has expired is gone for file clients at once, as it is for every other reader, and not only when the sweep
        // removes it. The expired rows are few and read once from the index of expiry times.
        private const string _NotExpired = " AND e.object_id <> ALL (ARRAY(SELECT z.object_id FROM extents z WHERE z.container_id = @cid AND z.state = 'Active' " +
            "AND z.expires_utc IS NOT NULL AND z.expires_utc <= now()))";
        // Before a function that takes only files: the kind of an entry whose value became a string.
        private const string _FileKind = "UPDATE entries e SET kind = 1 WHERE e.entry_id = pepperx_entry_at(@cid, @src) AND e.kind = 4 " +
            "AND EXISTS (SELECT 1 FROM extents x WHERE x.object_id = e.object_id AND x.state = 'Active' AND x.value_type = 0); ";
        private const string _FolderId = "(SELECT f.object_id FROM entries f WHERE f.entry_id = pepperx_entry_at(@cid, @key || '\\x2f'::bytea))";
        private const string _RootId = "(SELECT root_object_id FROM containers WHERE id = @cid)";
        private readonly NpgsqlDataSource _DataSource;

        private const string _RootColumns = "mode, uid, gid, dos_attributes, accessed_utc, modified_utc, changed_utc, change_counter";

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
                "SELECT " + _EntryColumns + " FROM entries e WHERE e.entry_id = COALESCE(pepperx_entry_at(@cid, @key), pepperx_entry_at(@cid, @key || '\\x2f'::bytea))" + _NotExpired + ";"))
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
            string folder = path.Length == 0 ? _RootId : _FolderId;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT EXISTS (SELECT 1 FROM entries e WHERE e.container_id = @cid AND e.parent_id = " + folder + " AND NOT e.is_marker" + _NotExpired + ");"))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", path));
                return (bool)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!;
            }
        }

        /// <inheritdoc />
        public async Task<long> LinkAsync(string containerId, string sourcePath, string targetPath, long? maxNames, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (sourcePath == null) throw new ArgumentNullException(nameof(sourcePath));
            if (targetPath == null) throw new ArgumentNullException(nameof(targetPath));
            try
            {
                // In a job the link is a record's write: the job's progress is saved with it.
                return Convert.ToInt64(await ScalarAsync(_FileKind + "SELECT pepperx_fs_link(@cid, @src, @dst, @max);", cmd =>
                {
                    cmd.Parameters.AddWithValue("cid", containerId);
                    cmd.Parameters.Add(PostgresqlKeys.Param("src", sourcePath));
                    cmd.Parameters.Add(PostgresqlKeys.Param("dst", targetPath));
                    cmd.Parameters.Add(new NpgsqlParameter("max", NpgsqlDbType.Bigint) { Value = maxNames.HasValue ? maxNames.Value : DBNull.Value });
                }, (connection, tx, _, ct) => Jobs.JobFence.CommitAsync(connection, tx, ct), token).ConfigureAwait(false), CultureInfo.InvariantCulture);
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
            // In a job a name removed is a record's write; nothing removed is not, and the caller deletes the object instead.
            return (bool)(await ScalarAsync(NamespaceSql.Call("pepperx_fs_unlink_name(@cid, @key)"), cmd =>
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", path));
            }, (connection, tx, removed, ct) => removed is true ? Jobs.JobFence.CommitAsync(connection, tx, ct) : Jobs.JobFence.CheckAsync(connection, tx, ct), token).ConfigureAwait(false))!;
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
                await using (NpgsqlCommand cmd = _DataSource.CreateCommand(NamespaceSql.Call("pepperx_fs_rename(@cid, @src, @dst, false)")))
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
                    List<string> replaced = new List<string>();
                    if (!targetIsDirectory)
                    {
                        await using (NpgsqlCommand cmd = new NpgsqlCommand(
                            "SELECT (SELECT e.id FROM extents e WHERE e.object_id = " + NamespaceSql.LiveObject + " AND e.state = 'Active' AND e.nlink > 1), pepperx_fs_unlink_name(@cid, @key);", connection, tx))
                        {
                            cmd.Parameters.AddWithValue("cid", containerId);
                            cmd.Parameters.Add(PostgresqlKeys.Param("key", targetPath));
                            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                            {
                                await reader.ReadAsync(token).ConfigureAwait(false);
                                unlinked = reader.GetBoolean(1);
                                // It lives on under its other names. If they go too, its content is still what this name had.
                                if (unlinked && !reader.IsDBNull(0)) replaced.Add(reader.GetString(0));
                            }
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
                            replaced.Add(removed.Id);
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
                        replaced.AddRange(outcome.Replaced());
                        result.Found = outcome.ActiveCount > 0;
                        result.Noncurrent = outcome.Retired.Count > 0 ? outcome.Retired[0] : null;
                        result.Reclaimed = outcome.AllReclaimed();
                        result.Marker = outcome.Marker;
                    }
                    else
                    {
                        result.Found = true;
                    }

                    await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT pepperx_fs_rename(@cid, @src, @dst, true);" +
                        (replaced.Count == 0 ? "" : " SELECT pepperx_manifest_wait(@ids::varchar[], pepperx_resolve(@cid, @dst, 0::smallint, false), false);"), connection, tx))
                    {
                        if (replaced.Count > 0) cmd.Parameters.AddWithValue("ids", replaced.ToArray());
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
        public async Task<List<FsEntry>> ReadNamesAsync(string containerId, string path, string? afterName, string? prefix, long skip, int maxResults, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (path == null) throw new ArgumentNullException(nameof(path));
            if (skip < 0) throw new ArgumentOutOfRangeException(nameof(skip));
            if (maxResults < 1) throw new ArgumentOutOfRangeException(nameof(maxResults));
            List<FsEntry> names = new List<FsEntry>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand())
            {
                string where = WhereNames(cmd, containerId, path, prefix);
                if (afterName != null)
                {
                    where += " AND e.name > @after";
                    cmd.Parameters.Add(PostgresqlKeys.Param("after", afterName));
                }
                cmd.CommandText = "SELECT " + _EntryColumns + " FROM entries e WHERE " + where + " ORDER BY e.name OFFSET @skip LIMIT @limit;";
                cmd.Parameters.AddWithValue("skip", skip);
                cmd.Parameters.AddWithValue("limit", maxResults);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        string name = RedisKeyCodec.Decode(reader.GetFieldValue<byte[]>(2));
                        names.Add(ReadEntry(reader, path.Length == 0 ? name : path + "/" + name));
                    }
                }
            }
            return names;
        }

        /// <inheritdoc />
        public async Task<FsEntryCount> CountNamesAsync(string containerId, string path, string? prefix, string? afterName, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (path == null) throw new ArgumentNullException(nameof(path));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand())
            {
                string where = WhereNames(cmd, containerId, path, prefix);
                cmd.CommandText = "SELECT count(*), " + (afterName != null ? "count(*) FILTER (WHERE e.name > @after)" : "count(*)") + " FROM entries e WHERE " + where + ";";
                if (afterName != null) cmd.Parameters.Add(PostgresqlKeys.Param("after", afterName));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    await reader.ReadAsync(token).ConfigureAwait(false);
                    return new FsEntryCount { Total = reader.GetInt64(0), After = reader.GetInt64(1) };
                }
            }
        }

        /// <inheritdoc />
        public async Task<string> SpellingOfAsync(string containerId, string path, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (path == null) throw new ArgumentNullException(nameof(path));
            if (path.Length == 0) return path;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT pepperx_fs_spelling(@cid, @key);"))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", path));
                return RedisKeyCodec.Decode((byte[])(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!);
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
            string folder = path.Length == 0 ? _RootId : _FolderId;
            EnumerationResult<FsEntry> result = new EnumerationResult<FsEntry> { MaxResults = maxResults };
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT " + _EntryColumns + " FROM entries e WHERE e.parent_id = " + folder + " AND NOT e.is_marker AND e.entry_id > @after" + _NotExpired + " " +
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

        /// <inheritdoc />
        public async Task<FsEntry?> FindAsync(string containerId, long objectId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (objectId <= 0) return null;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "WITH p AS MATERIALIZED (SELECT pepperx_object_path(@oid, false) AS path FROM entries f WHERE f.object_id = @oid AND f.container_id = @cid AND NOT f.is_marker LIMIT 1) " +
                "SELECT " + _EntryColumns + ", p.path FROM p JOIN entries e ON e.entry_id = pepperx_entry_at(@cid, p.path) WHERE e.object_id = @oid" + _NotExpired + ";"))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.AddWithValue("oid", objectId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
                    string path = PostgresqlKeys.Read(reader, reader.GetOrdinal("path"));
                    return ReadEntry(reader, path.EndsWith('/') ? path.Substring(0, path.Length - 1) : path);
                }
            }
        }

        /// <inheritdoc />
        public async Task<FsRootAttributes?> ReadRootAttributesAsync(string containerId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + _RootColumns + " FROM fs_root_attributes WHERE container_id = @cid;"))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    return await reader.ReadAsync(token).ConfigureAwait(false) ? ReadRoot(reader) : null;
                }
            }
        }

        /// <inheritdoc />
        public async Task<FsRootAttributes> UpdateRootAttributesAsync(string containerId, FsRootAttributes update, DateTime nowUtc, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (update == null) throw new ArgumentNullException(nameof(update));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "INSERT INTO fs_root_attributes AS r (container_id, mode, uid, gid, dos_attributes, accessed_utc, modified_utc, changed_utc, change_counter) " +
                "SELECT c.id, @mode, @uid, @gid, @dos, @atime, @mtime, @now, 1 FROM containers c WHERE c.id = @cid " +
                "ON CONFLICT (container_id) DO UPDATE SET mode = COALESCE(@mode, r.mode), uid = COALESCE(@uid, r.uid), gid = COALESCE(@gid, r.gid), " +
                "dos_attributes = COALESCE(@dos, r.dos_attributes), accessed_utc = COALESCE(@atime, r.accessed_utc), modified_utc = COALESCE(@mtime, r.modified_utc), " +
                "changed_utc = @now, change_counter = r.change_counter + 1 RETURNING " + _RootColumns + ";"))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(new NpgsqlParameter("mode", NpgsqlTypes.NpgsqlDbType.Integer) { Value = (object?)update.Mode ?? DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("uid", NpgsqlTypes.NpgsqlDbType.Bigint) { Value = (object?)update.Uid ?? DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("gid", NpgsqlTypes.NpgsqlDbType.Bigint) { Value = (object?)update.Gid ?? DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("dos", NpgsqlTypes.NpgsqlDbType.Integer) { Value = (object?)update.DosAttributes ?? DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("atime", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = update.AccessedUtc.HasValue ? Utc(update.AccessedUtc.Value) : DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("mtime", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = update.ModifiedUtc.HasValue ? Utc(update.ModifiedUtc.Value) : DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("now", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = Utc(nowUtc) });
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) throw new ContainerNotFoundException(containerId);
                    return ReadRoot(reader);
                }
            }
        }

        /// <inheritdoc />
        public async Task TouchRootAsync(string containerId, DateTime nowUtc, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "INSERT INTO fs_root_attributes AS r (container_id, modified_utc, changed_utc, change_counter) SELECT c.id, @now, @now, 1 FROM containers c WHERE c.id = @cid " +
                "ON CONFLICT (container_id) DO UPDATE SET modified_utc = @now, changed_utc = GREATEST(r.changed_utc + interval '1 microsecond', @now), change_counter = r.change_counter + 1;"))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(new NpgsqlParameter("now", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = Utc(nowUtc) });
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task TouchFoldersAsync(string containerId, IReadOnlyCollection<string> folders, bool chain, DateTime nowUtc, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (folders == null) throw new ArgumentNullException(nameof(folders));
            if (folders.Count == 0) return;
            byte[][] keys = new byte[folders.Count][];
            int index = 0;
            foreach (string folder in folders) keys[index++] = RedisKeyCodec.Encode(folder);
            await PostgresqlDeadlockRetry.RunAsync(async () =>
            {
                await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT pepperx_fs_touch_folders(@cid, @folders, @chain, @now);"))
                {
                    cmd.Parameters.AddWithValue("cid", containerId);
                    cmd.Parameters.Add(new NpgsqlParameter("folders", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Bytea) { Value = keys });
                    cmd.Parameters.AddWithValue("chain", chain);
                    cmd.Parameters.Add(new NpgsqlParameter("now", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = Utc(nowUtc) });
                    return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<DateTime?> ReadFolderTimeAsync(string containerId, long objectId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (objectId <= 0) return null;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT GREATEST(f.changed_utc, e.created_utc) FROM entries e LEFT JOIN fs_folder_changes f ON f.entry_id = e.entry_id " +
                "WHERE e.object_id = @oid AND e.container_id = @cid AND e.kind = 2 AND NOT e.is_marker LIMIT 1;"))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.AddWithValue("oid", objectId);
                object? found = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return found is DateTime time ? DateTime.SpecifyKind(time, DateTimeKind.Utc) : null;
            }
        }

        /// <inheritdoc />
        public async Task<bool> IsEmptyImplicitFolderAsync(string containerId, string path, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (String.IsNullOrEmpty(path)) return false;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT EXISTS (SELECT 1 FROM entries e WHERE e.entry_id = pepperx_entry_at(@cid, @key) AND e.kind = 2 AND NOT e.is_marker " +
                "AND NOT EXISTS (SELECT 1 FROM extents x WHERE x.object_id = e.object_id AND x.state = 'Active') " +
                "AND NOT EXISTS (SELECT 1 FROM entries c WHERE c.container_id = @cid AND c.parent_id = e.object_id AND NOT c.is_marker));"))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", path + "/"));
                return (bool)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!;
            }
        }

        /// <inheritdoc />
        public async Task<int> CountNewFoldersAsync(string containerId, string path, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (path == null) throw new ArgumentNullException(nameof(path));
            if (path.IndexOf('/') < 0) return 0;
            // Entries made in one transaction have the same time, so a folder with the name's time was made for it.
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "WITH RECURSIVE up(parent_id, created_utc, depth) AS (" +
                "SELECT e.parent_id, e.created_utc, 0 FROM entries e WHERE e.entry_id = COALESCE(pepperx_entry_at(@cid, @key), pepperx_entry_at(@cid, @key || '\\x2f'::bytea)) " +
                "UNION ALL SELECT p.parent_id, p.created_utc, up.depth + 1 FROM up JOIN entries p ON p.object_id = up.parent_id AND p.container_id = @cid " +
                "AND p.kind = 2 AND NOT p.is_marker WHERE p.created_utc = up.created_utc) SELECT COALESCE(max(depth), 0) FROM up;"))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.Add(PostgresqlKeys.Param("key", path));
                return Convert.ToInt32(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false), CultureInfo.InvariantCulture);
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


        #region Private-Methods

        // One function call. In a job's step it runs in a transaction that checks the job's lease (or saves its progress) before the commit.
        private async Task<object?> ScalarAsync(string sql, Action<NpgsqlCommand> bind, Func<NpgsqlConnection, NpgsqlTransaction, object?, CancellationToken, Task> fence, CancellationToken token)
        {
            if (Jobs.JobFence.Current == null)
            {
                await using (NpgsqlCommand cmd = _DataSource.CreateCommand(sql))
                {
                    bind(cmd);
                    return await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                }
            }
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                object? value;
                await using (NpgsqlCommand cmd = new NpgsqlCommand(sql, connection, tx))
                {
                    bind(cmd);
                    value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                }
                await fence(connection, tx, value, token).ConfigureAwait(false);
                await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
                return value;
            }
        }

        // The live names of a folder, those with a prefix when one is given; adds the parameters.
        private static string WhereNames(NpgsqlCommand cmd, string containerId, string path, string? prefix)
        {
            string where = "e.container_id = @cid AND e.parent_id = " + (path.Length == 0 ? _RootId : _FolderId) + " AND NOT e.is_marker" + _NotExpired;
            cmd.Parameters.AddWithValue("cid", containerId);
            if (path.Length > 0) cmd.Parameters.Add(PostgresqlKeys.Param("key", path));
            if (String.IsNullOrEmpty(prefix)) return where;
            where += " AND e.name >= @from";
            cmd.Parameters.Add(PostgresqlKeys.Param("from", prefix));
            // The first name after every name with the prefix: its last byte that can grow, one larger.
            byte[] end = RedisKeyCodec.Encode(prefix);
            int last = end.Length - 1;
            while (last >= 0 && end[last] == Byte.MaxValue) last--;
            if (last < 0) return where;
            end = end.AsSpan(0, last + 1).ToArray();
            end[last]++;
            cmd.Parameters.Add(new NpgsqlParameter("until", NpgsqlTypes.NpgsqlDbType.Bytea) { Value = end });
            return where + " AND e.name < @until";
        }

        private static FsRootAttributes ReadRoot(NpgsqlDataReader reader)
        {
            return new FsRootAttributes
            {
                Mode = reader.IsDBNull(0) ? null : reader.GetInt32(0),
                Uid = reader.IsDBNull(1) ? null : reader.GetInt64(1),
                Gid = reader.IsDBNull(2) ? null : reader.GetInt64(2),
                DosAttributes = reader.IsDBNull(3) ? null : reader.GetInt32(3),
                AccessedUtc = reader.IsDBNull(4) ? null : DateTime.SpecifyKind(reader.GetDateTime(4), DateTimeKind.Utc),
                ModifiedUtc = reader.IsDBNull(5) ? null : DateTime.SpecifyKind(reader.GetDateTime(5), DateTimeKind.Utc),
                ChangedUtc = reader.IsDBNull(6) ? null : DateTime.SpecifyKind(reader.GetDateTime(6), DateTimeKind.Utc),
                ChangeCounter = reader.GetInt64(7)
            };
        }

        private static DateTime Utc(DateTime value)
        {
            return value.Kind == DateTimeKind.Utc ? value : DateTime.SpecifyKind(value.ToUniversalTime(), DateTimeKind.Utc);
        }

        #endregion
    }
}
