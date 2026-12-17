namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Data;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Database.Postgresql.Queries;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Vectors;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;

    /// <summary>
    /// Vector set commands (<see cref="IVectorSetEngine"/>, D31) of the Durable engine. Elements, stored vectors, and
    /// attributes live in <c>vset_elements</c>, the set's shape in <c>vset_meta</c>. Each node keeps rebuilt HNSW graphs
    /// in <see cref="VectorGraphs"/>, keyed by extent id and version: a write on another node bumps the version, so the
    /// next use here rebuilds from rows, while a local write updates the cached graph in place and re-keys it to the
    /// committed version. <c>VSIM ... TRUTH</c> and sets below <see cref="VectorExactScanThreshold"/> without a cached
    /// graph are searched by an exact scan of the rows.
    /// <para>
    /// Writers take the key's advisory lock exclusively, as every other command does. Readers take it shared, so any
    /// number of searches on one key run at once on every node, and none overlaps a write.
    /// </para>
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Public-Members-Vectors

        /// <summary>
        /// Vector sets with fewer elements than this, and no graph cached on this node, are searched by an exact scan
        /// of their rows instead of building a graph (<c>Storage.VectorExactScanThreshold</c>). Clamped to 0 to
        /// 1,000,000. Default 1,000.
        /// </summary>
        public int VectorExactScanThreshold
        {
            get
            {
                return _VectorExactScanThreshold;
            }
            set
            {
                _VectorExactScanThreshold = Math.Clamp(value, 0, 1000000);
            }
        }

        #endregion

        #region Internal-Members-Vectors

        /// <summary>
        /// This node's cache of rebuilt vector set graphs.
        /// </summary>
        internal VectorSetGraphCache VectorGraphs { get; } = new VectorSetGraphCache();

        /// <summary>
        /// Graphs built from rows since the start.
        /// </summary>
        internal long VectorRebuildCount => Interlocked.Read(ref _VectorRebuildCount);

        #endregion

        #region Private-Members-Vectors

        private readonly ConcurrentDictionary<string, TaskCompletionSource<VectorSet?>> _VectorRebuilds = new ConcurrentDictionary<string, TaskCompletionSource<VectorSet?>>(StringComparer.Ordinal);
        private int _VectorExactScanThreshold = 1000;
        private long _VectorRebuildCount = 0;

        #endregion

        #region Public-Methods-Vectors

        /// <inheritdoc/>
        public Task<BooleanResult> VectorAddAsync(DataTypeContext context, VectorAddRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunUncombinedAsync(context, request.GetKeys(), async s =>
            {
                Extent? e = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.VectorSet, token).ConfigureAwait(false);
                if (e == null)
                {
                    VectorSet? created = null;
                    BooleanResult first = VectorSetOperations.Add(ref created, request);
                    Extent fresh = await s.CreateAsync(context.Container, request.Key, ValueTypeEnum.VectorSet, null, true, token).ConfigureAwait(false);
                    await Pg.VectorSets.WriteMetaAsync(s.Connection, s.Transaction, VectorSetRowCodec.ToMetaRow(fresh.Id, created!), token).ConfigureAwait(false);
                    VectorSetElementRow row = ElementRow(created!, request.Element);
                    await Pg.VectorSets.UpsertElementAsync(s.Connection, s.Transaction, fresh.Id, row, token).ConfigureAwait(false);
                    s.Changed(context.Container, fresh, 1, VectorSetRowCodec.RowBytes(row), "vadd");
                    CacheAfterCommit(s, fresh, created!);
                    return first;
                }

                VectorSet? set = await LoadVectorSetAsync(s, e, true, token).ConfigureAwait(false);
                if (set == null) throw new InvalidOperationException("Vector set " + e.Id + " has no meta row.");
                HnswNode? old;
                long before = set.TryGet(request.Element, out old) && old != null ? VectorSetRowCodec.RowBytes(VectorSetRowCodec.ToElementRow(old)) : 0;
                BooleanResult result;
                try
                {
                    VectorSet? target = set;
                    result = VectorSetOperations.Add(ref target, request);
                }
                catch (CommandException)
                {
                    // Argument errors come before any change: the graph is still the committed one.
                    PutBack(s, e, set);
                    throw;
                }

                VectorSetElementRow updated = ElementRow(set, request.Element);
                await s.PrepareChangeAsync(context.Container, e, token).ConfigureAwait(false);
                await Pg.VectorSets.UpsertElementAsync(s.Connection, s.Transaction, e.Id, updated, token).ConfigureAwait(false);
                s.Changed(context.Container, e, result.Value ? 1 : 0, VectorSetRowCodec.RowBytes(updated) - before, "vadd");
                CacheAfterCommit(s, e, set);
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<VectorSimilarityResult> VectorSimilarityAsync(DataTypeContext context, VectorSimilarityRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunVectorReadAsync(context, request.Key, async s =>
            {
                Extent? e = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.VectorSet, token).ConfigureAwait(false);
                if (e == null) return VectorSetOperations.Similarity(null, request);

                VectorSet? cached = CachedVectorSet(s, e);
                if (cached != null) return VectorSetOperations.Similarity(cached, request, _VectorExactScanThreshold);

                if (request.Truth || s.PendingCount(e) < _VectorExactScanThreshold)
                {
                    VectorSetMetaRow? meta = await Pg.VectorSets.ReadMetaAsync(s.Connection, s.Transaction, e.Id, token).ConfigureAwait(false);
                    List<VectorSetElementRow> rows = meta == null
                        ? new List<VectorSetElementRow>()
                        : await Pg.VectorSets.ReadElementsAsync(s.Connection, s.Transaction, e.Id, false, token).ConfigureAwait(false);
                    return VectorSetRowCodec.ExactSimilarity(meta, rows, request);
                }

                VectorSet? set = await LoadVectorSetAsync(s, e, false, token).ConfigureAwait(false);
                return VectorSetOperations.Similarity(set, request, _VectorExactScanThreshold);
            }, token);
        }

        /// <inheritdoc/>
        public Task<BooleanResult> VectorRemoveAsync(DataTypeContext context, VectorElementRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunUncombinedAsync(context, request.GetKeys(), async s =>
            {
                Extent? e = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.VectorSet, token).ConfigureAwait(false);
                if (e == null) return new BooleanResult { Value = false };

                VectorSet? cached = TakeCachedVectorSet(s, e);
                if (cached != null)
                {
                    VectorSet? target = cached;
                    BooleanResult removed = VectorSetOperations.Remove(ref target, request);
                    if (!removed.Value)
                    {
                        PutBack(s, e, cached);
                        return removed;
                    }
                }

                // VREM of an element the set does not hold changes nothing and keeps no version (D10).
                if (cached == null && await s.WouldCopyAsync(context.Container, e, token).ConfigureAwait(false)
                    && !await Pg.VectorSets.ContainsAsync(s.Connection, s.Transaction, e.Id, request.Element, token).ConfigureAwait(false))
                {
                    return new BooleanResult { Value = false };
                }
                await s.PrepareChangeAsync(context.Container, e, token).ConfigureAwait(false);
                long? bytes = await Pg.VectorSets.DeleteElementAsync(s.Connection, s.Transaction, e.Id, request.Element, token).ConfigureAwait(false);
                if (!bytes.HasValue) return new BooleanResult { Value = false };
                s.Changed(context.Container, e, -1, -bytes.Value, "vrem");
                if (cached != null && cached.Count > 0) CacheAfterCommit(s, e, cached);
                return new BooleanResult { Value = true };
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> VectorCardinalityAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunVectorReadAsync(context, request.Key, async s =>
            {
                Extent? e = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.VectorSet, token).ConfigureAwait(false);
                return new CountResult { Count = e == null ? 0 : s.PendingCount(e) };
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> VectorDimensionAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunVectorReadAsync(context, request.Key, async s =>
            {
                Extent? e = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.VectorSet, token).ConfigureAwait(false);
                VectorSetMetaRow? meta = e == null ? null : await Pg.VectorSets.ReadMetaAsync(s.Connection, s.Transaction, e.Id, token).ConfigureAwait(false);
                if (meta == null) throw new CommandException(VectorSetErrors.KeyDoesNotExist);
                return new CountResult { Count = VectorSetRowCodec.StoredDimension(meta) };
            }, token);
        }

        /// <inheritdoc/>
        public Task<VectorEmbeddingResult> VectorEmbeddingAsync(DataTypeContext context, VectorEmbeddingRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunVectorReadAsync(context, request.Key, async s =>
            {
                VectorEmbeddingResult result = new VectorEmbeddingResult();
                Extent? e = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.VectorSet, token).ConfigureAwait(false);
                if (e == null) return result;
                VectorSetElementRow? row = await Pg.VectorSets.ReadElementAsync(s.Connection, s.Transaction, e.Id, request.Element, token).ConfigureAwait(false);
                if (row == null) return result;
                VectorSetMetaRow? meta = await Pg.VectorSets.ReadMetaAsync(s.Connection, s.Transaction, e.Id, token).ConfigureAwait(false);
                if (meta == null) return result;

                VectorQuantizationEnum quantization = VectorSetRowCodec.ParseQuantization(meta.Quantization);
                int dimension = VectorSetRowCodec.StoredDimension(meta);
                ulong id;
                float l2;
                float range;
                byte[] quants = VectorSetRowCodec.DecodeVector(row.Vector, VectorQuantizer.QuantBytes(quantization, dimension), out id, out l2, out range);
                result.Exists = true;
                result.Quantization = quantization;
                if (request.Raw)
                {
                    result.RawBytes = quants;
                    result.L2 = l2;
                    result.Range = range;
                }
                else
                {
                    result.Values = VectorQuantizer.Dequantize(quantization, dimension, quants, l2, range);
                }
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<VectorAttributeResult> VectorGetAttributeAsync(DataTypeContext context, VectorElementRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunVectorReadAsync(context, request.Key, async s =>
            {
                VectorAttributeResult result = new VectorAttributeResult();
                Extent? e = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.VectorSet, token).ConfigureAwait(false);
                if (e == null) return result;
                VectorSetElementRow? row = await Pg.VectorSets.ReadElementAsync(s.Connection, s.Transaction, e.Id, request.Element, token).ConfigureAwait(false);
                if (row != null) result.Attributes = row.Attributes;
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<BooleanResult> VectorSetAttributeAsync(DataTypeContext context, VectorSetAttributeRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunUncombinedAsync(context, request.GetKeys(), async s =>
            {
                Extent? e = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.VectorSet, token).ConfigureAwait(false);
                if (e == null) return new BooleanResult { Value = false };

                VectorSet? cached = TakeCachedVectorSet(s, e);
                if (cached != null && !VectorSetOperations.SetAttribute(cached, request).Value)
                {
                    PutBack(s, e, cached);
                    return new BooleanResult { Value = false };
                }

                byte[]? attributes = request.Attributes.Length == 0 ? null : request.Attributes;
                if (cached == null && await s.WouldCopyAsync(context.Container, e, token).ConfigureAwait(false)
                    && !await Pg.VectorSets.ContainsAsync(s.Connection, s.Transaction, e.Id, request.Element, token).ConfigureAwait(false))
                {
                    return new BooleanResult { Value = false };
                }
                await s.PrepareChangeAsync(context.Container, e, token).ConfigureAwait(false);
                long? old = await Pg.VectorSets.SetAttributesAsync(s.Connection, s.Transaction, e.Id, request.Element, attributes, token).ConfigureAwait(false);
                if (!old.HasValue) return new BooleanResult { Value = false };
                s.Changed(context.Container, e, 0, (attributes != null ? attributes.LongLength : 0) - old.Value, "vsetattr");
                if (cached != null) CacheAfterCommit(s, e, cached);
                return new BooleanResult { Value = true };
            }, token);
        }

        /// <inheritdoc/>
        public Task<VectorInfoResult> VectorInfoAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunVectorReadAsync(context, request.Key, async s =>
            {
                VectorSet? set = await ReadVectorSetAsync(s, context.Container, request.Key, token).ConfigureAwait(false);
                return VectorSetOperations.Info(set);
            }, token);
        }

        /// <inheritdoc/>
        public Task<VectorLinksResult> VectorLinksAsync(DataTypeContext context, VectorLinksRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunVectorReadAsync(context, request.Key, async s =>
            {
                VectorSet? set = await ReadVectorSetAsync(s, context.Container, request.Key, token).ConfigureAwait(false);
                return VectorSetOperations.Links(set, request);
            }, token);
        }

        /// <inheritdoc/>
        public Task<VectorElementsResult> VectorRandomMemberAsync(DataTypeContext context, VectorRandomMemberRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunVectorReadAsync(context, request.Key, async s =>
            {
                VectorSet? set = await ReadVectorSetAsync(s, context.Container, request.Key, token).ConfigureAwait(false);
                return VectorSetOperations.RandomMember(set, request);
            }, token);
        }

        /// <inheritdoc/>
        public Task<BooleanResult> VectorIsMemberAsync(DataTypeContext context, VectorElementRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunVectorReadAsync(context, request.Key, async s =>
            {
                Extent? e = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.VectorSet, token).ConfigureAwait(false);
                if (e == null) return new BooleanResult { Value = false };
                bool found = await Pg.VectorSets.ContainsAsync(s.Connection, s.Transaction, e.Id, request.Element, token).ConfigureAwait(false);
                return new BooleanResult { Value = found };
            }, token);
        }

        /// <inheritdoc/>
        public Task<VectorElementsResult> VectorRangeAsync(DataTypeContext context, VectorRangeRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunVectorReadAsync(context, request.Key, async s =>
            {
                VectorElementsResult result = new VectorElementsResult();
                Extent? e = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.VectorSet, token).ConfigureAwait(false);
                if (e == null || request.Count == 0) return result;
                result.Elements = await Pg.VectorSets.RangeAsync(s.Connection, s.Transaction, e.Id, request, token).ConfigureAwait(false);
                return result;
            }, token);
        }

        #endregion

        #region Private-Methods-Vectors

        /// <summary>
        /// Run a vector set read in its own transaction under the key's shared advisory lock (inside a transaction
        /// batch, on the batch's session, whose locks are exclusive).
        /// </summary>
        private async Task<T> RunVectorReadAsync<T>(DataTypeContext context, string key, Func<PostgresqlEngineSession, Task<T>> body, CancellationToken token)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            PostgresqlEngineSession? ambient = _Ambient.Value;
            if (ambient != null && ReferenceEquals(ambient.Engine, this))
            {
                return await RunUncombinedAsync(context, new string[] { key }, body, token).ConfigureAwait(false);
            }

            long[] lockIds = new long[] { KeyLockOrder.LockId(context.Container.Id, key) };
            await using (NpgsqlConnection connection = await Pg.DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, token).ConfigureAwait(false))
                {
                    PostgresqlEngineSession session = new PostgresqlEngineSession(this, connection, tx, false);
                    DateTime clock = DateTime.UtcNow;
                    await using (NpgsqlCommand cmd = session.Command(VectorSetQueries.LockSharedAndClock))
                    {
                        cmd.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = lockIds });
                        object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                        if (result is DateTime dt) clock = dt;
                    }
                    session.SetNow(context.NowUtc ?? clock);
                    T value = await body(session).ConfigureAwait(false);
                    await tx.CommitAsync(token).ConfigureAwait(false);
                    return value;
                }
            }
        }

        /// <summary>
        /// The graph cached for the extent's current version, or null. A transaction has its own graphs beside those of committed
        /// versions.
        /// </summary>
        private VectorSet? CachedVectorSet(PostgresqlEngineSession s, Extent e)
        {
            if (s.IsTransaction) return s.VectorGraphs.Find(e, false);
            VectorSet? set;
            return VectorGraphs.TryGet(e.Id, e.Version, out set) ? set : null;
        }

        /// <summary>
        /// Take the cached graph out of the cache before changing it in place: if the command fails, the cache no longer
        /// holds a graph that differs from the committed rows; if it commits, <see cref="CacheAfterCommit"/> puts it
        /// back under the new version.
        /// </summary>
        private VectorSet? TakeCachedVectorSet(PostgresqlEngineSession s, Extent e)
        {
            if (s.IsTransaction) return s.VectorGraphs.Find(e, true);
            VectorSet? set = CachedVectorSet(s, e);
            if (set != null) VectorGraphs.Remove(e.Id);
            return set;
        }

        /// <summary>
        /// Give back a graph taken for a change that was not made.
        /// </summary>
        private void PutBack(PostgresqlEngineSession s, Extent e, VectorSet set)
        {
            if (s.IsTransaction) s.VectorGraphs.Unchanged(e);
            else VectorGraphs.Put(e.Id, e.Version, set);
        }

        /// <summary>
        /// The set of an extent: the cached graph, or one rebuilt from rows and cached. Callers that read the same version at the same
        /// time share one rebuild. For a write outside of transactions the graph is taken out of the cache. Null when the set has no
        /// meta row.
        /// </summary>
        private async Task<VectorSet?> LoadVectorSetAsync(PostgresqlEngineSession s, Extent e, bool forWrite, CancellationToken token)
        {
            VectorSet? cached = forWrite ? TakeCachedVectorSet(s, e) : CachedVectorSet(s, e);
            if (cached != null) return cached;
            if (forWrite || s.IsTransaction)
            {
                VectorSet? own = await RebuildVectorSetAsync(s, e, token).ConfigureAwait(false);
                if (own != null && s.IsTransaction) s.VectorGraphs.Keep(e, own);
                return own;
            }

            string version = e.Id + ":" + e.Version.ToString(CultureInfo.InvariantCulture);
            TaskCompletionSource<VectorSet?> mine = new TaskCompletionSource<VectorSet?>(TaskCreationOptions.RunContinuationsAsynchronously);
            while (true)
            {
                TaskCompletionSource<VectorSet?> first = _VectorRebuilds.GetOrAdd(version, mine);
                if (ReferenceEquals(first, mine)) break;
                VectorSet? shared = await first.Task.WaitAsync(token).ConfigureAwait(false);
                if (shared != null) return shared;
                // The other caller failed or gave up. One of those that waited is the next.
            }

            VectorSet? set = null;
            try
            {
                // Another rebuild may have ended just now.
                set = CachedVectorSet(s, e) ?? await RebuildVectorSetAsync(s, e, token).ConfigureAwait(false);
                if (set != null) VectorGraphs.Put(e.Id, e.Version, set);
                return set;
            }
            finally
            {
                _VectorRebuilds.TryRemove(version, out TaskCompletionSource<VectorSet?>? _);
                mine.SetResult(set);
            }
        }

        private async Task<VectorSet?> RebuildVectorSetAsync(PostgresqlEngineSession s, Extent e, CancellationToken token)
        {
            Interlocked.Increment(ref _VectorRebuildCount);
            VectorSetMetaRow? meta = await Pg.VectorSets.ReadMetaAsync(s.Connection, s.Transaction, e.Id, token).ConfigureAwait(false);
            if (meta == null) return null;
            List<VectorSetElementRow> rows = await Pg.VectorSets.ReadElementsAsync(s.Connection, s.Transaction, e.Id, false, token).ConfigureAwait(false);
            return VectorSetRowCodec.FromRows(meta, rows);
        }

        private async Task<VectorSet?> ReadVectorSetAsync(PostgresqlEngineSession s, DataTypeContainer container, string key, CancellationToken token)
        {
            Extent? e = await s.GetTypedAsync(container, key, ValueTypeEnum.VectorSet, token).ConfigureAwait(false);
            if (e == null) return null;
            return await LoadVectorSetAsync(s, e, false, token).ConfigureAwait(false);
        }

        /// <summary>
        /// After the command commits, cache the changed graph under the version the command left on the extent.
        /// </summary>
        private void CacheAfterCommit(PostgresqlEngineSession s, Extent e, VectorSet set)
        {
            if (s.IsTransaction)
            {
                s.VectorGraphs.Keep(e, set);
                return;
            }
            s.AfterCommit(() =>
            {
                if (set.Count > 0) VectorGraphs.Put(e.Id, e.Version, set);
                return Task.CompletedTask;
            });
        }

        private static VectorSetElementRow ElementRow(VectorSet set, byte[] element)
        {
            HnswNode? node;
            if (!set.TryGet(element, out node) || node == null) throw new InvalidOperationException("The element was not added.");
            return VectorSetRowCodec.ToElementRow(node);
        }

        #endregion
    }
}
