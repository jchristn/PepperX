namespace PepperX.Core.Memory
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Search;
    using PepperX.Core.Memory.Engine;

    /// <summary>
    /// Query Engine commands (<see cref="ISearchEngine"/>, M11E) of the Memory engine.
    /// </summary>
    public sealed partial class MemoryDataTypeEngine
    {
        #region Private-Members-Search

        private MemorySearchOperations? _SearchOperations = null;
        private MemorySearchOperations? _IndexOperations = null;

        // Suggestions and settings are not part of an index and take the locks they need themselves.
        private MemorySearchOperations SearchOps
        {
            get
            {
                if (_SearchOperations == null) _SearchOperations = new MemorySearchOperations(_Core, false);
                return _SearchOperations;
            }
        }

        // An index changes with each write of a script, so a command on indexes keeps scripts out of the container while it runs.
        private async Task<TResult> OnIndexesAsync<TResult>(DataTypeContext context, Func<MemorySearchOperations, DataTypeContext, Task<TResult>> body, CancellationToken token)
        {
            context = Checked(context);
            if (_Core.InTransaction) return await body(SearchOps, context).ConfigureAwait(false);
            _IndexOperations ??= new MemorySearchOperations(_Core, true);
            MemoryGateAudit.Begin();
            while (true)
            {
                MemoryContainer container = _Core.EnsureContainer(context.Container);
                using (MemorySnapshotHold held = await _Core.EnterSnapshotAsync(container, token).ConfigureAwait(false))
                {
                    if (!container.Removed) return await body(_IndexOperations, context).ConfigureAwait(false);
                }
            }
        }

        #endregion

        #region Public-Methods-Search

        /// <inheritdoc/>
        public Task<OkResult> SearchCreateAsync(DataTypeContext context, SearchCreateRequest request, CancellationToken token = default)
        {
            return OnIndexesAsync(context, (ops, checkedContext) => ops.SearchCreateAsync(checkedContext, request, token), token);
        }

        /// <inheritdoc/>
        public Task<OkResult> SearchAlterAsync(DataTypeContext context, SearchAlterRequest request, CancellationToken token = default)
        {
            return OnIndexesAsync(context, (ops, checkedContext) => ops.SearchAlterAsync(checkedContext, request, token), token);
        }

        /// <inheritdoc/>
        public Task<OkResult> SearchDropIndexAsync(DataTypeContext context, SearchDropIndexRequest request, CancellationToken token = default)
        {
            return OnIndexesAsync(context, (ops, checkedContext) => ops.SearchDropIndexAsync(checkedContext, request, token), token);
        }

        /// <inheritdoc/>
        public Task<SearchValueResult> SearchInfoAsync(DataTypeContext context, SearchIndexNameRequest request, CancellationToken token = default)
        {
            return OnIndexesAsync(context, (ops, checkedContext) => ops.SearchInfoAsync(checkedContext, request, token), token);
        }

        /// <inheritdoc/>
        public Task<SearchListResult> SearchListAsync(DataTypeContext context, SearchListRequest request, CancellationToken token = default)
        {
            return OnIndexesAsync(context, (ops, checkedContext) => ops.SearchListAsync(checkedContext, request, token), token);
        }

        /// <inheritdoc/>
        public Task<SearchQueryResult> SearchQueryAsync(DataTypeContext context, SearchQueryRequest request, CancellationToken token = default)
        {
            return OnIndexesAsync(context, (ops, checkedContext) => ops.SearchQueryAsync(checkedContext, request, token), token);
        }

        /// <inheritdoc/>
        public Task<SearchQueryResult> SearchAggregateAsync(DataTypeContext context, SearchAggregateRequest request, CancellationToken token = default)
        {
            return OnIndexesAsync(context, (ops, checkedContext) => ops.SearchAggregateAsync(checkedContext, request, token), token);
        }

        /// <inheritdoc/>
        public Task<SearchValueResult> SearchHybridAsync(DataTypeContext context, SearchHybridRequest request, CancellationToken token = default)
        {
            return OnIndexesAsync(context, (ops, checkedContext) => ops.SearchHybridAsync(checkedContext, request, token), token);
        }

        /// <inheritdoc/>
        public Task<SearchQueryResult> SearchProfileAsync(DataTypeContext context, SearchProfileRequest request, CancellationToken token = default)
        {
            return OnIndexesAsync(context, (ops, checkedContext) => ops.SearchProfileAsync(checkedContext, request, token), token);
        }

        /// <inheritdoc/>
        public Task<SearchQueryResult> SearchCursorReadAsync(DataTypeContext context, SearchCursorRequest request, CancellationToken token = default)
        {
            return OnIndexesAsync(context, (ops, checkedContext) => ops.SearchCursorReadAsync(checkedContext, request, token), token);
        }

        /// <inheritdoc/>
        public Task<OkResult> SearchCursorDeleteAsync(DataTypeContext context, SearchCursorRequest request, CancellationToken token = default)
        {
            return OnIndexesAsync(context, (ops, checkedContext) => ops.SearchCursorDeleteAsync(checkedContext, request, token), token);
        }

        /// <inheritdoc/>
        public Task<CountResult> SearchCursorGcAsync(DataTypeContext context, SearchIndexNameRequest request, CancellationToken token = default)
        {
            return OnIndexesAsync(context, (ops, checkedContext) => ops.SearchCursorGcAsync(checkedContext, request, token), token);
        }

        /// <inheritdoc/>
        public Task<SearchExplainResult> SearchExplainAsync(DataTypeContext context, SearchExplainRequest request, CancellationToken token = default)
        {
            return OnIndexesAsync(context, (ops, checkedContext) => ops.SearchExplainAsync(checkedContext, request, token), token);
        }

        /// <inheritdoc/>
        public Task<SearchExplainResult> SearchExplainCliAsync(DataTypeContext context, SearchExplainRequest request, CancellationToken token = default)
        {
            return OnIndexesAsync(context, (ops, checkedContext) => ops.SearchExplainCliAsync(checkedContext, request, token), token);
        }

        /// <inheritdoc/>
        public Task<OkResult> SearchAliasAddAsync(DataTypeContext context, SearchAliasRequest request, CancellationToken token = default)
        {
            return OnIndexesAsync(context, (ops, checkedContext) => ops.SearchAliasAddAsync(checkedContext, request, token), token);
        }

        /// <inheritdoc/>
        public Task<OkResult> SearchAliasUpdateAsync(DataTypeContext context, SearchAliasRequest request, CancellationToken token = default)
        {
            return OnIndexesAsync(context, (ops, checkedContext) => ops.SearchAliasUpdateAsync(checkedContext, request, token), token);
        }

        /// <inheritdoc/>
        public Task<OkResult> SearchAliasDeleteAsync(DataTypeContext context, SearchAliasRequest request, CancellationToken token = default)
        {
            return OnIndexesAsync(context, (ops, checkedContext) => ops.SearchAliasDeleteAsync(checkedContext, request, token), token);
        }

        /// <inheritdoc/>
        public Task<SearchStringsResult> SearchAliasListAsync(DataTypeContext context, SearchIndexNameRequest request, CancellationToken token = default)
        {
            return OnIndexesAsync(context, (ops, checkedContext) => ops.SearchAliasListAsync(checkedContext, request, token), token);
        }

        /// <inheritdoc/>
        public Task<SearchStringsResult> SearchTagValuesAsync(DataTypeContext context, SearchTagValuesRequest request, CancellationToken token = default)
        {
            return OnIndexesAsync(context, (ops, checkedContext) => ops.SearchTagValuesAsync(checkedContext, request, token), token);
        }

        /// <inheritdoc/>
        public Task<SearchSpellCheckResult> SearchSpellCheckAsync(DataTypeContext context, SearchSpellCheckRequest request, CancellationToken token = default)
        {
            return OnIndexesAsync(context, (ops, checkedContext) => ops.SearchSpellCheckAsync(checkedContext, request, token), token);
        }

        /// <inheritdoc/>
        public Task<CountResult> SearchDictionaryAddAsync(DataTypeContext context, SearchDictionaryRequest request, CancellationToken token = default)
        {
            return OnIndexesAsync(context, (ops, checkedContext) => ops.SearchDictionaryAddAsync(checkedContext, request, token), token);
        }

        /// <inheritdoc/>
        public Task<CountResult> SearchDictionaryDeleteAsync(DataTypeContext context, SearchDictionaryRequest request, CancellationToken token = default)
        {
            return OnIndexesAsync(context, (ops, checkedContext) => ops.SearchDictionaryDeleteAsync(checkedContext, request, token), token);
        }

        /// <inheritdoc/>
        public Task<SearchStringsResult> SearchDictionaryDumpAsync(DataTypeContext context, SearchDictionaryRequest request, CancellationToken token = default)
        {
            return OnIndexesAsync(context, (ops, checkedContext) => ops.SearchDictionaryDumpAsync(checkedContext, request, token), token);
        }

        /// <inheritdoc/>
        public Task<OkResult> SearchSynonymUpdateAsync(DataTypeContext context, SearchSynonymUpdateRequest request, CancellationToken token = default)
        {
            return OnIndexesAsync(context, (ops, checkedContext) => ops.SearchSynonymUpdateAsync(checkedContext, request, token), token);
        }

        /// <inheritdoc/>
        public Task<SearchSynonymDumpResult> SearchSynonymDumpAsync(DataTypeContext context, SearchIndexNameRequest request, CancellationToken token = default)
        {
            return OnIndexesAsync(context, (ops, checkedContext) => ops.SearchSynonymDumpAsync(checkedContext, request, token), token);
        }

        /// <inheritdoc/>
        public Task<SearchConfigResult> SearchConfigGetAsync(DataTypeContext context, SearchConfigRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchConfigGetAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<SearchConfigResult> SearchConfigSetAsync(DataTypeContext context, SearchConfigRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchConfigSetAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<SearchConfigResult> SearchConfigHelpAsync(DataTypeContext context, SearchConfigRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchConfigHelpAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> SearchSuggestionAddAsync(DataTypeContext context, SearchSuggestionAddRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchSuggestionAddAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<SearchSuggestionsResult> SearchSuggestionGetAsync(DataTypeContext context, SearchSuggestionGetRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchSuggestionGetAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> SearchSuggestionDeleteAsync(DataTypeContext context, SearchSuggestionDeleteRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchSuggestionDeleteAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> SearchSuggestionLengthAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchSuggestionLengthAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<PepperX.Core.Models.SearchCatalogExport> SearchCatalogExportAsync(DataTypeContext context, CancellationToken token = default)
        {
            return OnIndexesAsync(context, (ops, checkedContext) => ops.SearchCatalogExportAsync(checkedContext, token), token);
        }

        #endregion
    }
}
