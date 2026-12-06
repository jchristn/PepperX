namespace PepperX.Core.Memory
{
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

        private MemorySearchOperations SearchOps
        {
            get
            {
                if (_SearchOperations == null) _SearchOperations = new MemorySearchOperations(_Core);
                return _SearchOperations;
            }
        }

        #endregion

        #region Public-Methods-Search

        /// <inheritdoc/>
        public Task<OkResult> SearchCreateAsync(DataTypeContext context, SearchCreateRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchCreateAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<OkResult> SearchAlterAsync(DataTypeContext context, SearchAlterRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchAlterAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<OkResult> SearchDropIndexAsync(DataTypeContext context, SearchDropIndexRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchDropIndexAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<SearchValueResult> SearchInfoAsync(DataTypeContext context, SearchIndexNameRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchInfoAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<SearchListResult> SearchListAsync(DataTypeContext context, SearchListRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchListAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<SearchQueryResult> SearchQueryAsync(DataTypeContext context, SearchQueryRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchQueryAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<SearchQueryResult> SearchAggregateAsync(DataTypeContext context, SearchAggregateRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchAggregateAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<SearchValueResult> SearchHybridAsync(DataTypeContext context, SearchHybridRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchHybridAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<SearchQueryResult> SearchProfileAsync(DataTypeContext context, SearchProfileRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchProfileAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<SearchQueryResult> SearchCursorReadAsync(DataTypeContext context, SearchCursorRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchCursorReadAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<OkResult> SearchCursorDeleteAsync(DataTypeContext context, SearchCursorRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchCursorDeleteAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> SearchCursorGcAsync(DataTypeContext context, SearchIndexNameRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchCursorGcAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<SearchExplainResult> SearchExplainAsync(DataTypeContext context, SearchExplainRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchExplainAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<SearchExplainResult> SearchExplainCliAsync(DataTypeContext context, SearchExplainRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchExplainCliAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<OkResult> SearchAliasAddAsync(DataTypeContext context, SearchAliasRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchAliasAddAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<OkResult> SearchAliasUpdateAsync(DataTypeContext context, SearchAliasRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchAliasUpdateAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<OkResult> SearchAliasDeleteAsync(DataTypeContext context, SearchAliasRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchAliasDeleteAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<SearchStringsResult> SearchAliasListAsync(DataTypeContext context, SearchIndexNameRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchAliasListAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<SearchStringsResult> SearchTagValuesAsync(DataTypeContext context, SearchTagValuesRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchTagValuesAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<SearchSpellCheckResult> SearchSpellCheckAsync(DataTypeContext context, SearchSpellCheckRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchSpellCheckAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> SearchDictionaryAddAsync(DataTypeContext context, SearchDictionaryRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchDictionaryAddAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> SearchDictionaryDeleteAsync(DataTypeContext context, SearchDictionaryRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchDictionaryDeleteAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<SearchStringsResult> SearchDictionaryDumpAsync(DataTypeContext context, SearchDictionaryRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchDictionaryDumpAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<OkResult> SearchSynonymUpdateAsync(DataTypeContext context, SearchSynonymUpdateRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchSynonymUpdateAsync(Checked(context), request, token);
        }

        /// <inheritdoc/>
        public Task<SearchSynonymDumpResult> SearchSynonymDumpAsync(DataTypeContext context, SearchIndexNameRequest request, CancellationToken token = default)
        {
            return SearchOps.SearchSynonymDumpAsync(Checked(context), request, token);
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

        #endregion
    }
}
