namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Data;
    using System.Globalization;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Database.Postgresql.Queries;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Json;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.DataTypes.Search;
    using PepperX.Core.DataTypes.Search.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// The Durable engine's Query Engine host (M11E, D32). Definitions, aliases, synonyms, and dictionaries are rows
    /// (<see cref="SearchQueries"/>); every catalog change bumps the container's <c>search_catalog</c> version, which
    /// each command compares to reload a changed catalog. Each node keeps one in-memory index per definition and
    /// brings it up to date before every read from <c>search_changes</c>, which triggers on <c>extents</c> fill as
    /// the writing transaction commits (every protocol and path: hash and JSON writes, field and key expiry, rename, delete,
    /// type change, envelopes), so a search on any node sees every committed write. The first use of an index on a
    /// node (and a node idle longer than <see cref="ChangeRetentionSeconds"/>) loads it whole.
    /// <para>The triggers fire when the writing transaction commits, and log nothing while a container has no index. A writer that
    /// sees none takes a lock that <c>FT.CREATE</c> holds until it commits, and looks again. So a transaction that began before the
    /// index existed and commits after it logs its writes as any other, and <c>FT.CREATE</c> waits only for writers of its own
    /// container that are committing at that moment.</para>
    /// </summary>
    internal sealed class PostgresqlSearchOperations : SearchEngineBase
    {
        #region Internal-Members

        /// <summary>
        /// How long change-log rows are kept (seconds). A node whose index cache is older reloads the index whole.
        /// </summary>
        internal int ChangeRetentionSeconds
        {
            get => _ChangeRetentionSeconds;
            set => _ChangeRetentionSeconds = Math.Max(60, value);
        }

        #endregion

        #region Private-Members

        // Most connections one document load uses at once, and the fewest keys worth a connection of their own.
        private const int _LoadParallelism = 8;
        private const int _LoadChunkKeys = 100;

        private readonly PostgresqlDataTypeEngine _Engine;
        private readonly ConcurrentDictionary<string, SearchContainerState> _States = new ConcurrentDictionary<string, SearchContainerState>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, long> _Versions = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, SemaphoreSlim> _CatalogGates = new ConcurrentDictionary<string, SemaphoreSlim>(StringComparer.Ordinal);
        private const int _NestedLockTimeoutMs = 5000;
        private int _ChangeRetentionSeconds = 3600;
        private long _LastPruneTicks = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="engine">Engine.</param>
        internal PostgresqlSearchOperations(PostgresqlDataTypeEngine engine)
        {
            _Engine = engine ?? throw new ArgumentNullException(nameof(engine));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Drop a container's indexes in the transaction of a flush (<c>FLUSHDB</c>/<c>FLUSHALL</c>) that is a command of its own, before
        /// its keys are tombstoned (so the tombstones are not logged).
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="transaction">Transaction.</param>
        /// <param name="containerId">Container id.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal static async Task FlushAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string containerId, CancellationToken token)
        {
            int dropped;
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SearchQueries.HoldCreation + SearchQueries.DeleteContainerIndexes, connection, transaction))
            {
                cmd.Parameters.AddWithValue("c", containerId);
                dropped = await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }

            // No index can be created before this transaction ends. If there is none now, the tombstones that follow need no change log,
            // and are not even queued for it.
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SearchQueries.QuietContainer, connection, transaction))
            {
                cmd.Parameters.AddWithValue("c", containerId);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
            if (dropped > 0) await ForgetAsync(connection, transaction, containerId, token).ConfigureAwait(false);
        }

        /// <summary>
        /// The indexes that a flush inside <c>MULTI</c> or a script has to drop. It must not touch the catalog yet: the <c>FT.*</c>
        /// commands that follow in the same transaction use connections of their own and would wait for it until they time out.
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="transaction">Transaction.</param>
        /// <param name="containerId">Container id.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Index ids.</returns>
        internal static async Task<List<string>> IndexIdsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string containerId, CancellationToken token)
        {
            List<string> ids = new List<string>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SearchQueries.ListIndexIds, connection, transaction))
            {
                cmd.Parameters.AddWithValue("c", containerId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) ids.Add(reader.GetString(0));
                }
            }
            return ids;
        }

        /// <summary>
        /// Drop the indexes of a flush inside <c>MULTI</c> or a script, just before its transaction commits.
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="transaction">Transaction.</param>
        /// <param name="containerId">Container id.</param>
        /// <param name="ids">Index ids (<see cref="IndexIdsAsync"/>).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal static async Task DropFlushedAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string containerId, IReadOnlyCollection<string> ids, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SearchQueries.HoldCreation + SearchQueries.DeleteIndexes, connection, transaction))
            {
                cmd.Parameters.AddWithValue("c", containerId);
                cmd.Parameters.AddWithValue("ids", new List<string>(ids).ToArray());
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
            await ForgetAsync(connection, transaction, containerId, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Index summaries for REST (<c>GET /v1.0/containers/{c}/indexes</c>).
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>State.</returns>
        internal Task<SearchContainerState> CatalogAsync(DataTypeContext context, CancellationToken token)
        {
            return StateAsync(context, token);
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc/>
        protected override async Task<SearchContainerState> StateAsync(DataTypeContext context, CancellationToken token)
        {
            string cid = context.Container.Id;
            IReadOnlyCollection<string>? flushed = _Engine.AmbientSession?.TakeFlushedIndexes(cid);
            if (flushed != null) await DropNowAsync(cid, flushed, token).ConfigureAwait(false);
            SearchContainerState state = _States.GetOrAdd(cid, id => new SearchContainerState(id));
            long version;
            await using (NpgsqlConnection conn = await _Engine.Pg.DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                version = await CatalogVersionAsync(conn, null, cid, token).ConfigureAwait(false);
                long cached;
                if (_Versions.TryGetValue(cid, out cached) && cached == version) return state;
                SemaphoreSlim gate = _CatalogGates.GetOrAdd(cid, id => new SemaphoreSlim(1, 1));
                await gate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    if (_Versions.TryGetValue(cid, out cached) && cached == version) return state;
                    await ReloadCatalogAsync(conn, state, token).ConfigureAwait(false);
                    _Versions[cid] = version;
                }
                finally
                {
                    gate.Release();
                }
            }
            return state;
        }

        /// <inheritdoc/>
        protected override async Task PrepareAsync(DataTypeContext context, SearchContainerState state, SearchIndexHandle handle, CancellationToken token)
        {
            await handle.SyncGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                bool stale = handle.Loaded && DateTime.UtcNow - handle.LastSyncUtc > TimeSpan.FromSeconds(_ChangeRetentionSeconds / 2.0);
                if (!handle.Loaded || stale)
                {
                    if (stale) handle.Reset(handle.Definition);
                    await FullLoadAsync(state.ContainerId, handle, token).ConfigureAwait(false);
                }
                else
                {
                    await SyncAsync(state.ContainerId, handle, token).ConfigureAwait(false);
                }
            }
            finally
            {
                handle.SyncGate.Release();
            }
            await PruneAsync(token).ConfigureAwait(false);
        }

        /// <inheritdoc/>
        protected override Task<Dictionary<string, SearchLoadedDocument>> LoadAsync(DataTypeContext context, IReadOnlyList<string> keys, CancellationToken token)
        {
            return LoadChunkedAsync(context.Container.Id, keys, null, token);
        }

        /// <inheritdoc/>
        protected override Task<Dictionary<string, SearchLoadedDocument>> LoadAsync(DataTypeContext context, IReadOnlyList<string> keys, HashSet<string>? hashFields, CancellationToken token)
        {
            return LoadChunkedAsync(context.Container.Id, keys, hashFields, token);
        }

        /// <summary>
        /// Load documents, splitting a large set of keys over up to <see cref="_LoadParallelism"/> connections. Each
        /// document costs PostgreSQL a few random index and heap pages whichever way it is read (1,000 documents of
        /// a 1,000,000-document index took about 12 ms warm in two statements on one connection, more when the pages
        /// are not in shared buffers), so the chunks run at once to cut the latency of an aggregate or a large page.
        /// </summary>
        private async Task<Dictionary<string, SearchLoadedDocument>> LoadChunkedAsync(string containerId, IReadOnlyList<string> keys, HashSet<string>? hashFields, CancellationToken token)
        {
            int chunks = Math.Min(_LoadParallelism, (keys.Count + _LoadChunkKeys - 1) / _LoadChunkKeys);
            if (chunks <= 1) return await LoadOnConnectionAsync(containerId, keys, hashFields, token).ConfigureAwait(false);

            int per = (keys.Count + chunks - 1) / chunks;
            List<Task<Dictionary<string, SearchLoadedDocument>>> tasks = new List<Task<Dictionary<string, SearchLoadedDocument>>>(chunks);
            for (int start = 0; start < keys.Count; start += per)
            {
                int count = Math.Min(per, keys.Count - start);
                List<string> slice = new List<string>(count);
                for (int i = start; i < start + count; i++) slice.Add(keys[i]);
                tasks.Add(LoadOnConnectionAsync(containerId, slice, hashFields, token));
            }
            await Task.WhenAll(tasks).ConfigureAwait(false);

            Dictionary<string, SearchLoadedDocument> docs = new Dictionary<string, SearchLoadedDocument>(keys.Count, StringComparer.Ordinal);
            foreach (Task<Dictionary<string, SearchLoadedDocument>> task in tasks)
            {
                foreach (KeyValuePair<string, SearchLoadedDocument> pair in task.Result) docs[pair.Key] = pair.Value;
            }
            return docs;
        }

        private async Task<Dictionary<string, SearchLoadedDocument>> LoadOnConnectionAsync(string containerId, IReadOnlyList<string> keys, HashSet<string>? hashFields, CancellationToken token)
        {
            await using (NpgsqlConnection conn = await _Engine.Pg.DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                return await LoadRowsAsync(conn, null, containerId, keys, token, hashFields, true).ConfigureAwait(false);
            }
        }

        /// <inheritdoc/>
        protected override async Task CreatedAsync(DataTypeContext context, SearchContainerState state, SearchIndexHandle handle, CancellationToken token)
        {
            handle.StorageId = Guid.NewGuid().ToString("N");
            handle.Version = 1;
            handle.ReportsFailingNow = true;
            SearchIndexDefinition def = handle.Definition;
            ValueTypeEnum type = def.Target == SearchIndexTargetEnum.Json ? ValueTypeEnum.Json : ValueTypeEnum.Hash;
            byte[][] prefixes = new byte[def.Prefixes.Count][];
            byte[]?[] highs = new byte[]?[prefixes.Length];
            for (int i = 0; i < prefixes.Length; i++)
            {
                prefixes[i] = PostgresqlKeys.PrefixLow(def.Prefixes[i]);
                highs[i] = PostgresqlKeys.PrefixHigh(prefixes[i]);
            }
            await using (NpgsqlConnection conn = await _Engine.Pg.DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                await using (NpgsqlTransaction tx = await BeginCatalogAsync(conn, state.ContainerId, token).ConfigureAwait(false))
                {
                    try
                    {
                        await using (NpgsqlCommand cmd = new NpgsqlCommand(SearchQueries.LockCreation, conn, tx))
                        {
                            cmd.Parameters.AddWithValue("c", state.ContainerId);
                            await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                        }
                        await using (NpgsqlCommand cmd = new NpgsqlCommand(SearchQueries.InsertIndex, conn, tx))
                        {
                            cmd.Parameters.AddWithValue("id", handle.StorageId);
                            cmd.Parameters.AddWithValue("c", state.ContainerId);
                            cmd.Parameters.AddWithValue("name", handle.Name);
                            cmd.Parameters.AddWithValue("def", DefinitionJson(handle));
                            cmd.Parameters.AddWithValue("t", (short)type);
                            cmd.Parameters.Add(new NpgsqlParameter("p", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = prefixes });
                            cmd.Parameters.Add(new NpgsqlParameter("lo", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = prefixes });
                            cmd.Parameters.Add(new NpgsqlParameter("hi", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = highs });
                            cmd.Parameters.AddWithValue("skip", def.SkipInitialScan);
                            await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                        }
                        long version = await BumpAsync(conn, tx, state.ContainerId, token).ConfigureAwait(false);
                        await using (NpgsqlCommand cmd = new NpgsqlCommand(SearchQueries.SetCreatedVersion, conn, tx))
                        {
                            cmd.Parameters.AddWithValue("id", handle.StorageId);
                            cmd.Parameters.AddWithValue("v", version);
                            await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                        }
                        handle.CreatedVersion = version;
                        await tx.CommitAsync(token).ConfigureAwait(false);
                    }
                    catch (PostgresException ex) when (ex.SqlState == "23505")
                    {
                        handle.StorageId = String.Empty;
                        throw new CommandException(SearchSchemaParser.IndexExistsError);
                    }
                    catch (PostgresException ex) when (ex.SqlState == "23503")
                    {
                        handle.StorageId = String.Empty;
                        throw new ContainerNotFoundException(context.Container.Name);
                    }
                }
            }
            await handle.SyncGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await FullLoadAsync(state.ContainerId, handle, token).ConfigureAwait(false);
            }
            finally
            {
                handle.SyncGate.Release();
            }
        }

        /// <inheritdoc/>
        protected override async Task AlteredAsync(DataTypeContext context, SearchContainerState state, SearchIndexHandle handle, List<string> order, CancellationToken token)
        {
            handle.Version++;
            await PersistDefinitionAsync(state.ContainerId, handle, token).ConfigureAwait(false);
            await ReloadHandleAsync(state.ContainerId, handle, token).ConfigureAwait(false);
        }

        /// <inheritdoc/>
        protected override async Task DiscardedAsync(DataTypeContext context, SearchContainerState state, SearchIndexHandle handle)
        {
            if (String.IsNullOrEmpty(handle.StorageId)) return;
            try
            {
                // Its definition is committed before the documents are read, and other nodes would load it.
                await DroppedAsync(context, state, handle, new List<string>(), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is NpgsqlException || ex is TimeoutException)
            {
                // The caller gets the first error.
            }
        }

        /// <inheritdoc/>
        protected override async Task DroppedAsync(DataTypeContext context, SearchContainerState state, SearchIndexHandle handle, List<string> documentKeys, CancellationToken token)
        {
            await using (NpgsqlConnection conn = await _Engine.Pg.DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                await using (NpgsqlTransaction tx = await BeginCatalogAsync(conn, state.ContainerId, token).ConfigureAwait(false))
                {
                    await using (NpgsqlCommand cmd = new NpgsqlCommand(SearchQueries.DeleteIndex, conn, tx))
                    {
                        cmd.Parameters.AddWithValue("id", handle.StorageId);
                        await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }
                    await using (NpgsqlCommand cmd = new NpgsqlCommand(SearchQueries.DeleteContainerChanges, conn, tx))
                    {
                        cmd.Parameters.AddWithValue("c", state.ContainerId);
                        await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }
                    await BumpAsync(conn, tx, state.ContainerId, token).ConfigureAwait(false);
                    await tx.CommitAsync(token).ConfigureAwait(false);
                }
            }
            for (int i = 0; i < documentKeys.Count; i += LoadBatchSize)
            {
                List<string> batch = new List<string>();
                for (int j = i; j < documentKeys.Count && j < i + LoadBatchSize; j++) batch.Add(documentKeys[j]);
                await _Engine.RunAsync(context, batch, async s =>
                {
                    foreach (string key in batch) await s.DeleteKeyAsync(context.Container, key, true, token).ConfigureAwait(false);
                    return 0;
                }, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc/>
        protected override async Task AliasesChangedAsync(DataTypeContext context, SearchContainerState state, string alias, SearchIndexHandle? target, CancellationToken token)
        {
            // Only this alias changes, in the rows: a catalog reload on this node between the change in memory and this write must not
            // take another alias, or this one, away.
            await using (NpgsqlConnection conn = await _Engine.Pg.DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                await using (NpgsqlTransaction tx = await BeginCatalogAsync(conn, state.ContainerId, token).ConfigureAwait(false))
                {
                    await using (NpgsqlCommand cmd = new NpgsqlCommand(SearchQueries.RemoveAlias, conn, tx))
                    {
                        cmd.Parameters.AddWithValue("c", state.ContainerId);
                        cmd.Parameters.AddWithValue("a", alias);
                        await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }
                    if (target != null)
                    {
                        await using (NpgsqlCommand cmd = new NpgsqlCommand(SearchQueries.AddAlias, conn, tx))
                        {
                            cmd.Parameters.AddWithValue("id", target.StorageId);
                            cmd.Parameters.AddWithValue("a", alias);
                            await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                        }
                    }
                    await BumpAsync(conn, tx, state.ContainerId, token).ConfigureAwait(false);
                    await tx.CommitAsync(token).ConfigureAwait(false);
                }
            }
        }

        /// <inheritdoc/>
        protected override async Task SynonymsChangedAsync(DataTypeContext context, SearchContainerState state, SearchIndexHandle handle, string groupId, List<string> terms, bool skipScan, CancellationToken token)
        {
            handle.Version++;
            await using (NpgsqlConnection conn = await _Engine.Pg.DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                await using (NpgsqlTransaction tx = await BeginCatalogAsync(conn, state.ContainerId, token).ConfigureAwait(false))
                {
                    foreach (string term in terms)
                    {
                        await using (NpgsqlCommand cmd = new NpgsqlCommand(SearchQueries.InsertSynonym, conn, tx))
                        {
                            cmd.Parameters.AddWithValue("id", handle.StorageId);
                            cmd.Parameters.AddWithValue("g", groupId);
                            cmd.Parameters.AddWithValue("t", SearchText.ToLower(term));
                            await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                        }
                    }
                    await using (NpgsqlCommand cmd = new NpgsqlCommand(SearchQueries.UpdateDefinition, conn, tx))
                    {
                        cmd.Parameters.AddWithValue("id", handle.StorageId);
                        cmd.Parameters.AddWithValue("def", DefinitionJson(handle));
                        await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }
                    await BumpAsync(conn, tx, state.ContainerId, token).ConfigureAwait(false);
                    await tx.CommitAsync(token).ConfigureAwait(false);
                }
            }
            if (!skipScan) await ReloadHandleAsync(state.ContainerId, handle, token).ConfigureAwait(false);
        }

        /// <inheritdoc/>
        protected override async Task DictionaryChangedAsync(DataTypeContext context, SearchContainerState state, string dictionary, List<string> added, List<string> removed, CancellationToken token)
        {
            await using (NpgsqlConnection conn = await _Engine.Pg.DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                await using (NpgsqlTransaction tx = await BeginCatalogAsync(conn, state.ContainerId, token).ConfigureAwait(false))
                {
                    foreach (string term in added)
                    {
                        await using (NpgsqlCommand cmd = new NpgsqlCommand(SearchQueries.InsertDictionaryTerm, conn, tx))
                        {
                            cmd.Parameters.AddWithValue("c", state.ContainerId);
                            cmd.Parameters.AddWithValue("d", dictionary);
                            cmd.Parameters.AddWithValue("t", term);
                            await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                        }
                    }
                    foreach (string term in removed)
                    {
                        await using (NpgsqlCommand cmd = new NpgsqlCommand(SearchQueries.DeleteDictionaryTerm, conn, tx))
                        {
                            cmd.Parameters.AddWithValue("c", state.ContainerId);
                            cmd.Parameters.AddWithValue("d", dictionary);
                            cmd.Parameters.AddWithValue("t", term);
                            await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                        }
                    }
                    await BumpAsync(conn, tx, state.ContainerId, token).ConfigureAwait(false);
                    await tx.CommitAsync(token).ConfigureAwait(false);
                }
            }
        }

        /// <inheritdoc/>
        protected override async Task CountersAsync(SearchContainerState state, SearchIndexHandle handle, CancellationToken token)
        {
            await using (NpgsqlConnection conn = await _Engine.Pg.DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand(SearchQueries.DocumentIds, conn))
                {
                    cmd.Parameters.AddWithValue("id", handle.StorageId);
                    object? ids = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                    handle.SharedMaxDocId = ids == null || ids is DBNull ? -1 : Convert.ToInt64(ids, CultureInfo.InvariantCulture);
                }
            }
        }

        #endregion

        #region Private-Methods-Catalog

        // FT.* commands commit their catalog changes at once, on a connection of their own, also inside MULTI and scripts. PostgreSQL cannot
        // see that the transaction around them waits for this one, so a wait for someone who waits for that transaction would never be
        // found to be a deadlock. It ends after a while instead, and the whole transaction runs again (IsTransient).
        private async Task<NpgsqlTransaction> BeginCatalogAsync(NpgsqlConnection conn, string cid, CancellationToken token)
        {
            NpgsqlTransaction tx = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted, token).ConfigureAwait(false);
            if (_Engine.AmbientSession == null) return tx;

            // The command has changed the catalog in memory already. If it fails here, the next one must read the catalog again.
            long version;
            _Versions.TryRemove(cid, out version);
            try
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand("SET LOCAL lock_timeout = " + _NestedLockTimeoutMs.ToString(CultureInfo.InvariantCulture) + ";", conn, tx))
                {
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
                return tx;
            }
            catch (Exception)
            {
                await tx.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        // An FT.* command after FLUSHDB in the same transaction must not find the indexes of before. Like every FT.* command, this
        // stays also when the transaction is undone later.
        private async Task DropNowAsync(string cid, IReadOnlyCollection<string> ids, CancellationToken token)
        {
            await using (NpgsqlConnection conn = await _Engine.Pg.DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                await using (NpgsqlTransaction tx = await BeginCatalogAsync(conn, cid, token).ConfigureAwait(false))
                {
                    await using (NpgsqlCommand cmd = new NpgsqlCommand(SearchQueries.DeleteIndexes, conn, tx))
                    {
                        cmd.Parameters.AddWithValue("ids", new List<string>(ids).ToArray());
                        await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }
                    await BumpAsync(conn, tx, cid, token).ConfigureAwait(false);
                    await tx.CommitAsync(token).ConfigureAwait(false);
                }
            }
        }

        // After a flush has dropped indexes.
        private static async Task ForgetAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string cid, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SearchQueries.DeleteContainerChanges, conn, tx))
            {
                cmd.Parameters.AddWithValue("c", cid);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
            await BumpAsync(conn, tx, cid, token).ConfigureAwait(false);
        }

        private static async Task<long> CatalogVersionAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string cid, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SearchQueries.CatalogVersion, conn, tx))
            {
                cmd.Parameters.AddWithValue("c", cid);
                object? v = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return v == null || v is DBNull ? 0 : Convert.ToInt64(v, CultureInfo.InvariantCulture);
            }
        }

        private static async Task<long> BumpAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string cid, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SearchQueries.BumpCatalog, conn, tx))
            {
                cmd.Parameters.AddWithValue("c", cid);
                return (long)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!;
            }
        }

        private async Task PersistDefinitionAsync(string cid, SearchIndexHandle handle, CancellationToken token)
        {
            await using (NpgsqlConnection conn = await _Engine.Pg.DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                await using (NpgsqlTransaction tx = await BeginCatalogAsync(conn, cid, token).ConfigureAwait(false))
                {
                    await using (NpgsqlCommand cmd = new NpgsqlCommand(SearchQueries.UpdateDefinition, conn, tx))
                    {
                        cmd.Parameters.AddWithValue("id", handle.StorageId);
                        cmd.Parameters.AddWithValue("def", DefinitionJson(handle));
                        await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }
                    await BumpAsync(conn, tx, cid, token).ConfigureAwait(false);
                    await tx.CommitAsync(token).ConfigureAwait(false);
                }
            }
        }

        private async Task ReloadHandleAsync(string cid, SearchIndexHandle handle, CancellationToken token)
        {
            await handle.SyncGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                handle.Reset(handle.Definition);
                handle.Loaded = false;
                await FullLoadAsync(cid, handle, token).ConfigureAwait(false);
            }
            finally
            {
                handle.SyncGate.Release();
            }
        }

        private static string DefinitionJson(SearchIndexHandle handle)
        {
            using (System.IO.MemoryStream ms = new System.IO.MemoryStream())
            {
                using (Utf8JsonWriter w = new Utf8JsonWriter(ms))
                {
                    w.WriteStartObject();
                    w.WriteNumber("version", handle.Version);
                    w.WriteStartArray("args");
                    foreach (byte[] a in handle.CreateArguments) w.WriteStringValue(Convert.ToBase64String(a));
                    w.WriteEndArray();
                    w.WriteStartArray("alters");
                    foreach (List<byte[]> alter in handle.AlterArguments)
                    {
                        w.WriteStartArray();
                        foreach (byte[] a in alter) w.WriteStringValue(Convert.ToBase64String(a));
                        w.WriteEndArray();
                    }
                    w.WriteEndArray();
                    w.WriteEndObject();
                }
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        private static CommandArguments Arguments(List<byte[]> args)
        {
            List<ReadOnlyMemory<byte>> list = new List<ReadOnlyMemory<byte>>(args.Count);
            foreach (byte[] a in args) list.Add(a);
            return new CommandArguments(list);
        }

        private static SearchIndexHandle? ParseHandle(string id, string name, string definitionJson)
        {
            using (JsonDocument doc = JsonDocument.Parse(definitionJson))
            {
                JsonElement root = doc.RootElement;
                List<byte[]> args = new List<byte[]>();
                foreach (JsonElement e in root.GetProperty("args").EnumerateArray()) args.Add(Convert.FromBase64String(e.GetString() ?? String.Empty));
                SearchIndexDefinition def;
                try
                {
                    def = SearchSchemaParser.ParseCreate(Arguments(args));
                }
                catch (CommandException)
                {
                    return null;
                }
                List<List<byte[]>> alters = new List<List<byte[]>>();
                JsonElement altersElement;
                if (root.TryGetProperty("alters", out altersElement))
                {
                    foreach (JsonElement alter in altersElement.EnumerateArray())
                    {
                        List<byte[]> a = new List<byte[]>();
                        foreach (JsonElement e in alter.EnumerateArray()) a.Add(Convert.FromBase64String(e.GetString() ?? String.Empty));
                        try
                        {
                            def = SearchSchemaParser.ParseAlter(def, Arguments(a));
                        }
                        catch (CommandException)
                        {
                            // An alter that no longer parses is skipped; the rest of the definition stands.
                        }
                        alters.Add(a);
                    }
                }
                SearchIndexHandle handle = new SearchIndexHandle(name, def, args);
                handle.AlterArguments.AddRange(alters);
                handle.StorageId = id;
                JsonElement version;
                handle.Version = root.TryGetProperty("version", out version) ? version.GetInt64() : 1;
                handle.ReportsFailingNow = true;
                return handle;
            }
        }

        private async Task ReloadCatalogAsync(NpgsqlConnection conn, SearchContainerState state, CancellationToken token)
        {
            List<string[]> rows = new List<string[]>();
            Dictionary<string, string[]> aliasesById = new Dictionary<string, string[]>(StringComparer.Ordinal);
            Dictionary<string, long?> createdVersions = new Dictionary<string, long?>(StringComparer.Ordinal);
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SearchQueries.ListIndexes, conn))
            {
                cmd.Parameters.AddWithValue("c", state.ContainerId);
                await using (NpgsqlDataReader r = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await r.ReadAsync(token).ConfigureAwait(false))
                    {
                        string id = r.GetString(0);
                        rows.Add(new string[] { id, r.GetString(1), r.GetString(2) });
                        aliasesById[id] = r.IsDBNull(3) ? Array.Empty<string>() : r.GetFieldValue<string[]>(3);
                        createdVersions[id] = r.IsDBNull(4) ? null : r.GetInt64(4);
                    }
                }
            }
            Dictionary<string, SearchSynonymMap> synonyms = new Dictionary<string, SearchSynonymMap>(StringComparer.Ordinal);
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SearchQueries.ListSynonyms, conn))
            {
                cmd.Parameters.AddWithValue("c", state.ContainerId);
                await using (NpgsqlDataReader r = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await r.ReadAsync(token).ConfigureAwait(false))
                    {
                        string id = r.GetString(0);
                        SearchSynonymMap? map;
                        if (!synonyms.TryGetValue(id, out map))
                        {
                            map = new SearchSynonymMap();
                            synonyms[id] = map;
                        }
                        map.Add(r.GetString(1), new string[] { r.GetString(2) });
                    }
                }
            }
            Dictionary<string, SortedSet<string>> dictionaries = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SearchQueries.ListDictionaries, conn))
            {
                cmd.Parameters.AddWithValue("c", state.ContainerId);
                await using (NpgsqlDataReader r = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await r.ReadAsync(token).ConfigureAwait(false))
                    {
                        string d = r.GetString(0);
                        SortedSet<string>? set;
                        if (!dictionaries.TryGetValue(d, out set))
                        {
                            set = new SortedSet<string>(StringComparer.Ordinal);
                            dictionaries[d] = set;
                        }
                        set.Add(r.GetString(1));
                    }
                }
            }

            Dictionary<string, SearchIndexHandle> existing = new Dictionary<string, SearchIndexHandle>(StringComparer.Ordinal);
            foreach (SearchIndexHandle h in state.Handles()) existing[h.StorageId] = h;
            List<SearchIndexHandle> next = new List<SearchIndexHandle>();
            foreach (string[] row in rows)
            {
                SearchIndexHandle? parsed = ParseHandle(row[0], row[1], row[2]);
                if (parsed == null) continue;
                parsed.CreatedVersion = createdVersions[row[0]];
                SearchIndexHandle? keep;
                if (existing.TryGetValue(row[0], out keep) && keep.Version == parsed.Version)
                {
                    next.Add(keep);
                    existing.Remove(row[0]);
                    continue;
                }
                SearchSynonymMap? map;
                if (synonyms.TryGetValue(row[0], out map)) parsed.SetSynonyms(map);
                next.Add(parsed);
            }
            lock (state.Sync)
            {
                state.ClearLocked();
                foreach (SearchIndexHandle h in next)
                {
                    h.Aliases.Clear();
                    state.AddLocked(h);
                }
                foreach (SearchIndexHandle h in next)
                {
                    string[]? aliases;
                    if (!aliasesById.TryGetValue(h.StorageId, out aliases)) continue;
                    foreach (string a in aliases) state.SetAliasLocked(a, h);
                }
                state.ReplaceDictionariesLocked(dictionaries);
            }
            foreach (SearchIndexHandle gone in existing.Values)
            {
                gone.CancelBuild();
                state.Cursors.DropIndex(gone.Name);
            }
        }

        #endregion

        #region Private-Methods-Sync

        // Reads every key the index covers (with SKIPINITIALSCAN: those a write after its creation indexed). The snapshot of the read is
        // where synchronization goes on from, so each change after it is applied once.
        private async Task FullLoadAsync(string cid, SearchIndexHandle handle, CancellationToken token)
        {
            ValueTypeEnum type = handle.Definition.Target == SearchIndexTargetEnum.Json ? ValueTypeEnum.Json : ValueTypeEnum.Hash;
            bool since = handle.Definition.SkipInitialScan && handle.CreatedVersion.HasValue;
            List<string> keys = new List<string>();
            string snapshot;
            await using (NpgsqlConnection conn = await _Engine.Pg.DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                // F25: the index reads stored keys; a move's rename job runs to the end first, and its rewrites are changes the
                // snapshot below takes in.
                await PostgresqlRenameCatchUp.EnsureAsync(conn, null, cid, null, null, token).ConfigureAwait(false);
                await using (NpgsqlTransaction tx = await conn.BeginTransactionAsync(IsolationLevel.RepeatableRead, token).ConfigureAwait(false))
                {
                    snapshot = (await SnapshotAsync(conn, tx, token).ConfigureAwait(false)).Key;
                    List<string> prefixes = new List<string>(handle.Definition.Prefixes);
                    if (prefixes.Count == 0) prefixes.Add(String.Empty);
                    HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (string prefix in prefixes)
                    {
                        await using (NpgsqlCommand cmd = new NpgsqlCommand(since ? SearchQueries.ScanKeysSince : SearchQueries.ScanKeys, conn, tx))
                        {
                            cmd.Parameters.AddWithValue("c", cid);
                            cmd.Parameters.AddWithValue("t", (short)type);
                            byte[] low = PostgresqlKeys.PrefixLow(prefix);
                            cmd.Parameters.Add(PostgresqlKeys.Bytes("lo", low));
                            cmd.Parameters.Add(PostgresqlKeys.Bytes("hi", PostgresqlKeys.PrefixHigh(low)));
                            if (since) cmd.Parameters.AddWithValue("x", handle.CreatedVersion!.Value);
                            await using (NpgsqlDataReader r = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                            {
                                while (await r.ReadAsync(token).ConfigureAwait(false))
                                {
                                    string key = PostgresqlKeys.Read(r, 1);
                                    if (seen.Add(key)) keys.Add(key);
                                }
                            }
                        }
                    }
                    if (keys.Count <= SynchronousBuildThreshold)
                    {
                        long generation = handle.BeginBuild(keys.Count);
                        await IndexKeysAsync(conn, tx, cid, handle, keys, generation, token).ConfigureAwait(false);
                        handle.EndBuild(generation);
                        await tx.CommitAsync(token).ConfigureAwait(false);
                        handle.SyncedSnapshot = snapshot;
                        handle.Loaded = true;
                        handle.LastSyncUtc = DateTime.UtcNow;
                        return;
                    }
                    await tx.CommitAsync(token).ConfigureAwait(false);
                }
            }
            long gen = handle.BeginBuild(keys.Count);
            handle.LoadTouched = new HashSet<string>(StringComparer.Ordinal);
            handle.SyncedSnapshot = snapshot;
            handle.Loaded = true;
            handle.LastSyncUtc = DateTime.UtcNow;
            // It goes on after the command: the limits of the command, or of its script, must not stop it halfway.
            using (ExecutionContext.SuppressFlow())
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await using (NpgsqlConnection conn = await _Engine.Pg.DataSource.OpenConnectionAsync(CancellationToken.None).ConfigureAwait(false))
                        {
                            await IndexKeysAsync(conn, null, cid, handle, keys, gen, CancellationToken.None).ConfigureAwait(false);
                        }
                    }
                    catch (Exception)
                    {
                        // A failed background load leaves the index partial; the next stale check reloads it.
                    }
                    finally
                    {
                        handle.EndBuild(gen);
                        lock (handle) handle.LoadTouched = null;
                    }
                });
            }
        }

        // The snapshot of the transaction (text) and its time in Unix milliseconds, which its reads filter expired keys and fields with.
        private static async Task<KeyValuePair<string, long>> SnapshotAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SearchQueries.Snapshot, conn, tx))
            {
                await using (NpgsqlDataReader r = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    await r.ReadAsync(token).ConfigureAwait(false);
                    return new KeyValuePair<string, long>(r.GetString(0), r.GetInt64(1));
                }
            }
        }

        private async Task IndexKeysAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string cid, SearchIndexHandle handle, List<string> keys, long generation, CancellationToken token)
        {
            for (int i = 0; i < keys.Count; i += LoadBatchSize)
            {
                if (handle.Generation != generation) return;
                List<string> batch = new List<string>();
                for (int j = i; j < keys.Count && j < i + LoadBatchSize; j++) batch.Add(keys[j]);
                Dictionary<string, SearchLoadedDocument> docs = await LoadRowsAsync(conn, tx, cid, batch, token).ConfigureAwait(false);
                foreach (string key in batch)
                {
                    token.ThrowIfCancellationRequested();
                    SearchLoadedDocument? doc;
                    if (!docs.TryGetValue(key, out doc)) continue;
                    HashSet<string>? touched;
                    lock (handle) touched = handle.LoadTouched;
                    if (touched == null)
                    {
                        ApplyDocument(handle, key, doc);
                        continue;
                    }

                    // One step, or a search could take in a newer document between the look and the change, and lose it.
                    lock (touched)
                    {
                        if (!touched.Contains(key)) ApplyDocument(handle, key, doc);
                    }
                }
                handle.Progress(generation, batch.Count);
            }
        }

        // Applies the keys whose change was not visible in the last snapshot, and those whose expiry is due, as of a new snapshot.
        private async Task SyncAsync(string cid, SearchIndexHandle handle, CancellationToken token)
        {
            await using (NpgsqlConnection conn = await _Engine.Pg.DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                await PostgresqlRenameCatchUp.EnsureAsync(conn, null, cid, null, null, token).ConfigureAwait(false);
                await using (NpgsqlTransaction tx = await conn.BeginTransactionAsync(IsolationLevel.RepeatableRead, token).ConfigureAwait(false))
                {
                    KeyValuePair<string, long> now = await SnapshotAsync(conn, tx, token).ConfigureAwait(false);
                    List<string> changed = new List<string>();
                    HashSet<string> listed = new HashSet<string>(StringComparer.Ordinal);
                    HashSet<string> outside = new HashSet<string>(StringComparer.Ordinal);
                    bool since = handle.Definition.SkipInitialScan && handle.CreatedVersion.HasValue;
                    await using (NpgsqlCommand cmd = new NpgsqlCommand(SearchQueries.ChangesSince, conn, tx))
                    {
                        cmd.Parameters.AddWithValue("c", cid);
                        cmd.Parameters.AddWithValue("x", handle.SyncedSnapshot);
                        cmd.Parameters.Add(new NpgsqlParameter("cs", NpgsqlDbType.Bigint) { Value = since ? handle.CreatedVersion!.Value : DBNull.Value });
                        await using (NpgsqlDataReader r = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                        {
                            while (await r.ReadAsync(token).ConfigureAwait(false))
                            {
                                string key = PostgresqlKeys.Read(r, 0);
                                if (!handle.CoversKey(key) || !listed.Add(key)) continue;
                                changed.Add(key);

                                // An index created with SKIPINITIALSCAN holds a key only once a write after its creation indexed it.
                                if (!r.GetBoolean(1)) outside.Add(key);
                            }
                        }
                    }
                    foreach (string key in handle.DueKeys(now.Value)) if (listed.Add(key)) changed.Add(key);
                    if (changed.Count > 0)
                    {
                        HashSet<string>? touched;
                        lock (handle) touched = handle.LoadTouched;
                        if (touched != null)
                        {
                            lock (touched)
                            {
                                foreach (string key in changed) touched.Add(key);
                            }
                        }
                        for (int i = 0; i < changed.Count; i += LoadBatchSize)
                        {
                            List<string> batch = new List<string>();
                            for (int j = i; j < changed.Count && j < i + LoadBatchSize; j++) batch.Add(changed[j]);
                            Dictionary<string, SearchLoadedDocument> docs = await LoadRowsAsync(conn, tx, cid, batch, token).ConfigureAwait(false);
                            foreach (string key in batch)
                            {
                                token.ThrowIfCancellationRequested();
                                SearchLoadedDocument? doc;
                                docs.TryGetValue(key, out doc);
                                ApplyDocument(handle, key, outside.Contains(key) ? null : doc);
                            }
                        }
                    }
                    await tx.CommitAsync(token).ConfigureAwait(false);
                    handle.SyncedSnapshot = now.Key;
                    handle.LastSyncUtc = DateTime.UtcNow;
                }
            }
        }

        private async Task PruneAsync(CancellationToken token)
        {
            long now = DateTime.UtcNow.Ticks;
            long last = Interlocked.Read(ref _LastPruneTicks);
            if (now - last < TimeSpan.FromSeconds(60).Ticks) return;
            if (Interlocked.CompareExchange(ref _LastPruneTicks, now, last) != last) return;
            try
            {
                await using (NpgsqlConnection conn = await _Engine.Pg.DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
                {
                    await using (NpgsqlCommand cmd = new NpgsqlCommand(SearchQueries.PruneChanges, conn))
                    {
                        cmd.Parameters.AddWithValue("s", (double)_ChangeRetentionSeconds);
                        await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }
                }
            }
            catch (PostgresException)
            {
                // Pruning is housekeeping; the next window retries.
            }
        }

        private static async Task<Dictionary<string, SearchLoadedDocument>> LoadRowsAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string cid, IReadOnlyList<string> keys, CancellationToken token, HashSet<string>? hashFields = null, bool isQuery = false)
        {
            Dictionary<string, SearchLoadedDocument> docs = new Dictionary<string, SearchLoadedDocument>(StringComparer.Ordinal);
            if (keys.Count == 0) return docs;
            Dictionary<string, SearchLoadedDocument> byId = new Dictionary<string, SearchLoadedDocument>(StringComparer.Ordinal);
            List<string> hashIds = new List<string>();
            List<string> jsonIds = new List<string>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SearchQueries.RowsForKeys, conn, tx))
            {
                cmd.Parameters.AddWithValue("c", cid);
                cmd.Parameters.Add(PostgresqlKeys.Array("keys", keys));
                await using (NpgsqlDataReader r = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await r.ReadAsync(token).ConfigureAwait(false))
                    {
                        string id = r.GetString(0);
                        string key = PostgresqlKeys.Read(r, 1);
                        ValueTypeEnum type = (ValueTypeEnum)r.GetInt16(2);
                        if (type != ValueTypeEnum.Hash && type != ValueTypeEnum.Json) continue;
                        SearchLoadedDocument doc = new SearchLoadedDocument(key, type);
                        doc.ExpiresMs = r.IsDBNull(3) ? 0 : r.GetInt64(3);
                        byId[id] = doc;
                        docs[key] = doc;
                        if (type == ValueTypeEnum.Hash) hashIds.Add(id);
                        else jsonIds.Add(id);
                    }
                }
            }
            if (hashIds.Count > 0)
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand(hashFields != null ? SearchQueries.HashFieldSubset : SearchQueries.HashFields, conn, tx))
                {
                    cmd.Parameters.AddWithValue("ids", hashIds.ToArray());
                    if (hashFields != null)
                    {
                        byte[][] names = new byte[hashFields.Count][];
                        int n = 0;
                        foreach (string f in hashFields) names[n++] = System.Text.Encoding.UTF8.GetBytes(f);
                        cmd.Parameters.AddWithValue("fields", names);
                    }
                    await using (NpgsqlDataReader r = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await r.ReadAsync(token).ConfigureAwait(false))
                        {
                            SearchLoadedDocument doc = byId[r.GetString(0)];
                            doc.Fields.Add(new KeyValuePair<byte[], byte[]>(isQuery ? r.GetHeldBytes(1) : r.GetFieldValue<byte[]>(1), isQuery ? r.GetHeldBytes(2) : r.GetFieldValue<byte[]>(2)));
                            if (!r.IsDBNull(3))
                            {
                                long at = r.GetInt64(3);
                                if (doc.NextFieldExpiryMs == 0 || at < doc.NextFieldExpiryMs) doc.NextFieldExpiryMs = at;
                            }
                        }
                    }
                }
                foreach (string id in hashIds)
                {
                    SearchLoadedDocument doc = byId[id];
                    if (doc.Fields.Count == 0) docs.Remove(doc.Key);
                }
            }
            if (jsonIds.Count > 0)
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand(SearchQueries.JsonDocuments, conn, tx))
                {
                    cmd.Parameters.AddWithValue("ids", jsonIds.ToArray());
                    await using (NpgsqlDataReader r = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await r.ReadAsync(token).ConfigureAwait(false))
                        {
                            SearchLoadedDocument doc = byId[r.GetString(0)];
                            byte[] stored = r.GetFieldValue<byte[]>(1);
                            if (isQuery) CommandBudget.Hold(stored.Length);
                            try
                            {
                                // What goes into the index is not the command's to pay for.
                                doc.Json = isQuery ? JsonDocumentCodec.DecodeStored(stored) : CommandBudget.Under(null, () => JsonDocumentCodec.DecodeStored(stored));
                            }
                            catch (Exception e) when (e is not OperationCanceledException)
                            {
                                doc.Json = null;
                            }
                        }
                    }
                }
                foreach (string id in jsonIds)
                {
                    SearchLoadedDocument doc = byId[id];
                    if (doc.Json == null) docs.Remove(doc.Key);
                }
            }
            return docs;
        }

        #endregion
    }
}
