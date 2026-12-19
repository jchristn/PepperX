namespace PepperX.Core.DataTypes.Search.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Search.Aggregate;
    using PepperX.Core.DataTypes.Search.Index;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// The Query Engine commands (D32) over per-index <see cref="MemorySearchIndex"/>es, shared by both modes. A host
    /// (<c>MemorySearchHost</c>, <c>PostgresqlSearchHost</c>) supplies the container state, keeps each index current
    /// (Memory: inside the write path under the key's stripe; Durable: from the change log PostgreSQL fills in the
    /// writing transaction), loads key values for returned fields, persists definitions, and runs background builds.
    /// Every index-scoped command resolves the index (or alias) first and only then raises a deferred argument error,
    /// as Redis does.
    /// </summary>
    internal abstract partial class SearchEngineBase : ISearchEngine
    {
        #region Internal-Members

        /// <summary>
        /// Keys loaded per batch when returning fields or building an index.
        /// </summary>
        internal int LoadBatchSize
        {
            get => _LoadBatchSize;
            set => _LoadBatchSize = Math.Clamp(value, 1, 100000);
        }

        /// <summary>
        /// A container with at most this many candidate keys is indexed before <c>FT.CREATE</c> returns; a larger one
        /// is indexed in the background with progress in <c>FT.INFO</c>.
        /// </summary>
        internal int SynchronousBuildThreshold
        {
            get => _SynchronousBuildThreshold;
            set => _SynchronousBuildThreshold = Math.Max(0, value);
        }

        #endregion

        #region Private-Members

        private int _LoadBatchSize = 1000;
        private int _SynchronousBuildThreshold = 10000;

        #endregion

        #region Protected-Methods-Hooks

        /// <summary>
        /// The container's search state (Durable: refreshed from PostgreSQL).
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>State.</returns>
        protected abstract Task<SearchContainerState> StateAsync(DataTypeContext context, CancellationToken token);

        /// <summary>
        /// Bring an index up to date before it is read: Memory expires due keys; Durable loads the cache, applies the
        /// change log, and re-reads keys whose expiry is due.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="state">Container state.</param>
        /// <param name="handle">Index.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        protected abstract Task PrepareAsync(DataTypeContext context, SearchContainerState state, SearchIndexHandle handle, CancellationToken token);

        /// <summary>
        /// Current values of keys (missing, expired, and non-indexable keys are left out).
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="keys">Keys.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Documents by key.</returns>
        protected abstract Task<Dictionary<string, SearchLoadedDocument>> LoadAsync(DataTypeContext context, IReadOnlyList<string> keys, CancellationToken token);

        /// <summary>
        /// Current values of keys, reading only some hash fields: <paramref name="hashFields"/> names the hash
        /// fields a caller will look at, or is null for whole documents. JSON documents are always whole. The
        /// default reads whole documents; Durable reads only the named fields from PostgreSQL.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="keys">Keys.</param>
        /// <param name="hashFields">Hash fields to read, or null for all.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Documents by key.</returns>
        protected virtual Task<Dictionary<string, SearchLoadedDocument>> LoadAsync(DataTypeContext context, IReadOnlyList<string> keys, HashSet<string>? hashFields, CancellationToken token)
        {
            return LoadAsync(context, keys, token);
        }

        /// <summary>
        /// Persist a new index (Durable) and start its build.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="state">Container state.</param>
        /// <param name="handle">Index.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        protected abstract Task CreatedAsync(DataTypeContext context, SearchContainerState state, SearchIndexHandle handle, CancellationToken token);

        /// <summary>
        /// Build an index with another definition or synonyms beside the index, and put it in the index's place when it is
        /// complete, so that a command that stops halfway changes nothing. False where that is not done, and the caller
        /// changes the index in place.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="handle">Index.</param>
        /// <param name="definition">New definition.</param>
        /// <param name="synonyms">New synonyms.</param>
        /// <param name="order">Indexed keys in document order.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the index was replaced.</returns>
        /// <exception cref="OperationCanceledException">The command stopped; the index is as it was.</exception>
        protected virtual Task<bool> RebuildAsideAsync(DataTypeContext context, SearchIndexHandle handle, SearchIndexDefinition definition, SearchSynonymMap synonyms, List<string> order, CancellationToken token)
        {
            return Task.FromResult(false);
        }

        /// <summary>
        /// Persist an altered definition (Durable) and rebuild (keys in <paramref name="order"/> first, to keep
        /// document order).
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="state">Container state.</param>
        /// <param name="handle">Index.</param>
        /// <param name="order">Previously indexed keys in document order.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        protected abstract Task AlteredAsync(DataTypeContext context, SearchContainerState state, SearchIndexHandle handle, List<string> order, CancellationToken token);

        /// <summary>
        /// Undo what is left of <see cref="CreatedAsync"/> when it did not finish.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="state">Container state.</param>
        /// <param name="handle">Index. No name leads to it any more.</param>
        /// <returns>Task.</returns>
        protected abstract Task DiscardedAsync(DataTypeContext context, SearchContainerState state, SearchIndexHandle handle);

        /// <summary>
        /// Remove a dropped index's persisted state (Durable) and, with <c>DD</c>, delete its documents' keys.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="state">Container state.</param>
        /// <param name="handle">Index.</param>
        /// <param name="documentKeys">The keys to delete (empty without <c>DD</c>).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        protected abstract Task DroppedAsync(DataTypeContext context, SearchContainerState state, SearchIndexHandle handle, List<string> documentKeys, CancellationToken token);

        /// <summary>
        /// Persist the change of one alias (Durable): it now points at <paramref name="target"/>, or at nothing.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="state">Container state.</param>
        /// <param name="alias">Alias.</param>
        /// <param name="target">The index it points at, or null when it was deleted.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        protected abstract Task AliasesChangedAsync(DataTypeContext context, SearchContainerState state, string alias, SearchIndexHandle? target, CancellationToken token);

        /// <summary>
        /// Persist an index's synonyms (Durable) and, unless <paramref name="skipScan"/>, re-index its documents.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="state">Container state.</param>
        /// <param name="handle">Index.</param>
        /// <param name="groupId">Changed group.</param>
        /// <param name="terms">Terms added.</param>
        /// <param name="skipScan">Do not re-index.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        protected abstract Task SynonymsChangedAsync(DataTypeContext context, SearchContainerState state, SearchIndexHandle handle, string groupId, List<string> terms, bool skipScan, CancellationToken token);

        /// <summary>
        /// Persist a dictionary change (Durable).
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="state">Container state.</param>
        /// <param name="dictionary">Dictionary.</param>
        /// <param name="added">Terms added.</param>
        /// <param name="removed">Terms removed.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        protected abstract Task DictionaryChangedAsync(DataTypeContext context, SearchContainerState state, string dictionary, List<string> added, List<string> removed, CancellationToken token);

        /// <summary>
        /// Bring the counters <c>FT.INFO</c> reports up to date where they are kept outside the index (Durable). Nothing by default.
        /// </summary>
        /// <param name="state">Container state.</param>
        /// <param name="handle">Index.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        protected virtual Task CountersAsync(SearchContainerState state, SearchIndexHandle handle, CancellationToken token)
        {
            return Task.CompletedTask;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The document an index should hold for a key's current value, or null when the key is missing, of a type the
        /// index does not cover, outside its prefixes, or rejected by its <c>FILTER</c>.
        /// </summary>
        /// <param name="handle">Index.</param>
        /// <param name="loaded">Current value, or null.</param>
        /// <returns>Document or null.</returns>
        internal static ISearchDocument? DocumentFor(SearchIndexHandle handle, SearchLoadedDocument? loaded)
        {
            if (loaded == null) return null;
            if (!handle.CoversKey(loaded.Key)) return null;
            ISearchDocument? doc = loaded.ToSearchDocument(handle.Definition.Target);
            if (doc == null) return null;
            ApplyExpression? filter = handle.Filter();
            if (filter != null && !PassesFilter(filter, handle, loaded, doc)) return null;
            return doc;
        }

        /// <summary>
        /// Apply a key's current value to an index (index, re-index, or remove).
        /// </summary>
        /// <param name="handle">Index.</param>
        /// <param name="key">Key.</param>
        /// <param name="loaded">Current value, or null when the key is gone.</param>
        /// <returns>Change in the index's estimated bytes.</returns>
        internal static long ApplyDocument(SearchIndexHandle handle, string key, SearchLoadedDocument? loaded)
        {
            if (loaded != null && !handle.CoversKey(key)) return 0;
            ISearchDocument? doc;
            try
            {
                doc = DocumentFor(handle, loaded);
            }
            catch (SearchFilterLimitException e)
            {
                return handle.Fail(key, e.Message);
            }
            long delta = handle.Apply(key, doc, doc != null && loaded != null ? loaded.DueMs : 0);
            JsonSearchDocument? json = doc as JsonSearchDocument;
            if (json != null) json.Detach();
            return delta;
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Resolve an index by name or alias, or throw Redis's not-found error.
        /// </summary>
        /// <param name="state">Container state.</param>
        /// <param name="name">Name or alias.</param>
        /// <returns>Index.</returns>
        protected static SearchIndexHandle Require(SearchContainerState state, string name)
        {
            SearchIndexHandle? handle = state.Resolve(name);
            if (handle == null) throw new CommandException(SearchErrors.IndexNotFound(name));
            return handle;
        }

        /// <summary>
        /// Load documents in batches.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="keys">Keys.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Documents by key.</returns>
        protected Task<Dictionary<string, SearchLoadedDocument>> LoadManyAsync(DataTypeContext context, IReadOnlyList<string> keys, CancellationToken token)
        {
            return LoadManyAsync(context, keys, null, token);
        }

        /// <summary>
        /// Load documents in batches, reading only some hash fields.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="keys">Keys.</param>
        /// <param name="hashFields">Hash fields to read, or null for all.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Documents by key.</returns>
        protected async Task<Dictionary<string, SearchLoadedDocument>> LoadManyAsync(DataTypeContext context, IReadOnlyList<string> keys, HashSet<string>? hashFields, CancellationToken token)
        {
            if (keys.Count <= _LoadBatchSize) return await LoadAsync(context, keys, hashFields, token).ConfigureAwait(false);
            Dictionary<string, SearchLoadedDocument> all = new Dictionary<string, SearchLoadedDocument>(keys.Count, StringComparer.Ordinal);
            for (int i = 0; i < keys.Count; i += _LoadBatchSize)
            {
                List<string> batch = new List<string>();
                for (int j = i; j < keys.Count && j < i + _LoadBatchSize; j++) batch.Add(keys[j]);
                Dictionary<string, SearchLoadedDocument> part = await LoadAsync(context, batch, hashFields, token).ConfigureAwait(false);
                foreach (KeyValuePair<string, SearchLoadedDocument> kv in part) all[kv.Key] = kv.Value;
            }
            return all;
        }

        /// <summary>
        /// The keys an index holds, in document order.
        /// </summary>
        /// <param name="handle">Index.</param>
        /// <returns>Keys.</returns>
        protected static List<string> KeysInDocumentOrder(SearchIndexHandle handle)
        {
            return handle.Read(index =>
            {
                List<string> keys = new List<string>(index.DocumentCount);
                foreach (SearchDocumentMetadata md in index.Documents()) keys.Add(md.Key);
                return keys;
            });
        }

        /// <summary>
        /// UTF-8 bytes of a string.
        /// </summary>
        /// <param name="s">Text.</param>
        /// <returns>Bytes.</returns>
        protected static byte[] Utf8(string s)
        {
            return Encoding.UTF8.GetBytes(s);
        }

        #endregion

        #region Private-Methods

        private static bool Reads(ApplyExpression filter, string name)
        {
            foreach (string property in filter.Properties) if (String.Equals(property, name, StringComparison.Ordinal)) return true;
            return false;
        }

        private static bool PassesFilter(ApplyExpression filter, SearchIndexHandle handle, SearchLoadedDocument loaded, ISearchDocument doc)
        {
            // A stop in here would leave the index without a value that is already stored.
            AggregateRow row = CommandBudget.Under(null, () => FilterRow(filter, handle, loaded, doc));
            long size = 0;
            foreach (string name in filter.Properties) size += row.Get(name)?.Text?.Length ?? 0;
            try
            {
                return CommandBudget.Under(new SearchFilterBudget(2 * size), () => filter.Evaluate(row).BoolTest());
            }
            catch (SearchExpressionException)
            {
                return false;
            }
        }

        private static AggregateRow FilterRow(ApplyExpression filter, SearchIndexHandle handle, SearchLoadedDocument loaded, ISearchDocument doc)
        {
            AggregateRow row = new AggregateRow();
            row.Key = loaded.Key;
            row.Set("__key", loaded.Key);
            if (loaded.ValueType == PepperX.Core.Enums.ValueTypeEnum.Hash)
            {
                foreach (KeyValuePair<byte[], byte[]> f in loaded.Fields)
                {
                    string name = Encoding.UTF8.GetString(f.Key);
                    if (Reads(filter, name)) row.Set(name, Encoding.UTF8.GetString(f.Value));
                }
            }
            foreach (SearchFieldDefinition field in handle.Definition.Fields)
            {
                if (!Reads(filter, field.Name)) continue;
                IReadOnlyList<SearchFieldValue> values;
                if (!doc.TryGetValues(field.Path, out values) || values.Count == 0) continue;
                SearchFieldValue v = values[0];
                if (v.Number.HasValue) row.Set(field.Name, v.Number.Value);
                else if (v.Text != null) row.Set(field.Name, v.Text);
            }
            return row;
        }

        #endregion
    }
}
