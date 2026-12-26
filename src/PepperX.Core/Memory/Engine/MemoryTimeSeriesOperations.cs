namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.TimeSeries;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;

    /// <summary>
    /// Memory-mode time series commands (M11C-02): the reference operations
    /// (<see cref="TimeSeriesOperations"/>, <see cref="TimeSeriesMultiOperations"/>) over a
    /// <see cref="MemoryTimeSeriesKeyspace"/>. A command locks the stripes of its keys plus every key a compaction
    /// rule links to them (found before locking and verified under the lock), so a <c>TS.ADD</c> and the
    /// destination writes it feeds are one atomic step. Multi-series commands (<c>TS.MRANGE</c>, <c>TS.MREVRANGE</c>,
    /// <c>TS.MGET</c>, <c>TS.QUERYINDEX</c>, <c>TS.QUERYLABELS</c>) read the container's label index and take the
    /// container gate's write side.
    /// </summary>
    internal sealed class MemoryTimeSeriesOperations
    {
        #region Private-Members

        private static readonly int _MaxLockAttempts = 8;
        private static readonly long _SampleReserveBytes = TimeSeriesAccounting.BytesPerSample + TimeSeriesAccounting.BytesPerChunk;

        private readonly MemoryEngineCore _Core;

        #endregion

        #region Constructors-and-Factories

        internal MemoryTimeSeriesOperations(MemoryEngineCore core)
        {
            _Core = core ?? throw new ArgumentNullException(nameof(core));
        }

        #endregion

        #region Internal-Methods-Commands

        internal Task<OkResult> CreateAsync(DataTypeContext context, TimeSeriesCreateRequest request, CancellationToken token)
        {
            return RunKeysAsync(context, true, request.GetKeys(), true, 0, ks => TimeSeriesOperations.CreateAsync(ks, request, CancellationToken.None), token);
        }

        internal Task<OkResult> AlterAsync(DataTypeContext context, TimeSeriesCreateRequest request, CancellationToken token)
        {
            return RunKeysAsync(context, true, request.GetKeys(), false, 0, ks => TimeSeriesOperations.AlterAsync(ks, request, CancellationToken.None), token);
        }

        internal Task<TimeSeriesTimestampResult> AddAsync(DataTypeContext context, TimeSeriesAddRequest request, CancellationToken token)
        {
            return RunKeysAsync(context, true, request.GetKeys(), true, _SampleReserveBytes, ks => TimeSeriesOperations.AddAsync(ks, request, CancellationToken.None), token, true);
        }

        internal Task<TimeSeriesMAddResult> MAddAsync(DataTypeContext context, TimeSeriesMAddRequest request, CancellationToken token)
        {
            IReadOnlyList<string> keys = request.GetKeys();
            return RunKeysAsync(context, true, keys, false, _SampleReserveBytes * request.Entries.Count, ks => TimeSeriesOperations.MAddAsync(ks, request, CancellationToken.None), token, true);
        }

        internal Task<TimeSeriesTimestampResult> IncrByAsync(DataTypeContext context, TimeSeriesIncrByRequest request, CancellationToken token)
        {
            return RunKeysAsync(context, true, request.GetKeys(), true, _SampleReserveBytes, ks => TimeSeriesOperations.IncrByAsync(ks, request, CancellationToken.None), token, true);
        }

        internal Task<CountResult> DeleteAsync(DataTypeContext context, TimeSeriesDeleteRequest request, CancellationToken token)
        {
            return RunKeysAsync(context, true, request.GetKeys(), false, 0, ks => TimeSeriesOperations.DeleteAsync(ks, request, CancellationToken.None), token, true);
        }

        internal Task<TimeSeriesGetResult> GetAsync(DataTypeContext context, TimeSeriesGetRequest request, CancellationToken token)
        {
            return RunKeysAsync(context, false, request.GetKeys(), false, 0, ks => TimeSeriesOperations.GetAsync(ks, request, token), token);
        }

        internal Task<TimeSeriesInfoResult> InfoAsync(DataTypeContext context, TimeSeriesInfoRequest request, CancellationToken token)
        {
            return RunKeysAsync(context, false, request.GetKeys(), false, 0, ks => TimeSeriesOperations.InfoAsync(ks, request, token), token);
        }

        internal Task<TimeSeriesRangeResult> RangeAsync(DataTypeContext context, TimeSeriesRangeRequest request, CancellationToken token)
        {
            return RunKeysAsync(context, false, request.GetKeys(), false, 0, ks => TimeSeriesOperations.RangeAsync(ks, request, token), token);
        }

        internal Task<TimeSeriesMultiResult> MultiRangeAsync(DataTypeContext context, TimeSeriesMultiRangeRequest request, CancellationToken token)
        {
            return RunContainerAsync(context, ks => TimeSeriesMultiOperations.MRangeAsync(ks, request, token), token);
        }

        internal Task<TimeSeriesMultiResult> MGetAsync(DataTypeContext context, TimeSeriesMGetRequest request, CancellationToken token)
        {
            return RunContainerAsync(context, ks => TimeSeriesMultiOperations.MGetAsync(ks, request, token), token);
        }

        internal Task<TimeSeriesKeysResult> QueryIndexAsync(DataTypeContext context, TimeSeriesQueryIndexRequest request, CancellationToken token)
        {
            return RunContainerAsync(context, ks => TimeSeriesMultiOperations.QueryIndexAsync(ks, request, token), token);
        }

        internal Task<TimeSeriesKeysResult> QueryLabelsAsync(DataTypeContext context, TimeSeriesQueryLabelsRequest request, CancellationToken token)
        {
            return RunContainerAsync(context, ks => TimeSeriesMultiOperations.QueryLabelsAsync(ks, request, token), token);
        }

        internal Task<TimeSeriesRangeResult> NRangeAsync(DataTypeContext context, TimeSeriesNRangeRequest request, CancellationToken token)
        {
            return RunKeysAsync(context, false, request.GetKeys(), false, 0, ks => TimeSeriesMultiOperations.NRangeAsync(ks, request, token), token);
        }

        internal Task<TimeSeriesRangeResult> ReadAsync(DataTypeContext context, TimeSeriesReadRequest request, CancellationToken token)
        {
            if (request.BlockMs != null && !context.CanBlock) throw new CommandException(TimeSeriesErrors.ReadBlockingNotAllowed);
            return RunKeysAsync(context, false, request.GetKeys(), false, 0, async ks =>
            {
                await TimeSeriesOperations.ResolveReadCursorAsync(ks, request, token).ConfigureAwait(false);
                // With BLOCK, a Pending result parks the client in the blocking registry (D20), which retries on each
                // write to the key and, once the timeout passes, calls again with BlockTimedOut to flush what exists.
                return await TimeSeriesOperations.ReadAsync(ks, request, context.BlockTimedOut, token).ConfigureAwait(false);
            }, token);
        }

        internal Task<OkResult> CreateRuleAsync(DataTypeContext context, TimeSeriesCreateRuleRequest request, CancellationToken token)
        {
            return RunKeysAsync(context, true, request.GetKeys(), false, 0, ks => TimeSeriesOperations.CreateRuleAsync(ks, request, CancellationToken.None), token);
        }

        internal Task<OkResult> DeleteRuleAsync(DataTypeContext context, TimeSeriesDeleteRuleRequest request, CancellationToken token)
        {
            return RunKeysAsync(context, true, request.GetKeys(), false, 0, ks => TimeSeriesOperations.DeleteRuleAsync(ks, request, CancellationToken.None), token);
        }

        #endregion

        #region Internal-Methods-Integration

        /// <summary>
        /// Lock the stripes of <paramref name="keys"/> and of every key a compaction rule links to them (a series'
        /// source key and rule destinations, to a fixed point). The links are read before locking without the
        /// lock and checked again under it; a change in between retries, and after a few retries the container
        /// gate's write side is taken instead. Inside a transaction (which holds its locks already) nothing is
        /// taken, but a script that holds only its declared keys must have declared the linked ones too.
        /// </summary>
        /// <param name="core">Engine core.</param>
        /// <param name="container">Container.</param>
        /// <param name="keys">Keys of the command.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The locks held.</returns>
        internal static async Task<MemoryMultiLock> LockClosureAsync(MemoryEngineCore core, MemoryContainer container, IReadOnlyList<string> keys, CancellationToken token)
        {
            if (core == null) throw new ArgumentNullException(nameof(core));
            if (container == null) throw new ArgumentNullException(nameof(container));
            if (core.InTransaction)
            {
                if (core.Scope != null && core.Scope.IsShared)
                {
                    List<string> linked = new List<string>(keys);
                    foreach (string key in keys) core.RequireInScope(container.Id, key);
                    Expand(container, linked, true, core);
                    foreach (string key in linked) core.RequireInScope(container.Id, key);
                }

                return MemoryMultiLock.None;
            }

            List<string> want = new List<string>(keys);
            Expand(container, want, false, core);
            for (int attempt = 0; attempt < _MaxLockAttempts; attempt++)
            {
                MemoryMultiLock held = await core.LockKeysAsync(container, want, token).ConfigureAwait(false);
                List<string> closure = new List<string>(want);
                Expand(container, closure, true, core);
                if (closure.Count == want.Count) return held;
                held.Dispose();
                want = closure;
            }

            return await core.LockContainerAsync(container, token).ConfigureAwait(false);
        }

        /// <summary>
        /// After <c>RENAME</c> moved a series, point the series linked to it at its new key, as RedisTimeSeries does:
        /// each rule destination's source key, and the source's rule. The caller holds the stripes of both keys and
        /// of the linked keys (<see cref="LockClosureAsync"/>).
        /// </summary>
        /// <param name="core">Engine core.</param>
        /// <param name="container">Container.</param>
        /// <param name="oldKey">Key before the rename.</param>
        /// <param name="newKey">Key after the rename.</param>
        /// <param name="moved">The moved series.</param>
        internal static void Renamed(MemoryEngineCore core, MemoryContainer container, string oldKey, string newKey, MemoryTimeSeriesValue moved)
        {
            if (core == null) throw new ArgumentNullException(nameof(core));
            if (moved.Meta == null) return;
            foreach (CompactionRule rule in moved.Meta.Rules)
            {
                TimeSeriesMeta? dest = SeriesMeta(core, container, rule.DestinationKey);
                if (dest != null && String.Equals(dest.SourceKey, oldKey, StringComparison.Ordinal)) dest.SourceKey = newKey;
            }
            if (moved.Meta.SourceKey != null)
            {
                TimeSeriesMeta? source = SeriesMeta(core, container, moved.Meta.SourceKey);
                CompactionRule? rule = source?.GetRule(oldKey);
                if (rule != null) rule.DestinationKey = newKey;
            }
        }

        /// <summary>
        /// A copy of a series for <c>COPY</c>: options, labels, and samples; not its compaction rules or source key,
        /// which Redis does not copy.
        /// </summary>
        /// <param name="source">Series.</param>
        /// <returns>The copy.</returns>
        internal static MemoryTimeSeriesValue CloneValue(MemoryTimeSeriesValue source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (source.Meta == null || source.Samples == null) throw new InvalidOperationException("The series has no metadata.");
            TimeSeriesMeta meta = source.Meta.Clone();
            meta.Rules.Clear();
            meta.SourceKey = null;
            MemoryTimeSeriesValue copy = new MemoryTimeSeriesValue { Meta = meta, Samples = source.Samples.Clone(meta) };
            copy.Refresh();
            return copy;
        }

        /// <summary>
        /// The envelope of a series (every sample, oldest first).
        /// </summary>
        /// <param name="value">Series.</param>
        /// <returns>Envelope, or null for a value without metadata.</returns>
        internal static TimeSeriesEnvelope? ToEnvelope(MemoryTimeSeriesValue value)
        {
            if (value.Meta == null || value.Samples == null) return null;
            List<TimeSeriesSample> samples = new List<TimeSeriesSample>((int)Math.Min(value.Samples.SampleCount, Int32.MaxValue));
            foreach (TimeSeriesChunk c in value.Samples.Chunks) samples.AddRange(c.Samples);
            return TimeSeriesEnvelopeCodec.FromSeries(value.Meta, samples);
        }

        /// <summary>
        /// Replace a key with a series written as an envelope (§5.2). Every rule destination must already be a
        /// series; it is pointed back at the key as its source. An empty series is kept, as in Redis. The write
        /// replaces the key as a delete and a create would: the envelope's source key is ignored, so nothing feeds
        /// the new series (rules of other series to the key no longer match and are dropped when next read).
        /// </summary>
        /// <param name="core">Engine core.</param>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="envelope">The envelope.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal static async Task<ValueReplaceResult> ReplaceAsync(MemoryEngineCore core, DataTypeContext context, ValueReplaceRequest request, TimeSeriesEnvelope envelope, CancellationToken token)
        {
            ValueReplaceResult result = new ValueReplaceResult();
            TimeSeriesMeta meta = TimeSeriesEnvelopeCodec.RestoreMeta(envelope);
            meta.SourceKey = null;
            MemoryContainer container = core.EnsureContainer(context.Container);
            List<string> keys = new List<string> { request.Key };
            foreach (CompactionRule r in meta.Rules)
            {
                if (!keys.Contains(r.DestinationKey)) keys.Add(r.DestinationKey);
            }

            using (MemoryMultiLock held = await LockClosureAsync(core, container, keys, token).ConfigureAwait(false))
            {
                MemoryEntry? old = core.Lookup(container, request.Key);
                if (old != null && request.NoOverwrite) throw new ObjectAlreadyExistsException(context.Container.Id, request.Key);
                for (int i = 0; i < meta.Rules.Count; i++)
                {
                    string dest = meta.Rules[i].DestinationKey;
                    if (String.Equals(dest, request.Key, StringComparison.Ordinal) || SeriesMeta(core, container, dest) == null)
                        throw new InvalidValueEnvelopeException("$.Rules[" + i + "].DestinationKey", "the destination must be an existing time series");
                }

                if (request.ExpiresUtc.HasValue && request.ExpiresUtc.Value <= core.ClockUtc)
                {
                    result.Deleted = true;
                    if (old != null && core.Remove(container, old)) core.PublishDeleted(container, old, "del");
                    return result;
                }

                MemoryTimeSeriesValue value = new MemoryTimeSeriesValue { Meta = meta, Samples = TimeSeriesMemoryStore.FromSamples(meta, envelope.Samples) };
                value.Refresh();
                DateTime? expires = request.ExpiresUtc ?? core.DefaultExpiry(container);
                Extent metadata = core.NewExtent(container, request.Key, ValueTypeEnum.TimeSeries, value.ValueBytes, expires);
                if (request.Labels != null) metadata.Labels = new List<string>(request.Labels);
                if (request.Tags != null) metadata.Tags = new Dictionary<string, string>(request.Tags);
                metadata.MemberBytes = value.ValueBytes;

                MemoryEntry entry = core.Store.PrepareEntry(metadata, value, 0, 0, core.Scope);
                entry.PendingNew = old == null || old.Removed;
                if (old != null && !old.Removed) core.Store.SupersedeEntry(container, old, true);
                core.Store.CommitEntry(container, entry);
                core.Touched(entry);
                foreach (CompactionRule r in meta.Rules)
                {
                    TimeSeriesMeta? dest = SeriesMeta(core, container, r.DestinationKey);
                    if (dest != null) dest.SourceKey = request.Key;
                }
                core.PublishStructuredWrite(container, entry);

                result.ExtentId = entry.ExtentId;
                result.VersionId = entry.Metadata.VersionId;
                result.Version = entry.Version;
                result.MemberCount = value.MemberCount;
                result.MemberBytes = value.ValueBytes;
                return result;
            }
        }

        #endregion

        #region Private-Methods

        private async Task<T> RunKeysAsync<T>(DataTypeContext context, bool write, IReadOnlyList<string> keys, bool create, long reserveBytes, Func<ITimeSeriesKeyspace, Task<T>> body, CancellationToken token, bool undoable = false)
        {
            MemoryContainer? container = create ? _Core.EnsureContainer(context.Container) : _Core.FindContainer(context.Container);
            if (container == null)
            {
                MemoryTimeSeriesKeyspace empty = new MemoryTimeSeriesKeyspace(_Core, context, null);
                return await body(empty).ConfigureAwait(false);
            }

            using (MemoryMultiLock held = await LockClosureAsync(_Core, container, keys, token).ConfigureAwait(false))
            {
                long reserved = reserveBytes > 0 ? _Core.Reserve(reserveBytes) : 0;
                MemoryTimeSeriesKeyspace ks = new MemoryTimeSeriesKeyspace(_Core, context, container, write);
                try
                {
                    // A write of samples can change several series, and read and write whole chunks and buckets again for each sample,
                    // which can take long. In a script it keeps what it changes, so that its limits can stop it anywhere: it then goes
                    // back, and has written nothing. Creating a series cannot be stopped, but writes one sample to an empty series.
                    if (write && undoable && CommandBudget.Current != null) ks.KeepUndo();
                    else if (write) CommandBudget.BeginChange();
                    try
                    {
                        T result = await body(ks).ConfigureAwait(false);
                        // What it wrote is kept from here on: a script killed while it ran stops here, and it goes back.
                        if (write) CommandBudget.BeginChange();
                        return result;
                    }
                    catch
                    {
                        ks.Undo();
                        throw;
                    }
                }
                finally
                {
                    ks.Complete(reserved);
                }
            }
        }

        private async Task<T> RunContainerAsync<T>(DataTypeContext context, Func<ITimeSeriesKeyspace, Task<T>> body, CancellationToken token)
        {
            MemoryContainer? container = _Core.FindContainer(context.Container);
            if (container == null)
            {
                MemoryTimeSeriesKeyspace empty = new MemoryTimeSeriesKeyspace(_Core, context, null);
                return await body(empty).ConfigureAwait(false);
            }

            using (MemoryMultiLock held = await _Core.LockContainerAsync(container, token).ConfigureAwait(false))
            {
                MemoryTimeSeriesKeyspace ks = new MemoryTimeSeriesKeyspace(_Core, context, container);
                try
                {
                    return await body(ks).ConfigureAwait(false);
                }
                finally
                {
                    ks.Complete(0);
                }
            }
        }

        private static TimeSeriesMeta? SeriesMeta(MemoryEngineCore core, MemoryContainer container, string key)
        {
            MemoryEntry? entry = core.Lookup(container, key);
            MemoryTimeSeriesValue? series = entry?.Value as MemoryTimeSeriesValue;
            return series?.Meta;
        }

        /// <summary>
        /// Add the keys linked to <paramref name="keys"/> by compaction rules. Unlocked (the pre-lock guess) it
        /// follows links to a fixed point, reads entries without lazy expiry, and tolerates a concurrent change;
        /// locked, it reads only the keys already held, through the store's lookup.
        /// </summary>
        internal static void Expand(MemoryContainer container, List<string> keys, bool locked, MemoryEngineCore core)
        {
            // Locked, only the keys whose stripes are held are read (one level); the caller retries with the result.
            int limit = locked ? keys.Count : Int32.MaxValue;
            for (int i = 0; i < keys.Count && i < limit && keys.Count < 4096; i++)
            {
                TimeSeriesMeta? meta;
                if (locked)
                {
                    meta = SeriesMeta(core, container, keys[i]);
                }
                else
                {
                    MemoryEntry entry;
                    meta = container.TryGetEntry(keys[i], out entry) ? (entry.Value as MemoryTimeSeriesValue)?.Meta : null;
                }
                if (meta == null) continue;
                try
                {
                    string? source = meta.SourceKey;
                    if (source != null && !keys.Contains(source)) keys.Add(source);
                    CompactionRule[] rules = meta.Rules.ToArray();
                    foreach (CompactionRule r in rules)
                    {
                        if (r != null && !keys.Contains(r.DestinationKey)) keys.Add(r.DestinationKey);
                    }
                }
                catch (Exception) when (!locked)
                {
                    // A writer changed the rules while they were read without the lock; the locked pass decides.
                }
            }
        }

        #endregion
    }
}
