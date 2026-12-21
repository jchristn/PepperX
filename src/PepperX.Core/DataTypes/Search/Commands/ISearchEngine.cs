namespace PepperX.Core.DataTypes.Search
{
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// The Query Engine contract (D32): one operation per <c>FT.*</c> command RediSearch 8.12.1 ships to clients,
    /// mirroring the per-family engine contracts. It is not part of <see cref="IDataTypeEngine"/>; an engine that
    /// supports search implements both, and <see cref="SearchCommandParser"/> casts to it.
    /// <para>Index-scoped operations resolve <see cref="SearchRequest.IndexName"/> (or an alias) first, replying
    /// <see cref="SearchErrors.IndexNotFound"/>, and only then call <see cref="SearchRequest.ThrowIfArgumentError"/>,
    /// because that is the order Redis checks in. Errors are <see cref="PepperX.Core.Exceptions.CommandException"/>
    /// with Redis's exact text; <see cref="SearchErrors"/> holds them.</para>
    /// </summary>
    public interface ISearchEngine
    {
        /// <summary>
        /// <c>FT.CREATE</c>: create an index from <see cref="SearchCreateRequest.Definition"/> and start the initial scan (unless <c>SKIPINITIALSCAN</c>).
        /// </summary>
        /// <remarks>Complexity: O(K) to create plus the background scan of the keys under the prefixes. Memory: same. Durable: same, the definition is persisted. Errors: <c>SEARCH_INDEX_EXISTS Index already exists</c>; <see cref="SearchErrors.CreateNotDbZero"/> on a database other than 0.</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<OkResult> SearchCreateAsync(DataTypeContext context, SearchCreateRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT.ALTER</c>: add fields to an index (<see cref="SearchSchemaParser.ParseAlter"/>), then rescan unless <c>SKIPINITIALSCAN</c>.
        /// </summary>
        /// <remarks>Complexity: O(N) keys rescanned. Memory and Durable: same. Errors: <see cref="SearchErrors.IndexNotFound"/>, then <see cref="SearchRequest.ArgumentError"/>, then the schema errors.</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<OkResult> SearchAlterAsync(DataTypeContext context, SearchAlterRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT.DROPINDEX</c>: drop an index, and with <c>DD</c> its documents.
        /// </summary>
        /// <remarks>Complexity: O(1), or O(N) documents with <c>DD</c>. Memory and Durable: same. Errors: <see cref="SearchErrors.IndexNotFound"/>, then <see cref="SearchRequest.ArgumentError"/> (<see cref="SearchErrors.ArgUnrecognized"/>).</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<OkResult> SearchDropIndexAsync(DataTypeContext context, SearchDropIndexRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT.INFO</c>: the index's definition and statistics, as RediSearch's <c>fillReplyWithIndexInfo</c> map.
        /// </summary>
        /// <remarks>Complexity: O(1) plus O(fields). Memory and Durable: same. Errors: <see cref="SearchErrors.IndexNotFound"/>.</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SearchValueResult> SearchInfoAsync(DataTypeContext context, SearchIndexNameRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT._LIST</c>: the names of all indexes.
        /// </summary>
        /// <remarks>Complexity: O(N) indexes. Memory and Durable: same. Errors: None beyond parsing.</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SearchListResult> SearchListAsync(DataTypeContext context, SearchListRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT.SEARCH</c>: run a query and return keys, scores, and fields.
        /// </summary>
        /// <remarks>Complexity: O(N) matched documents for the query, plus sorting. Memory: index in memory. Durable: posting lists read from the store. Errors: <see cref="SearchErrors.IndexNotFound"/>, then <see cref="SearchRequest.ArgumentError"/>, then query syntax and validation errors (<c>SEARCH_SYNTAX</c>, <c>SEARCH_QUERY_BAD</c>, <c>SEARCH_PARAM_NOT_FOUND</c>, ...).</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SearchQueryResult> SearchQueryAsync(DataTypeContext context, SearchQueryRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT.AGGREGATE</c>: run a query through the pipeline steps; with <c>WITHCURSOR</c> the result carries a cursor id.
        /// </summary>
        /// <remarks>Complexity: O(N) matched documents times the steps. Memory and Durable: as FT.SEARCH. Errors: <see cref="SearchErrors.IndexNotFound"/>, then <see cref="SearchRequest.ArgumentError"/>, then query and pipeline errors (<c>SEARCH_REDUCER_NOT_FOUND</c>, <c>SEARCH_EXPR</c>, <c>SEARCH_PROP_NOT_FOUND</c>, ...).</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SearchQueryResult> SearchAggregateAsync(DataTypeContext context, SearchAggregateRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT.HYBRID</c>: a text search and a vector similarity search fused into one ranking (best effort; the engine interprets the raw clauses).
        /// </summary>
        /// <remarks>Complexity: O(N) text matches plus the vector search. Memory and Durable: same. Errors: <see cref="SearchErrors.IndexNotFound"/> and RediSearch's hybrid argument errors.</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SearchValueResult> SearchHybridAsync(DataTypeContext context, SearchHybridRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT.PROFILE</c>: run the inner FT.SEARCH or FT.AGGREGATE and attach the profile tree (<see cref="SearchQueryResult.Profile"/>).
        /// </summary>
        /// <remarks>Complexity: As the profiled query. Memory and Durable: same. Errors: <see cref="SearchErrors.ProfileNoCursor"/> (at parse), <see cref="SearchErrors.IndexNotFound"/>, then <see cref="SearchRequest.ArgumentError"/>.</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SearchQueryResult> SearchProfileAsync(DataTypeContext context, SearchProfileRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT.CURSOR READ</c>: the next chunk of an aggregation cursor (cursor id 0 once exhausted).
        /// </summary>
        /// <remarks>Complexity: O(COUNT) rows. Memory and Durable: same. Errors: <see cref="SearchErrors.IndexNotFound"/>, <see cref="SearchRequest.ArgumentError"/> (<see cref="SearchErrors.BadCursorId"/>, COUNT errors), <see cref="SearchErrors.CursorNotFound"/>.</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SearchQueryResult> SearchCursorReadAsync(DataTypeContext context, SearchCursorRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT.CURSOR DEL</c>: drop a cursor.
        /// </summary>
        /// <remarks>Complexity: O(1). Memory and Durable: same. Errors: <see cref="SearchErrors.IndexNotFound"/>, <see cref="SearchErrors.BadCursorId"/>, <see cref="SearchErrors.CursorDoesNotExist"/>.</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<OkResult> SearchCursorDeleteAsync(DataTypeContext context, SearchCursorRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT.CURSOR GC</c>: collect idle cursors; the count collected, or -1 when none had expired.
        /// </summary>
        /// <remarks>Complexity: O(N) cursors. Memory and Durable: same. Errors: <see cref="SearchErrors.IndexNotFound"/>.</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<CountResult> SearchCursorGcAsync(DataTypeContext context, SearchIndexNameRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT.EXPLAIN</c>: the parsed query plan as text (<see cref="QueryExplainer.Explain"/>).
        /// </summary>
        /// <remarks>Complexity: O(Q) query length. Memory and Durable: same. Errors: <see cref="SearchErrors.IndexNotFound"/>, then <see cref="SearchRequest.ArgumentError"/>, then query syntax errors.</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SearchExplainResult> SearchExplainAsync(DataTypeContext context, SearchExplainRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT.EXPLAINCLI</c>: the same plan, replied one simple string per line.
        /// </summary>
        /// <remarks>Complexity: O(Q). Memory and Durable: same. Errors: As <see cref="SearchExplainAsync"/>.</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SearchExplainResult> SearchExplainCliAsync(DataTypeContext context, SearchExplainRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT.ALIASADD</c>: point a new alias at an index.
        /// </summary>
        /// <remarks>Complexity: O(1). Memory and Durable: same (aliases persist with the index). Errors: <see cref="SearchErrors.AliasTargetNotFound"/>, <see cref="SearchErrors.AliasConflict"/>, <see cref="SearchErrors.AliasExists"/>.</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<OkResult> SearchAliasAddAsync(DataTypeContext context, SearchAliasRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT.ALIASUPDATE</c>: point an alias at an index, moving it if it exists.
        /// </summary>
        /// <remarks>Complexity: O(1). Memory and Durable: same. Errors: As <see cref="SearchAliasAddAsync"/> (the old target is restored on failure).</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<OkResult> SearchAliasUpdateAsync(DataTypeContext context, SearchAliasRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT.ALIASDEL</c>: remove an alias.
        /// </summary>
        /// <remarks>Complexity: O(1). Memory and Durable: same. Errors: <see cref="SearchErrors.AliasDoesNotExist"/>, <see cref="SearchErrors.AliasNotOfSpec"/>.</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<OkResult> SearchAliasDeleteAsync(DataTypeContext context, SearchAliasRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT.ALIASLIST</c>: the aliases of an index (a set).
        /// </summary>
        /// <remarks>Complexity: O(N) aliases. Memory and Durable: same. Errors: <see cref="SearchErrors.IndexNotFound"/> (an alias is not accepted as the name).</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SearchStringsResult> SearchAliasListAsync(DataTypeContext context, SearchIndexNameRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT.TAGVALS</c>: the distinct values of a TAG field (a set).
        /// </summary>
        /// <remarks>Complexity: O(N) distinct values. Memory and Durable: same. Errors: <see cref="SearchErrors.IndexNotFound"/>, <see cref="SearchErrors.NoSuchField"/>, <see cref="SearchErrors.NotATagField"/>.</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SearchStringsResult> SearchTagValuesAsync(DataTypeContext context, SearchTagValuesRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT.SPELLCHECK</c>: suggestions for the query's terms that are not in the index.
        /// </summary>
        /// <remarks>Complexity: O(T) terms times the dictionary walk. Memory and Durable: same. Errors: <see cref="SearchErrors.IndexNotFound"/>, <see cref="SearchRequest.ArgumentError"/>, query syntax errors, <see cref="SearchSpellCheckRequest.OptionError"/>, <see cref="SearchErrors.DictionaryDoesNotExist"/>.</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SearchSpellCheckResult> SearchSpellCheckAsync(DataTypeContext context, SearchSpellCheckRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT.DICTADD</c>: add terms to a dictionary; the number added.
        /// </summary>
        /// <remarks>Complexity: O(T) terms. Memory and Durable: same (dictionaries are server-wide, not keys). Errors: None beyond parsing.</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<CountResult> SearchDictionaryAddAsync(DataTypeContext context, SearchDictionaryRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT.DICTDEL</c>: remove terms; the number removed (an emptied dictionary is dropped).
        /// </summary>
        /// <remarks>Complexity: O(T). Memory and Durable: same. Errors: None beyond parsing.</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<CountResult> SearchDictionaryDeleteAsync(DataTypeContext context, SearchDictionaryRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT.DICTDUMP</c>: a dictionary's terms in lexical order (a set; empty when it does not exist).
        /// </summary>
        /// <remarks>Complexity: O(N) terms. Memory and Durable: same. Errors: None beyond parsing.</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SearchStringsResult> SearchDictionaryDumpAsync(DataTypeContext context, SearchDictionaryRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT.SYNUPDATE</c>: add terms to a synonym group, then rescan unless <c>SKIPINITIALSCAN</c>.
        /// </summary>
        /// <remarks>Complexity: O(T) plus the rescan. Memory and Durable: same. Errors: <see cref="SearchErrors.IndexNotFound"/>, <see cref="SearchErrors.SynonymMaxTerms"/>, <see cref="SearchErrors.SynonymMaxGroupIds"/>.</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<OkResult> SearchSynonymUpdateAsync(DataTypeContext context, SearchSynonymUpdateRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT.SYNDUMP</c>: each term with its group ids.
        /// </summary>
        /// <remarks>Complexity: O(N) terms. Memory and Durable: same. Errors: <see cref="SearchErrors.IndexNotFound"/>.</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SearchSynonymDumpResult> SearchSynonymDumpAsync(DataTypeContext context, SearchIndexNameRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT.CONFIG GET</c> (deprecated): option values, <c>*</c> for all.
        /// </summary>
        /// <remarks>Complexity: O(N) options. Memory and Durable: same. Errors: None (an unknown name gives an empty reply).</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SearchConfigResult> SearchConfigGetAsync(DataTypeContext context, SearchConfigRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT.CONFIG SET</c> (deprecated): change an option.
        /// </summary>
        /// <remarks>Complexity: O(1). Memory and Durable: same. Errors: <see cref="SearchErrors.ConfigNoSuchOption"/>, <see cref="SearchErrors.ConfigNotModifiable"/>, and per-option value errors.</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SearchConfigResult> SearchConfigSetAsync(DataTypeContext context, SearchConfigRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT.CONFIG HELP</c>: option descriptions and values.
        /// </summary>
        /// <remarks>Complexity: O(N) options. Memory and Durable: same. Errors: None.</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SearchConfigResult> SearchConfigHelpAsync(DataTypeContext context, SearchConfigRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT.SUGADD</c>: add (or with <c>INCR</c> increment) a suggestion; the dictionary's size.
        /// </summary>
        /// <remarks>Complexity: O(log N). Memory and Durable: same (the dictionary is a key). Errors: <see cref="SearchErrors.WrongType"/>, then <see cref="SearchSuggestionAddRequest.ScoreError"/>, <c>Payload too large</c>.</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<CountResult> SearchSuggestionAddAsync(DataTypeContext context, SearchSuggestionAddRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT.SUGGET</c>: completions for a prefix, best first.
        /// </summary>
        /// <remarks>Complexity: O(log N) plus the fuzzy walk. Memory and Durable: same. Errors: <see cref="SearchErrors.WrongType"/>, <c>Invalid query</c>.</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<SearchSuggestionsResult> SearchSuggestionGetAsync(DataTypeContext context, SearchSuggestionGetRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT.SUGDEL</c>: remove a suggestion; 1 when it existed (an emptied key is deleted).
        /// </summary>
        /// <remarks>Complexity: O(log N). Memory and Durable: same. Errors: <see cref="SearchErrors.WrongType"/>.</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<CountResult> SearchSuggestionDeleteAsync(DataTypeContext context, SearchSuggestionDeleteRequest request, CancellationToken token = default);

        /// <summary>
        /// <c>FT.SUGLEN</c>: the number of suggestions.
        /// </summary>
        /// <remarks>Complexity: O(1). Memory and Durable: same. Errors: <see cref="SearchErrors.WrongType"/>.</remarks>
        /// <param name="context">Execution context (reply protocol, container).</param>
        /// <param name="request">Parsed request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        Task<CountResult> SearchSuggestionLengthAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default);

        /// <summary>
        /// The container's catalog: every index as the <c>FT.CREATE</c> and <c>FT.ALTER</c> commands that made it, with its
        /// aliases and synonym groups, and every dictionary. Not a Redis command: snapshots keep it so a clone gets the same
        /// indexes (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN10).
        /// </summary>
        /// <remarks>Complexity: O(indexes + aliases + synonym terms + dictionary terms). Memory: from the container's state.
        /// Durable: from the catalog in PostgreSQL, reloaded when its version changed.</remarks>
        /// <param name="context">Execution context (container).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Catalog.</returns>
        Task<PepperX.Core.Models.SearchCatalogExport> SearchCatalogExportAsync(DataTypeContext context, CancellationToken token = default);
    }
}
