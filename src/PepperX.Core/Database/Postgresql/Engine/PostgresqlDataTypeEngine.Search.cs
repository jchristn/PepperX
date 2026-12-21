namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Search;
    using PepperX.Core.DataTypes.Search.Engine;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Query Engine commands (<see cref="ISearchEngine"/>, M11E) of the Durable engine; see
    /// <see cref="PostgresqlSearchOperations"/>.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Private-Members-Search

        private PostgresqlSearchOperations? _SearchOperations = null;
        private readonly object _SearchLock = new object();

        #endregion

        #region Internal-Members-Search

        /// <summary>
        /// The Query Engine host.
        /// </summary>
        internal PostgresqlSearchOperations SearchOps
        {
            get
            {
                if (_SearchOperations != null) return _SearchOperations;
                lock (_SearchLock)
                {
                    if (_SearchOperations == null) _SearchOperations = new PostgresqlSearchOperations(this);
                    return _SearchOperations;
                }
            }
        }

        #endregion

        #region Public-Methods-Search

        /// <inheritdoc/>
        public Task<OkResult> SearchCreateAsync(DataTypeContext context, SearchCreateRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            RefuseInTransaction("FT.CREATE");
            return SearchOps.SearchCreateAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<OkResult> SearchAlterAsync(DataTypeContext context, SearchAlterRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            RefuseInTransaction("FT.ALTER");
            return SearchOps.SearchAlterAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<OkResult> SearchDropIndexAsync(DataTypeContext context, SearchDropIndexRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            RefuseInTransaction("FT.DROPINDEX");
            return SearchOps.SearchDropIndexAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<SearchValueResult> SearchInfoAsync(DataTypeContext context, SearchIndexNameRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            return SearchOps.SearchInfoAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<SearchListResult> SearchListAsync(DataTypeContext context, SearchListRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            return SearchOps.SearchListAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<SearchQueryResult> SearchQueryAsync(DataTypeContext context, SearchQueryRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            return SearchOps.SearchQueryAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<SearchQueryResult> SearchAggregateAsync(DataTypeContext context, SearchAggregateRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            return SearchOps.SearchAggregateAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<SearchValueResult> SearchHybridAsync(DataTypeContext context, SearchHybridRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            return SearchOps.SearchHybridAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<SearchQueryResult> SearchProfileAsync(DataTypeContext context, SearchProfileRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            return SearchOps.SearchProfileAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<SearchQueryResult> SearchCursorReadAsync(DataTypeContext context, SearchCursorRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            return SearchOps.SearchCursorReadAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<OkResult> SearchCursorDeleteAsync(DataTypeContext context, SearchCursorRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            return SearchOps.SearchCursorDeleteAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> SearchCursorGcAsync(DataTypeContext context, SearchIndexNameRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            return SearchOps.SearchCursorGcAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<SearchExplainResult> SearchExplainAsync(DataTypeContext context, SearchExplainRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            return SearchOps.SearchExplainAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<SearchExplainResult> SearchExplainCliAsync(DataTypeContext context, SearchExplainRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            return SearchOps.SearchExplainCliAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<OkResult> SearchAliasAddAsync(DataTypeContext context, SearchAliasRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            RefuseInTransaction("FT.ALIASADD");
            return SearchOps.SearchAliasAddAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<OkResult> SearchAliasUpdateAsync(DataTypeContext context, SearchAliasRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            RefuseInTransaction("FT.ALIASUPDATE");
            return SearchOps.SearchAliasUpdateAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<OkResult> SearchAliasDeleteAsync(DataTypeContext context, SearchAliasRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            RefuseInTransaction("FT.ALIASDEL");
            return SearchOps.SearchAliasDeleteAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<SearchStringsResult> SearchAliasListAsync(DataTypeContext context, SearchIndexNameRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            return SearchOps.SearchAliasListAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<SearchStringsResult> SearchTagValuesAsync(DataTypeContext context, SearchTagValuesRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            return SearchOps.SearchTagValuesAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<SearchSpellCheckResult> SearchSpellCheckAsync(DataTypeContext context, SearchSpellCheckRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            return SearchOps.SearchSpellCheckAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> SearchDictionaryAddAsync(DataTypeContext context, SearchDictionaryRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            RefuseInTransaction("FT.DICTADD");
            return SearchOps.SearchDictionaryAddAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> SearchDictionaryDeleteAsync(DataTypeContext context, SearchDictionaryRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            RefuseInTransaction("FT.DICTDEL");
            return SearchOps.SearchDictionaryDeleteAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<SearchStringsResult> SearchDictionaryDumpAsync(DataTypeContext context, SearchDictionaryRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            return SearchOps.SearchDictionaryDumpAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<OkResult> SearchSynonymUpdateAsync(DataTypeContext context, SearchSynonymUpdateRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            RefuseInTransaction("FT.SYNUPDATE");
            return SearchOps.SearchSynonymUpdateAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<SearchSynonymDumpResult> SearchSynonymDumpAsync(DataTypeContext context, SearchIndexNameRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            return SearchOps.SearchSynonymDumpAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<SearchConfigResult> SearchConfigGetAsync(DataTypeContext context, SearchConfigRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            return SearchOps.SearchConfigGetAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<SearchConfigResult> SearchConfigSetAsync(DataTypeContext context, SearchConfigRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            RefuseInTransaction("FT.CONFIG SET");
            return SearchOps.SearchConfigSetAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<SearchConfigResult> SearchConfigHelpAsync(DataTypeContext context, SearchConfigRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            return SearchOps.SearchConfigHelpAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> SearchSuggestionAddAsync(DataTypeContext context, SearchSuggestionAddRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            return SearchOps.SearchSuggestionAddAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<SearchSuggestionsResult> SearchSuggestionGetAsync(DataTypeContext context, SearchSuggestionGetRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            return SearchOps.SearchSuggestionGetAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> SearchSuggestionDeleteAsync(DataTypeContext context, SearchSuggestionDeleteRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            return SearchOps.SearchSuggestionDeleteAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> SearchSuggestionLengthAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            return SearchOps.SearchSuggestionLengthAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<PepperX.Core.Models.SearchCatalogExport> SearchCatalogExportAsync(DataTypeContext context, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            return SearchOps.SearchCatalogExportAsync(context, token);
        }

        #region Private-Methods-Search

        // These change the catalog of the indexes in a transaction of their own, or the settings of this node, and change the indexes
        // of this node at once, which a script or MULTI that is undone, or run again, could not undo: they are refused there before
        // they change anything.
        private void RefuseInTransaction(string command)
        {
            PostgresqlEngineSession? ambient = _Ambient.Value;
            if (ambient != null && ReferenceEquals(ambient.Engine, this))
                throw new CommandException("ERR " + command + " is not allowed in a script or MULTI in Durable mode: its change cannot be undone with them. Run it on its own");
        }

        #endregion

        #endregion
    }
}
