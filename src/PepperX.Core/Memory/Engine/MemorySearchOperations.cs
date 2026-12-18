namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Json;
    using PepperX.Core.DataTypes.Search;
    using PepperX.Core.DataTypes.Search.Engine;
    using PepperX.Core.Enums;

    /// <summary>
    /// The Memory engine's Query Engine host (M11E, D32). Indexes live on the container
    /// (<see cref="MemoryContainer.SearchState"/>) and are kept current inside the write path:
    /// <see cref="MemoryStore.SearchIndexer"/> runs under the key's stripe whenever an entry is committed, changed,
    /// re-expired, or removed by any path (every protocol, rename, eviction, expiry, field expiry, type change), and
    /// <see cref="MemoryStore.SearchFlush"/> drops the indexes on <c>FLUSHDB</c>/<c>FLUSHALL</c>. Index bytes are
    /// charged to the store's accountant.
    /// </summary>
    internal sealed class MemorySearchOperations : SearchEngineBase
    {
        #region Private-Members

        private readonly MemoryEngineCore _Core;
        private readonly bool _InGate;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate and attach to the store.
        /// </summary>
        /// <param name="core">Engine core.</param>
        /// <param name="inGate">Whether the caller has entered the container as a reader of all of it, so that only the stripes
        /// of keys are taken here.</param>
        internal MemorySearchOperations(MemoryEngineCore core, bool inGate)
        {
            _Core = core ?? throw new ArgumentNullException(nameof(core));
            _InGate = inGate;
            if (!core.InTransaction)
            {
                core.Store.SearchIndexer = OnEntry;
                core.Store.SearchFlush = OnFlush;
            }
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc/>
        protected override Task<SearchContainerState> StateAsync(DataTypeContext context, CancellationToken token)
        {
            MemoryContainer container = _Core.EnsureContainer(context.Container);
            return Task.FromResult(container.SearchState);
        }

        /// <inheritdoc/>
        protected override async Task PrepareAsync(DataTypeContext context, SearchContainerState state, SearchIndexHandle handle, CancellationToken token)
        {
            List<string> due = handle.DueKeys(_Core.ClockUnixMs);
            if (due.Count == 0) return;
            MemoryContainer? container = _Core.FindContainer(context.Container);
            if (container == null) return;
            foreach (string key in due)
            {
                using (MemoryKeyLock held = await LockKeyAsync(context, container, key, token).ConfigureAwait(false))
                {
                    MemoryEntry? entry = _Core.Lookup(container, key);
                    SearchLoadedDocument? doc = entry == null ? null : LoadFor(handle, entry, _Core.ClockUnixMs);
                    Charge(handle, ApplyDocument(handle, key, doc));
                }
            }
        }

        /// <inheritdoc/>
        protected override async Task<Dictionary<string, SearchLoadedDocument>> LoadAsync(DataTypeContext context, IReadOnlyList<string> keys, CancellationToken token)
        {
            Dictionary<string, SearchLoadedDocument> docs = new Dictionary<string, SearchLoadedDocument>(keys.Count, StringComparer.Ordinal);
            MemoryContainer? container = _Core.FindContainer(context.Container);
            if (container == null) return docs;
            // Loading result documents reads them only: the stripes are shared unless a key needs lazy expiry.
            using (MemoryMultiLock held = await LockKeysReadAsync(container, keys, token).ConfigureAwait(false))
            {
                long now = _Core.ClockUnixMs;
                foreach (string key in keys)
                {
                    MemoryEntry? entry = _Core.ReadLookup(held.Shared, container, key);
                    if (entry == null) continue;
                    SearchLoadedDocument? doc = Load(entry, now);
                    if (doc != null) docs[key] = doc;
                }
            }
            return docs;
        }

        /// <inheritdoc/>
        protected override async Task<Dictionary<string, SearchLoadedDocument>> LoadAsync(DataTypeContext context, IReadOnlyList<string> keys, HashSet<string>? hashFields, CancellationToken token)
        {
            if (hashFields == null) return await LoadAsync(context, keys, token).ConfigureAwait(false);
            Dictionary<string, SearchLoadedDocument> docs = new Dictionary<string, SearchLoadedDocument>(keys.Count, StringComparer.Ordinal);
            if (keys.Count == 0) return docs;
            MemoryContainer? container = _Core.FindContainer(context.Container);
            if (container == null) return docs;
            // PF7.1: an aggregate reads a few fields of each match, so only those are copied (not every field,
            // vectors included, of up to 1,000 documents a query).
            List<ByteKey> wanted = new List<ByteKey>(hashFields.Count);
            foreach (string f in hashFields) wanted.Add(new ByteKey(Encoding.UTF8.GetBytes(f)));
            using (MemoryMultiLock held = await LockKeysReadAsync(container, keys, token).ConfigureAwait(false))
            {
                long now = _Core.ClockUnixMs;
                foreach (string key in keys)
                {
                    MemoryEntry? entry = _Core.ReadLookup(held.Shared, container, key);
                    if (entry == null) continue;
                    SearchLoadedDocument? doc = LoadFields(entry, now, wanted);
                    if (doc != null) docs[key] = doc;
                }
            }
            return docs;
        }

        /// <inheritdoc/>
        protected override async Task CreatedAsync(DataTypeContext context, SearchContainerState state, SearchIndexHandle handle, CancellationToken token)
        {
            if (handle.Definition.SkipInitialScan) return;
            await BuildAsync(context, handle, new List<string>(), token).ConfigureAwait(false);
        }

        /// <inheritdoc/>
        protected override async Task AlteredAsync(DataTypeContext context, SearchContainerState state, SearchIndexHandle handle, List<string> order, CancellationToken token)
        {
            Release(handle);
            await BuildAsync(context, handle, order, token).ConfigureAwait(false);
        }

        /// <inheritdoc/>
        protected override async Task DroppedAsync(DataTypeContext context, SearchContainerState state, SearchIndexHandle handle, List<string> documentKeys, CancellationToken token)
        {
            Release(handle);
            if (documentKeys.Count == 0) return;
            MemoryContainer? container = _Core.FindContainer(context.Container);
            if (container == null) return;
            foreach (string key in documentKeys)
            {
                using (MemoryKeyLock held = await LockKeyAsync(context, container, key, token).ConfigureAwait(false))
                {
                    MemoryEntry? entry = _Core.Lookup(container, key);
                    if (entry != null && _Core.Remove(container, entry)) _Core.PublishDeleted(container, entry, "del");
                }
            }
        }

        /// <inheritdoc/>
        protected override Task AliasesChangedAsync(DataTypeContext context, SearchContainerState state, string alias, SearchIndexHandle? target, CancellationToken token)
        {
            return Task.CompletedTask;
        }

        /// <inheritdoc/>
        protected override async Task SynonymsChangedAsync(DataTypeContext context, SearchContainerState state, SearchIndexHandle handle, string groupId, List<string> terms, bool skipScan, CancellationToken token)
        {
            if (skipScan) return;
            List<string> order = KeysInDocumentOrder(handle);
            handle.Reset(handle.Definition);
            Release(handle);
            await BuildAsync(context, handle, order, token).ConfigureAwait(false);
        }

        /// <inheritdoc/>
        protected override Task DictionaryChangedAsync(DataTypeContext context, SearchContainerState state, string dictionary, List<string> added, List<string> removed, CancellationToken token)
        {
            return Task.CompletedTask;
        }

        #endregion

        #region Private-Methods

        private void OnEntry(MemoryContainer container, MemoryEntry entry, bool removed)
        {
            SearchIndexHandle[] handles = container.SearchState.Handles();
            if (handles.Length == 0) return;
            foreach (SearchIndexHandle handle in handles)
            {
                if (!handle.CoversKey(entry.Key)) continue;
                try
                {
                    SearchLoadedDocument? doc = removed ? null : LoadFor(handle, entry, _Core.ClockUnixMs);
                    Charge(handle, ApplyDocument(handle, entry.Key, doc));
                }
                catch (Exception)
                {
                    // Indexing must never fail the write; the failure counts in FT.INFO.
                }
            }
        }

        private void OnFlush(MemoryContainer container)
        {
            SearchContainerState state = container.SearchState;
            List<SearchIndexHandle> dropped;
            lock (state.Sync) dropped = state.ClearLocked();
            foreach (SearchIndexHandle handle in dropped)
            {
                handle.CancelBuild();
                state.Cursors.DropIndex(handle.Name);
                Release(handle);
            }
        }

        private void Charge(SearchIndexHandle handle, long delta)
        {
            if (delta == 0) return;
            lock (handle)
            {
                handle.ChargedBytes += delta;
            }
            if (delta > 0) _Core.Store.Accountant.Charge(delta);
            else _Core.Store.Accountant.Release(-delta);
        }

        private void Release(SearchIndexHandle handle)
        {
            long charged;
            lock (handle)
            {
                charged = handle.ChargedBytes;
                handle.ChargedBytes = 0;
            }
            if (charged > 0) _Core.Store.Accountant.Release(charged);
        }

        // What an index reads of a key's current value. The next expiry is that of any field, as in Load.
        private static SearchLoadedDocument? LoadFor(SearchIndexHandle handle, MemoryEntry entry, long nowMs)
        {
            MemoryHashValue? hash = entry.Value as MemoryHashValue;
            List<ByteKey>? wanted = hash == null ? null : handle.HashFields();
            if (hash == null || wanted == null || hash.MemberCount <= wanted.Count) return Load(entry, nowMs);
            SearchLoadedDocument? doc = LoadFields(entry, nowMs, wanted);
            if (doc == null || hash.FieldExpiryCount == 0) return doc;
            long next = 0;
            foreach (KeyValuePair<ByteKey, long> f in hash.FieldExpiries)
            {
                if (f.Value > nowMs && (next == 0 || f.Value < next)) next = f.Value;
            }
            doc.NextFieldExpiryMs = next;
            return doc;
        }

        private static SearchLoadedDocument? Load(MemoryEntry entry, long nowMs)
        {
            if (entry.Removed || entry.IsExpiredAt(nowMs)) return null;
            MemoryHashValue? hash = entry.Value as MemoryHashValue;
            if (hash != null)
            {
                SearchLoadedDocument doc = new SearchLoadedDocument(entry.Key, ValueTypeEnum.Hash, (int)Math.Min(hash.MemberCount, 1024));
                doc.ExpiresMs = entry.ExpiresAtMs;
                long next = 0;
                foreach (KeyValuePair<ByteKey, byte[]> f in hash.Fields)
                {
                    if (hash.FieldExpiryCount > 0)
                    {
                        long at;
                        if (hash.TryGetFieldExpiry(f.Key, out at) && at > 0)
                        {
                            if (at <= nowMs) continue;
                            if (next == 0 || at < next) next = at;
                        }
                    }
                    // The stored array itself, not a copy: a hash field's value is replaced on every write, never
                    // changed in place (HGET replies from the stored array too). An index keeps the values it reads
                    // for SORTBY, so a copy here was a second copy of every indexed value.
                    doc.Fields.Add(new KeyValuePair<byte[], byte[]>(f.Key.Bytes, f.Value));
                }
                doc.NextFieldExpiryMs = next;
                return doc;
            }
            MemoryJsonValue? json = entry.Value as MemoryJsonValue;
            if (json != null)
            {
                JsonValue? root = json.Document as JsonValue;
                if (root == null) return null;
                SearchLoadedDocument doc = new SearchLoadedDocument(entry.Key, ValueTypeEnum.Json);
                doc.ExpiresMs = entry.ExpiresAtMs;
                doc.Json = root;
                return doc;
            }
            return null;
        }

        /// <summary>
        /// Some fields of a key's current value: for a hash, the wanted fields that exist and have not expired, in
        /// the order asked for; a JSON document whole. Null for a missing, expired, or non-indexable value.
        /// </summary>
        private static SearchLoadedDocument? LoadFields(MemoryEntry entry, long nowMs, List<ByteKey> wanted)
        {
            if (entry.Removed || entry.IsExpiredAt(nowMs)) return null;
            MemoryHashValue? hash = entry.Value as MemoryHashValue;
            if (hash == null) return Load(entry, nowMs);
            SearchLoadedDocument doc = new SearchLoadedDocument(entry.Key, ValueTypeEnum.Hash, wanted.Count);
            doc.ExpiresMs = entry.ExpiresAtMs;
            long next = 0;
            foreach (ByteKey name in wanted)
            {
                byte[] stored;
                if (!hash.TryGet(name, out stored)) continue;
                if (hash.FieldExpiryCount > 0)
                {
                    long at;
                    if (hash.TryGetFieldExpiry(name, out at) && at > 0)
                    {
                        if (at <= nowMs) continue;
                        if (next == 0 || at < next) next = at;
                    }
                }
                // The stored array, as in Load.
                doc.Fields.Add(new KeyValuePair<byte[], byte[]>(name.Bytes, stored));
            }
            doc.NextFieldExpiryMs = next;
            return doc;
        }

        private Task<MemoryMultiLock> LockKeysReadAsync(MemoryContainer container, IReadOnlyList<string> keys, CancellationToken token)
        {
            return _InGate ? _Core.LockKeysReadInGateAsync(container, keys, token) : _Core.LockKeysReadAsync(container, keys, token);
        }

        private async Task<MemoryKeyLock> LockKeyAsync(DataTypeContext context, MemoryContainer container, string key, CancellationToken token)
        {
            if (_InGate) return await _Core.LockKeyInGateAsync(container, key, token).ConfigureAwait(false);
            return await _Core.LockKeyAsync(context, key, false, token).ConfigureAwait(false);
        }

        private async Task BuildAsync(DataTypeContext context, SearchIndexHandle handle, List<string> order, CancellationToken token)
        {
            MemoryContainer? container = _Core.FindContainer(context.Container);
            if (container == null) return;
            List<string> keys = new List<string>(order);
            HashSet<string> seen = new HashSet<string>(order, StringComparer.Ordinal);
            ValueTypeEnum wanted = handle.Definition.Target == SearchIndexTargetEnum.Json ? ValueTypeEnum.Json : ValueTypeEnum.Hash;
            foreach (MemoryEntry entry in container.SnapshotEntries())
            {
                if (entry.Removed || entry.ValueType != wanted || !handle.CoversKey(entry.Key)) continue;
                if (seen.Add(entry.Key)) keys.Add(entry.Key);
            }
            if (keys.Count == 0) return;
            long generation = handle.BeginBuild(keys.Count);
            if (keys.Count <= SynchronousBuildThreshold || _Core.InTransaction)
            {
                await IndexKeysAsync(context, container, _InGate, handle, keys, generation, token).ConfigureAwait(false);
                handle.EndBuild(generation);
                return;
            }
            DataTypeContext background = context;
            _ = Task.Run(async () =>
            {
                MemoryGateAudit.Detach();
                try
                {
                    await IndexKeysAsync(background, container, false, handle, keys, generation, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // A failed background build leaves the index partial; FT.INFO shows it.
                }
                finally
                {
                    handle.EndBuild(generation);
                }
            });
        }

        private async Task IndexKeysAsync(DataTypeContext context, MemoryContainer container, bool inGate, SearchIndexHandle handle, List<string> keys, long generation, CancellationToken token)
        {
            foreach (string key in keys)
            {
                if (handle.Generation != generation) return;
                if (_Core.InTransaction)
                {
                    IndexOne(container, handle, key);
                }
                else
                {
                    using (MemoryKeyLock held = inGate ? await _Core.LockKeyInGateAsync(container, key, token).ConfigureAwait(false) : await _Core.Store.LockKeyAsync(container, key, token).ConfigureAwait(false))
                    {
                        IndexOne(container, handle, key);
                    }
                }
                handle.Progress(generation, 1);
            }
        }

        private void IndexOne(MemoryContainer container, SearchIndexHandle handle, string key)
        {
            bool present = handle.Read(index => index.GetDocument(key) != null);
            if (present) return;
            MemoryEntry? entry = _Core.Store.GetEntryForWrite(container, key);
            if (entry == null) return;
            SearchLoadedDocument? doc = LoadFor(handle, entry, _Core.ClockUnixMs);
            if (doc == null) return;
            Charge(handle, ApplyDocument(handle, key, doc));
        }

        #endregion
    }
}
