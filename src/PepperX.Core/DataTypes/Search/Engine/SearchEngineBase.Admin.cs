namespace PepperX.Core.DataTypes.Search.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.DataTypes.Search.Index;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Index administration: <c>FT.CREATE</c>, <c>FT.ALTER</c>, <c>FT.DROPINDEX</c>, <c>FT.INFO</c>, <c>FT._LIST</c>,
    /// aliases, dictionaries, synonyms, <c>FT.TAGVALS</c>, <c>FT.CONFIG</c>, and the suggestion commands.
    /// </summary>
    internal abstract partial class SearchEngineBase
    {
        #region Public-Methods-Admin

        /// <inheritdoc/>
        public async Task<OkResult> SearchCreateAsync(DataTypeContext context, SearchCreateRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (context.Container.DatabaseIndex.HasValue && context.Container.DatabaseIndex.Value != 0) throw new CommandException(SearchErrors.CreateNotDbZero);
            SearchIndexDefinition definition = request.Definition ?? throw new CommandException(SearchErrors.ParseArgs("No schema"));
            SearchContainerState state = await StateAsync(context, token).ConfigureAwait(false);
            List<byte[]> args = new List<byte[]>();
            if (request.Arguments != null) for (int i = 0; i < request.Arguments.Count; i++) args.Add(request.Arguments.Bytes(i));
            SearchIndexHandle handle = new SearchIndexHandle(request.IndexName, definition, args);
            lock (state.Sync)
            {
                if (state.HasIndexLocked(request.IndexName)) throw new CommandException(SearchSchemaParser.IndexExistsError);
                state.AddLocked(handle);
            }
            handle.CountAdmin();
            try
            {
                await CreatedAsync(context, state, handle, token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                lock (state.Sync) state.RemoveLocked(handle.Name);
                handle.CancelBuild();
                await DiscardedAsync(context, state, handle).ConfigureAwait(false);
                throw;
            }
            return new OkResult();
        }

        /// <inheritdoc/>
        public async Task<OkResult> SearchAlterAsync(DataTypeContext context, SearchAlterRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            SearchContainerState state = await StateAsync(context, token).ConfigureAwait(false);
            SearchIndexHandle handle = Require(state, request.IndexName);
            request.ThrowIfArgumentError();
            CommandArguments args = request.Arguments ?? throw new CommandException(SearchErrors.AlterNoFields);
            SearchIndexDefinition altered = SearchSchemaParser.ParseAlter(handle.Definition, args);
            List<byte[]> raw = new List<byte[]>();
            for (int i = 0; i < args.Count; i++) raw.Add(args.Bytes(i));
            List<string> order = KeysInDocumentOrder(handle);
            if (await RebuildAsideAsync(context, handle, altered, handle.Synonyms, order, token).ConfigureAwait(false))
            {
                handle.AlterArguments.Add(raw);
                handle.CountAdmin();
                return new OkResult();
            }
            CommandBudget.BeginChange();
            handle.AlterArguments.Add(raw);
            handle.Reset(altered);
            handle.CountAdmin();
            // From the reset on the index has to be filled again, whatever happens to the caller.
            await AlteredAsync(context, state, handle, order, CancellationToken.None).ConfigureAwait(false);
            return new OkResult();
        }

        /// <inheritdoc/>
        public async Task<OkResult> SearchDropIndexAsync(DataTypeContext context, SearchDropIndexRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            SearchContainerState state = await StateAsync(context, token).ConfigureAwait(false);
            SearchIndexHandle handle = Require(state, request.IndexName);
            request.ThrowIfArgumentError();
            if (request.DeleteDocuments) await PrepareAsync(context, state, handle, token).ConfigureAwait(false);
            List<string> keys = request.DeleteDocuments ? KeysInDocumentOrder(handle) : new List<string>();
            lock (state.Sync) state.RemoveLocked(handle.Name);
            handle.CancelBuild();
            state.Cursors.DropIndex(handle.Name);
            await DroppedAsync(context, state, handle, keys, CancellationToken.None).ConfigureAwait(false);
            return new OkResult();
        }

        /// <inheritdoc/>
        public async Task<SearchValueResult> SearchInfoAsync(DataTypeContext context, SearchIndexNameRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            SearchContainerState state = await StateAsync(context, token).ConfigureAwait(false);
            SearchIndexHandle handle = Require(state, request.IndexName);
            request.ThrowIfArgumentError();
            await PrepareAsync(context, state, handle, token).ConfigureAwait(false);
            await CountersAsync(state, handle, token).ConfigureAwait(false);
            SearchValue resp2 = SearchInfoBuilder.Build(state, handle);
            return new SearchValueResult { Value = resp2, Resp3Value = SearchInfoBuilder.Resp3Layout(resp2, handle.Definition) };
        }

        /// <inheritdoc/>
        public async Task<SearchListResult> SearchListAsync(DataTypeContext context, SearchListRequest request, CancellationToken token = default)
        {
            SearchContainerState state = await StateAsync(context, token).ConfigureAwait(false);
            SearchListResult result = new SearchListResult();
            lock (state.Sync)
            {
                foreach (string name in state.NamesLocked()) result.Names.Add(Utf8(name));
            }
            return result;
        }

        /// <inheritdoc/>
        public async Task<OkResult> SearchAliasAddAsync(DataTypeContext context, SearchAliasRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            SearchContainerState state = await StateAsync(context, token).ConfigureAwait(false);
            SearchIndexHandle changed;
            lock (state.Sync)
            {
                SearchIndexHandle? target = state.Get(request.IndexName);
                if (target == null) throw new CommandException(SearchErrors.IndexNotFound(request.IndexName));
                if (state.HasIndexLocked(request.Alias)) throw new CommandException(SearchErrors.AliasConflict);
                if (state.AliasTargetLocked(request.Alias) != null) throw new CommandException(SearchErrors.AliasExists);
                state.SetAliasLocked(request.Alias, target);
                target.CountAdmin();
                changed = target;
            }
            await AliasesChangedAsync(context, state, request.Alias, changed, token).ConfigureAwait(false);
            return new OkResult();
        }

        /// <inheritdoc/>
        public async Task<OkResult> SearchAliasUpdateAsync(DataTypeContext context, SearchAliasRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            SearchContainerState state = await StateAsync(context, token).ConfigureAwait(false);
            SearchIndexHandle changed;
            lock (state.Sync)
            {
                SearchIndexHandle? target = state.Get(request.IndexName);
                if (target == null) throw new CommandException(SearchErrors.IndexNotFound(request.IndexName));
                if (state.HasIndexLocked(request.Alias)) throw new CommandException(SearchErrors.AliasConflict);
                state.SetAliasLocked(request.Alias, target);
                target.CountAdmin();
                changed = target;
            }
            await AliasesChangedAsync(context, state, request.Alias, changed, token).ConfigureAwait(false);
            return new OkResult();
        }

        /// <inheritdoc/>
        public async Task<OkResult> SearchAliasDeleteAsync(DataTypeContext context, SearchAliasRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            SearchContainerState state = await StateAsync(context, token).ConfigureAwait(false);
            lock (state.Sync)
            {
                if (state.AliasTargetLocked(request.Alias) == null) throw new CommandException(SearchErrors.AliasDoesNotExist);
                state.RemoveAliasLocked(request.Alias);
            }
            await AliasesChangedAsync(context, state, request.Alias, null, token).ConfigureAwait(false);
            return new OkResult();
        }

        /// <inheritdoc/>
        public async Task<SearchStringsResult> SearchAliasListAsync(DataTypeContext context, SearchIndexNameRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            SearchContainerState state = await StateAsync(context, token).ConfigureAwait(false);
            SearchStringsResult result = new SearchStringsResult();
            lock (state.Sync)
            {
                SearchIndexHandle? handle = state.Get(request.IndexName);
                if (handle == null) throw new CommandException(SearchErrors.IndexNotFound(request.IndexName));
                foreach (string alias in handle.Aliases) result.Values.Add(Utf8(alias));
            }
            return result;
        }

        /// <inheritdoc/>
        public async Task<SearchStringsResult> SearchTagValuesAsync(DataTypeContext context, SearchTagValuesRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            SearchContainerState state = await StateAsync(context, token).ConfigureAwait(false);
            SearchIndexHandle handle = Require(state, request.IndexName);
            request.ThrowIfArgumentError();
            SearchFieldDefinition? field = handle.Definition.GetField(request.FieldName);
            if (field == null) throw new CommandException(SearchErrors.NoSuchField);
            if ((field.Type & SearchFieldTypeEnum.Tag) == 0) throw new CommandException(SearchErrors.NotATagField);
            await PrepareAsync(context, state, handle, token).ConfigureAwait(false);
            SearchStringsResult result = new SearchStringsResult();
            IReadOnlyList<KeyValuePair<string, int>> values = handle.Read(index => index.TagValues(request.FieldName));
            foreach (KeyValuePair<string, int> kv in values) result.Values.Add(Utf8(kv.Key));
            return result;
        }

        /// <inheritdoc/>
        public async Task<CountResult> SearchDictionaryAddAsync(DataTypeContext context, SearchDictionaryRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            SearchContainerState state = await StateAsync(context, token).ConfigureAwait(false);
            List<string> added = new List<string>();
            lock (state.Sync)
            {
                SortedSet<string> terms = state.DictionaryLocked(request.Dictionary, true)!;
                foreach (byte[] raw in request.Terms)
                {
                    string term = Encoding.UTF8.GetString(raw);
                    if (terms.Add(term)) added.Add(term);
                }
                if (terms.Count == 0) state.DropDictionaryLocked(request.Dictionary);
            }
            if (added.Count > 0) await DictionaryChangedAsync(context, state, request.Dictionary, added, new List<string>(), token).ConfigureAwait(false);
            return new CountResult { Count = added.Count };
        }

        /// <inheritdoc/>
        public async Task<CountResult> SearchDictionaryDeleteAsync(DataTypeContext context, SearchDictionaryRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            SearchContainerState state = await StateAsync(context, token).ConfigureAwait(false);
            List<string> removed = new List<string>();
            lock (state.Sync)
            {
                SortedSet<string>? terms = state.DictionaryLocked(request.Dictionary, false);
                if (terms != null)
                {
                    foreach (byte[] raw in request.Terms)
                    {
                        string term = Encoding.UTF8.GetString(raw);
                        if (terms.Remove(term)) removed.Add(term);
                    }
                    if (terms.Count == 0) state.DropDictionaryLocked(request.Dictionary);
                }
            }
            if (removed.Count > 0) await DictionaryChangedAsync(context, state, request.Dictionary, new List<string>(), removed, token).ConfigureAwait(false);
            return new CountResult { Count = removed.Count };
        }

        /// <inheritdoc/>
        public async Task<SearchStringsResult> SearchDictionaryDumpAsync(DataTypeContext context, SearchDictionaryRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            SearchContainerState state = await StateAsync(context, token).ConfigureAwait(false);
            SearchStringsResult result = new SearchStringsResult();
            lock (state.Sync)
            {
                SortedSet<string>? terms = state.DictionaryLocked(request.Dictionary, false);
                if (terms != null) foreach (string t in terms) result.Values.Add(Utf8(t));
            }
            return result;
        }

        /// <inheritdoc/>
        public async Task<OkResult> SearchSynonymUpdateAsync(DataTypeContext context, SearchSynonymUpdateRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            SearchContainerState state = await StateAsync(context, token).ConfigureAwait(false);
            SearchIndexHandle handle = Require(state, request.IndexName);
            request.ThrowIfArgumentError();
            List<string> terms = new List<string>();
            foreach (byte[] raw in request.Terms) terms.Add(Encoding.UTF8.GetString(raw));
            if (!request.SkipInitialScan)
            {
                SearchSynonymMap changed = handle.Synonyms.Copy();
                changed.Add(request.GroupId, terms);
                if (await RebuildAsideAsync(context, handle, handle.Definition, changed, KeysInDocumentOrder(handle), token).ConfigureAwait(false))
                {
                    handle.CountAdmin();
                    return new OkResult();
                }
            }
            CommandBudget.BeginChange();
            SearchSynonymMap map = handle.Synonyms;
            map.Add(request.GroupId, terms);
            handle.SetSynonyms(map);
            handle.CountAdmin();
            await SynonymsChangedAsync(context, state, handle, request.GroupId, terms, request.SkipInitialScan, CancellationToken.None).ConfigureAwait(false);
            return new OkResult();
        }

        /// <inheritdoc/>
        public async Task<SearchSynonymDumpResult> SearchSynonymDumpAsync(DataTypeContext context, SearchIndexNameRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            SearchContainerState state = await StateAsync(context, token).ConfigureAwait(false);
            SearchIndexHandle handle = Require(state, request.IndexName);
            request.ThrowIfArgumentError();
            SearchSynonymDumpResult result = new SearchSynonymDumpResult();
            foreach (KeyValuePair<string, List<string>> kv in handle.Synonyms.Dump())
            {
                result.Terms.Add(new SearchSynonymTerm { Term = Utf8(kv.Key), GroupIds = kv.Value });
            }
            return result;
        }

        /// <inheritdoc/>
        public async Task<PepperX.Core.Models.SearchCatalogExport> SearchCatalogExportAsync(DataTypeContext context, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            SearchContainerState state = await StateAsync(context, token).ConfigureAwait(false);
            PepperX.Core.Models.SearchCatalogExport export = new PepperX.Core.Models.SearchCatalogExport();
            lock (state.Sync)
            {
                foreach (string name in state.NamesLocked())
                {
                    SearchIndexHandle? handle = state.Get(name);
                    if (handle == null) continue;
                    PepperX.Core.Models.SearchCatalogIndex index = new PepperX.Core.Models.SearchCatalogIndex { Name = handle.Name };
                    foreach (byte[] arg in handle.CreateArguments) index.CreateArguments.Add(Convert.ToBase64String(arg));
                    foreach (List<byte[]> alter in handle.AlterArguments)
                    {
                        List<string> encoded = new List<string>(alter.Count);
                        foreach (byte[] arg in alter) encoded.Add(Convert.ToBase64String(arg));
                        index.AlterArguments.Add(encoded);
                    }
                    index.Aliases.AddRange(handle.Aliases);
                    foreach (KeyValuePair<string, List<string>> group in handle.Synonyms.Groups()) index.SynonymGroups[group.Key] = group.Value;
                    export.Indexes.Add(index);
                }
                export.Dictionaries = state.DictionariesLocked();
            }
            return export;
        }

        /// <inheritdoc/>
        public Task<SearchConfigResult> SearchConfigGetAsync(DataTypeContext context, SearchConfigRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return Task.FromResult(ConfigOptions(request.Option));
        }

        /// <inheritdoc/>
        public Task<SearchConfigResult> SearchConfigSetAsync(DataTypeContext context, SearchConfigRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (request.Values.Count == 0) throw new CommandException(SearchErrors.ParseArgs("Need an argument for " + request.Option));
            string? error = SearchConfiguration.Set(request.Option, request.Values[0]);
            if (error != null) throw new CommandException(error);
            return Task.FromResult(new SearchConfigResult { ExcessArguments = request.Values.Count > 1 });
        }

        /// <inheritdoc/>
        public Task<SearchConfigResult> SearchConfigHelpAsync(DataTypeContext context, SearchConfigRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return Task.FromResult(ConfigOptions(request.Option));
        }

        /// <inheritdoc/>
        public Task<CountResult> SearchSuggestionAddAsync(DataTypeContext context, SearchSuggestionAddRequest request, CancellationToken token = default)
        {
            throw new CommandException(SuggestionsUnsupported);
        }

        /// <inheritdoc/>
        public Task<SearchSuggestionsResult> SearchSuggestionGetAsync(DataTypeContext context, SearchSuggestionGetRequest request, CancellationToken token = default)
        {
            throw new CommandException(SuggestionsUnsupported);
        }

        /// <inheritdoc/>
        public Task<CountResult> SearchSuggestionDeleteAsync(DataTypeContext context, SearchSuggestionDeleteRequest request, CancellationToken token = default)
        {
            throw new CommandException(SuggestionsUnsupported);
        }

        /// <inheritdoc/>
        public Task<CountResult> SearchSuggestionLengthAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            throw new CommandException(SuggestionsUnsupported);
        }

        #endregion

        #region Private-Methods-Admin

        private static string SuggestionsUnsupported => "ERR the FT.SUG* suggestion dictionaries are not supported";

        private static SearchConfigResult ConfigOptions(string pattern)
        {
            SearchConfigResult result = new SearchConfigResult();
            foreach (SearchConfigEntry e in SearchConfiguration.All())
            {
                if (pattern != "*" && !String.Equals(pattern, e.Name, StringComparison.OrdinalIgnoreCase)) continue;
                result.Options.Add(new SearchConfigOption { Name = e.Name, Value = e.Value, Description = e.Description });
            }
            return result;
        }

        #endregion
    }
}
