namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Parses the Query Engine commands (<c>FT.*</c>) into <see cref="DataTypeCommand{TRequest, TResult}"/>s whose
    /// delegates call <see cref="ISearchEngine"/>, with RediSearch 8.12.1's arities, flags, and argument errors. It is
    /// a separate entry point (not registered in <see cref="DataTypeCommandParser"/>).
    /// <para>Option errors that Redis reports only after looking up the index are recorded in
    /// <see cref="SearchRequest.ArgumentError"/> instead of thrown (see <see cref="SearchRequest"/>); arity errors and
    /// errors Redis reports before the lookup are thrown as <see cref="CommandException"/>.</para>
    /// </summary>
    public static class SearchCommandParser
    {
        #region Public-Members

        /// <summary>
        /// The command table, with the arities and flags of <c>COMMAND INFO</c> (8.12.1).
        /// </summary>
        public static IReadOnlyList<DataTypeCommandSpec> Specs => _Specs;

        /// <summary>
        /// The configured default dialect (<c>search-default-dialect</c>), used where Redis checks the dialect while
        /// parsing (empty legacy filter values, <c>FORMAT EXPAND</c>). Default 1.
        /// </summary>
        public static int DefaultDialect { get; set; } = 1;

        /// <summary>
        /// Lowest accepted <c>DIALECT</c> (<c>MIN_DIALECT_VERSION</c>).
        /// </summary>
        public static int MinDialect { get; } = 1;

        /// <summary>
        /// Highest accepted <c>DIALECT</c> (<c>MAX_DIALECT_VERSION</c>).
        /// </summary>
        public static int MaxDialect { get; } = 4;

        /// <summary>
        /// <c>search-max-search-results</c>: the largest <c>FT.SEARCH</c> <c>LIMIT</c> count and any <c>LIMIT</c>
        /// offset. Default 1000000.
        /// </summary>
        public static long MaxSearchResults { get; set; } = 1000000;

        /// <summary>
        /// <c>search-max-aggregate-results</c>: the largest <c>FT.AGGREGATE</c> <c>LIMIT</c> count. Default 2^31.
        /// </summary>
        public static long MaxAggregateResults { get; set; } = 2147483648L;

        /// <summary>
        /// Most keys in one <c>FT.AGGREGATE</c> <c>SORTBY</c> (<c>SORTASCMAP_MAXFIELDS</c>).
        /// </summary>
        public static int MaxSortFields { get; } = 8;

        /// <summary>
        /// Longest <c>FT.SUGGET</c> prefix in bytes (<c>TRIE_MAX_PREFIX</c> runes of 4 bytes).
        /// </summary>
        public static int MaxSuggestionPrefixBytes { get; } = 400;

        #endregion

        #region Private-Members

        private static readonly DataTypeCommandFlagsEnum _Read = DataTypeCommandFlagsEnum.ReadOnly;
        private static readonly DataTypeCommandFlagsEnum _Write = DataTypeCommandFlagsEnum.Write;
        private static readonly DataTypeCommandFlagsEnum _WriteOom = DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom;
        private static readonly List<DataTypeCommandSpec> _Specs = BuildSpecs();
        private static readonly Dictionary<string, DataTypeCommandSpec> _ByName = BuildIndex(_Specs);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Parse a command if it is a Query Engine command.
        /// </summary>
        /// <param name="args">The whole command, argument 0 being its name.</param>
        /// <param name="command">The parsed command, or null when the name is not an <c>FT.*</c> command this parser knows.</param>
        /// <returns>True when the name is known (and parsing succeeded).</returns>
        /// <exception cref="CommandException">Arity and immediate argument errors, with Redis's text.</exception>
        public static bool TryParse(CommandArguments args, out DataTypeCommand? command)
        {
            if (args == null) throw new ArgumentNullException(nameof(args));
            command = null;
            if (args.Count == 0) return false;
            DataTypeCommandSpec? spec;
            if (!_ByName.TryGetValue(args.Text(0), out spec)) return false;
            if (!spec.AcceptsArgumentCount(args.Count)) throw new CommandException(SearchErrors.WrongArity(spec.Name));
            command = spec.Parse(args);
            return true;
        }

        /// <summary>
        /// Parse a Query Engine command given as strings.
        /// </summary>
        /// <param name="args">The command.</param>
        /// <returns>The command.</returns>
        /// <exception cref="CommandException">Unknown command, arity, and immediate argument errors.</exception>
        public static DataTypeCommand Parse(params string[] args)
        {
            CommandArguments arguments = CommandArguments.FromStrings(args);
            DataTypeCommand? command;
            if (!TryParse(arguments, out command) || command == null)
            {
                List<string> rest = new List<string>();
                for (int i = 1; i < arguments.Count; i++) rest.Add(arguments.Text(i));
                throw new CommandException(RedisErrors.UnknownCommand(arguments.Count > 0 ? arguments.Text(0) : String.Empty, rest));
            }
            return command;
        }

        /// <summary>
        /// Whether a name is a Query Engine command this parser knows.
        /// </summary>
        /// <param name="name">Command name, any case.</param>
        /// <returns>True when known.</returns>
        public static bool IsSearchCommand(string name)
        {
            return name != null && _ByName.ContainsKey(name);
        }

        #endregion

        #region Private-Methods

        private static List<DataTypeCommandSpec> BuildSpecs()
        {
            DataTypeFamilyEnum f = DataTypeFamilyEnum.Search;
            List<DataTypeCommandSpec> cursorSubs = new List<DataTypeCommandSpec>
            {
                new DataTypeCommandSpec("FT.CURSOR|READ", -4, f, _Read, ParseCursorRead),
                new DataTypeCommandSpec("FT.CURSOR|DEL", -4, f, _Read, ParseCursorDel),
                new DataTypeCommandSpec("FT.CURSOR|GC", -2, f, _Read, ParseCursorGc)
            };
            List<DataTypeCommandSpec> configSubs = new List<DataTypeCommandSpec>
            {
                new DataTypeCommandSpec("FT.CONFIG|GET", -3, f, _Read, (a, s) => ParseConfig(a, s, SearchConfigActionEnum.Get)),
                new DataTypeCommandSpec("FT.CONFIG|SET", -3, f, _Write, (a, s) => ParseConfig(a, s, SearchConfigActionEnum.Set)),
                new DataTypeCommandSpec("FT.CONFIG|HELP", -3, f, _Read, (a, s) => ParseConfig(a, s, SearchConfigActionEnum.Help))
            };
            return new List<DataTypeCommandSpec>
            {
                new DataTypeCommandSpec("FT.CREATE", -5, f, _WriteOom, ParseCreate),
                new DataTypeCommandSpec("FT.ALTER", -6, f, _WriteOom, ParseAlter),
                new DataTypeCommandSpec("FT.DROPINDEX", -2, f, _Write, ParseDropIndex),
                new DataTypeCommandSpec("FT.INFO", 2, f, _Read, ParseInfo),
                new DataTypeCommandSpec("FT._LIST", -1, f, _Read, ParseList),
                new DataTypeCommandSpec("FT.SEARCH", -3, f, _Read, ParseSearch),
                new DataTypeCommandSpec("FT.AGGREGATE", -3, f, _Read, ParseAggregate),
                new DataTypeCommandSpec("FT.HYBRID", -7, f, _Read, ParseHybrid),
                new DataTypeCommandSpec("FT.PROFILE", -5, f, _Read, ParseProfile),
                new DataTypeCommandSpec("FT.CURSOR", -2, f, _Read, ParseContainer, cursorSubs),
                new DataTypeCommandSpec("FT.EXPLAIN", -3, f, _Read, (a, s) => ParseExplain(a, s, false)),
                new DataTypeCommandSpec("FT.EXPLAINCLI", -3, f, _Read, (a, s) => ParseExplain(a, s, true)),
                new DataTypeCommandSpec("FT.ALIASADD", 3, f, _WriteOom, ParseAliasAdd),
                new DataTypeCommandSpec("FT.ALIASUPDATE", 3, f, _WriteOom, ParseAliasUpdate),
                new DataTypeCommandSpec("FT.ALIASDEL", 2, f, _Write, ParseAliasDel),
                new DataTypeCommandSpec("FT.ALIASLIST", 2, f, _Read, ParseAliasList),
                new DataTypeCommandSpec("FT.TAGVALS", 3, f, _Read, ParseTagValues),
                new DataTypeCommandSpec("FT.SPELLCHECK", -3, f, _Read, ParseSpellCheck),
                new DataTypeCommandSpec("FT.DICTADD", -3, f, _WriteOom, ParseDictAdd),
                new DataTypeCommandSpec("FT.DICTDEL", -3, f, _Write, ParseDictDel),
                new DataTypeCommandSpec("FT.DICTDUMP", 2, f, _Read, ParseDictDump),
                new DataTypeCommandSpec("FT.SYNUPDATE", -4, f, _WriteOom, ParseSynUpdate),
                new DataTypeCommandSpec("FT.SYNDUMP", 2, f, _Read, ParseSynDump),
                new DataTypeCommandSpec("FT.SYNADD", -1, f, _WriteOom | DataTypeCommandFlagsEnum.NoEngine, ParseSynAdd),
                new DataTypeCommandSpec("FT.CONFIG", -2, f, _Read, ParseContainer, configSubs),
                new DataTypeCommandSpec("FT.SUGADD", -4, f, _WriteOom, ParseSugAdd),
                new DataTypeCommandSpec("FT.SUGGET", -3, f, _Read, ParseSugGet),
                new DataTypeCommandSpec("FT.SUGDEL", 3, f, _Write, ParseSugDel),
                new DataTypeCommandSpec("FT.SUGLEN", 2, f, _Read, ParseSugLen)
            };
        }

        private static Dictionary<string, DataTypeCommandSpec> BuildIndex(List<DataTypeCommandSpec> specs)
        {
            Dictionary<string, DataTypeCommandSpec> index = new Dictionary<string, DataTypeCommandSpec>(StringComparer.OrdinalIgnoreCase);
            foreach (DataTypeCommandSpec s in specs) index.Add(s.Name, s);
            return index;
        }

        private static ISearchEngine Engine(IDataTypeEngine engine)
        {
            ISearchEngine? search = engine as ISearchEngine;
            if (search == null) throw new CommandException("ERR this server's data type engine does not implement the Query Engine (ISearchEngine)");
            return search;
        }

        private static DataTypeCommand Command<TRequest, TResult>(DataTypeCommandSpec spec, TRequest request,
            Func<ISearchEngine, DataTypeContext, TRequest, CancellationToken, Task<TResult>> execute,
            Func<TRequest, TResult, ReplyProtocolEnum, CommandReply> reply) where TRequest : DataTypeRequest
        {
            return new DataTypeCommand<TRequest, TResult>(spec, request, (e, c, r, t) => execute(Engine(e), c, r, t), reply);
        }

        private static string? Deferred(Action parse)
        {
            try
            {
                parse();
                return null;
            }
            catch (CommandException e)
            {
                return e.Message;
            }
        }

        private static int ArgExists(CommandArguments args, string token, int offset)
        {
            for (int i = offset; i < args.Count; i++)
            {
                if (SearchArgsCursor.AsciiEquals(args.Text(i), token)) return i;
            }
            return 0;
        }

        private static DataTypeCommand ParseContainer(CommandArguments args, DataTypeCommandSpec parent)
        {
            string full = parent.Name + "|" + args.Text(1).ToUpperInvariant();
            foreach (DataTypeCommandSpec sub in parent.Subcommands)
            {
                if (!String.Equals(sub.Name, full, StringComparison.Ordinal)) continue;
                if (!sub.AcceptsArgumentCount(args.Count)) throw new CommandException(SearchErrors.WrongArity(sub.Name));
                return sub.Parse(args);
            }
            throw new CommandException(RedisErrors.UnknownSubcommand(args.Text(1), parent.Name));
        }

        private static DataTypeCommand ParseCreate(CommandArguments args, DataTypeCommandSpec spec)
        {
            SearchCreateRequest request = new SearchCreateRequest { IndexName = args.Text(1), Arguments = args };
            request.Definition = SearchSchemaParser.ParseCreate(args);
            return Command<SearchCreateRequest, OkResult>(spec, request, (e, c, r, t) => e.SearchCreateAsync(c, r, t), SearchReplies.Ok);
        }

        private static DataTypeCommand ParseAlter(CommandArguments args, DataTypeCommandSpec spec)
        {
            SearchAlterRequest request = new SearchAlterRequest { IndexName = args.Text(1), Arguments = args };
            SearchArgsCursor ac = new SearchArgsCursor(args, 2, args.Count);
            if (ac.AdvanceIfMatch("SKIPINITIALSCAN")) request.SkipInitialScan = true;
            if (!ac.AdvanceIfMatch("SCHEMA")) request.ArgumentError = SearchErrors.AlterNeedsSchema;
            else if (!ac.AdvanceIfMatch("ADD")) request.ArgumentError = SearchErrors.AlterUnknownAction;
            else if (ac.Remaining == 0) request.ArgumentError = SearchErrors.AlterNoFields;
            return Command<SearchAlterRequest, OkResult>(spec, request, (e, c, r, t) => e.SearchAlterAsync(c, r, t), SearchReplies.Ok);
        }

        private static DataTypeCommand ParseDropIndex(CommandArguments args, DataTypeCommandSpec spec)
        {
            if (args.Count > 3) throw new CommandException(SearchErrors.WrongArity(spec.Name));
            SearchDropIndexRequest request = new SearchDropIndexRequest { IndexName = args.Text(1) };
            if (args.Count == 3)
            {
                if (args.Is(2, "_FORCEKEEPDOCS")) request.DeleteDocuments = false;
                else if (args.Is(2, "DD")) request.DeleteDocuments = true;
                else request.ArgumentError = SearchErrors.ArgUnrecognized;
            }
            return Command<SearchDropIndexRequest, OkResult>(spec, request, (e, c, r, t) => e.SearchDropIndexAsync(c, r, t), SearchReplies.Ok);
        }

        private static DataTypeCommand ParseInfo(CommandArguments args, DataTypeCommandSpec spec)
        {
            SearchIndexNameRequest request = new SearchIndexNameRequest { IndexName = args.Text(1) };
            return Command<SearchIndexNameRequest, SearchValueResult>(spec, request, (e, c, r, t) => e.SearchInfoAsync(c, r, t), SearchReplies.Value);
        }

        private static DataTypeCommand ParseList(CommandArguments args, DataTypeCommandSpec spec)
        {
            if (args.Count > 2) throw new CommandException(SearchErrors.WrongArity(spec.Name));
            SearchListRequest request = new SearchListRequest();
            if (args.Count == 2)
            {
                if (!args.Is(1, "WITHCLUSTERSTATE")) throw new CommandException(SearchErrors.ArgUnrecognized);
                request.WithClusterState = true;
            }
            return Command<SearchListRequest, SearchListResult>(spec, request, (e, c, r, t) => e.SearchListAsync(c, r, t), SearchReplies.List);
        }

        private static DataTypeCommand ParseSearch(CommandArguments args, DataTypeCommandSpec spec)
        {
            SearchQueryRequest request = new SearchQueryRequest { IndexName = args.Text(1) };
            request.ArgumentError = Deferred(() => SearchQueryArgumentParser.Compile(args, 2, request, SearchQueryArgumentParser.ModeEnum.Search));
            return Command<SearchQueryRequest, SearchQueryResult>(spec, request, (e, c, r, t) => e.SearchQueryAsync(c, r, t), SearchReplies.Search);
        }

        private static DataTypeCommand ParseAggregate(CommandArguments args, DataTypeCommandSpec spec)
        {
            SearchAggregateRequest request = new SearchAggregateRequest { IndexName = args.Text(1) };
            request.ArgumentError = Deferred(() => SearchQueryArgumentParser.Compile(args, 2, request, SearchQueryArgumentParser.ModeEnum.Aggregate));
            return Command<SearchAggregateRequest, SearchQueryResult>(spec, request, (e, c, r, t) => e.SearchAggregateAsync(c, r, t), SearchReplies.Aggregate);
        }

        private static DataTypeCommand ParseHybrid(CommandArguments args, DataTypeCommandSpec spec)
        {
            SearchHybridRequest request = new SearchHybridRequest { IndexName = args.Text(1), Arguments = args.BytesList(2, args.Count - 2) };
            return Command<SearchHybridRequest, SearchValueResult>(spec, request, (e, c, r, t) => e.SearchHybridAsync(c, r, t), SearchReplies.Hybrid);
        }

        private static DataTypeCommand ParseProfile(CommandArguments args, DataTypeCommandSpec spec)
        {
            if (ArgExists(args, "WITHCURSOR", 3) > 0) throw new CommandException(SearchErrors.ProfileNoCursor);
            SearchProfileRequest request = new SearchProfileRequest { IndexName = args.Text(1) };
            request.ArgumentError = Deferred(() => ParseProfileBody(args, request));
            return Command<SearchProfileRequest, SearchQueryResult>(spec, request, (e, c, r, t) => e.SearchProfileAsync(c, r, t), SearchReplies.Profile);
        }

        private static void ParseProfileBody(CommandArguments args, SearchProfileRequest request)
        {
            int cur = 2;
            string type = args.Text(cur++);
            bool search = SearchArgsCursor.AsciiEquals(type, "SEARCH");
            bool aggregate = SearchArgsCursor.AsciiEquals(type, "AGGREGATE");
            bool hybrid = SearchArgsCursor.AsciiEquals(type, "HYBRID");
            if (!search && !aggregate && !hybrid) throw new CommandException(SearchErrors.ProfileNoQueryType);
            string word = args.Text(cur++);
            if (SearchArgsCursor.AsciiEquals(word, "LIMITED"))
            {
                request.Limited = true;
                word = cur < args.Count ? args.Text(cur++) : String.Empty;
            }
            if (!SearchArgsCursor.AsciiEquals(word, "QUERY")) throw new CommandException(SearchErrors.ProfileNoQueryKeyword);
            List<ReadOnlyMemory<byte>> inner = new List<ReadOnlyMemory<byte>> { args[0], args[1] };
            for (int i = cur; i < args.Count; i++) inner.Add(args[i]);
            CommandArguments innerArgs = new CommandArguments(inner, args.KeyEncoding);
            if (hybrid)
            {
                request.Hybrid = new SearchHybridRequest { IndexName = request.IndexName, Arguments = innerArgs.BytesList(2, innerArgs.Count - 2) };
                return;
            }
            SearchQueryRequestBase query = search ? new SearchQueryRequest() : new SearchAggregateRequest();
            query.IndexName = request.IndexName;
            request.Query = query;
            SearchQueryArgumentParser.Compile(innerArgs, 2, query, search ? SearchQueryArgumentParser.ModeEnum.Search : SearchQueryArgumentParser.ModeEnum.Aggregate);
        }

        private static DataTypeCommand ParseCursorRead(CommandArguments args, DataTypeCommandSpec spec)
        {
            SearchCursorRequest request = new SearchCursorRequest { IndexName = args.Text(2) };
            long cid;
            if (!CommandArguments.TryParseLong(args.Span(3), out cid))
            {
                request.ArgumentError = SearchErrors.BadCursorId;
            }
            else
            {
                request.CursorId = cid;
                if (args.Count > 5)
                {
                    long count;
                    if (!args.Is(4, "COUNT")) request.ArgumentError = "Unknown argument `" + args.Text(4) + "`";
                    else if (!CommandArguments.TryParseLong(args.Span(5), out count)) request.ArgumentError = "Bad value for COUNT: `" + args.Text(5) + "`";
                    else request.Count = count;
                }
            }
            return Command<SearchCursorRequest, SearchQueryResult>(spec, request, (e, c, r, t) => e.SearchCursorReadAsync(c, r, t), SearchReplies.CursorRead);
        }

        private static DataTypeCommand ParseCursorDel(CommandArguments args, DataTypeCommandSpec spec)
        {
            SearchCursorRequest request = new SearchCursorRequest { IndexName = args.Text(2) };
            long cid;
            if (!CommandArguments.TryParseLong(args.Span(3), out cid)) request.ArgumentError = SearchErrors.BadCursorId;
            else request.CursorId = cid;
            return Command<SearchCursorRequest, OkResult>(spec, request, (e, c, r, t) => e.SearchCursorDeleteAsync(c, r, t), SearchReplies.Ok);
        }

        private static DataTypeCommand ParseCursorGc(CommandArguments args, DataTypeCommandSpec spec)
        {
            // COMMAND INFO advertises -2, but the handler needs the index and a cursor id (Redis 8.12.1).
            if (args.Count < 4) throw new CommandException(SearchErrors.WrongArity(spec.Name));
            SearchIndexNameRequest request = new SearchIndexNameRequest { IndexName = args.Text(2) };
            return Command<SearchIndexNameRequest, CountResult>(spec, request, (e, c, r, t) => e.SearchCursorGcAsync(c, r, t), SearchReplies.Count);
        }

        private static DataTypeCommand ParseExplain(CommandArguments args, DataTypeCommandSpec spec, bool cli)
        {
            SearchExplainRequest request = new SearchExplainRequest { IndexName = args.Text(1), Cli = cli, Query = args.Text(2) };
            SearchQueryRequest scratch = new SearchQueryRequest { IndexName = request.IndexName };
            request.ArgumentError = Deferred(() => SearchQueryArgumentParser.Compile(args, 2, scratch, SearchQueryArgumentParser.ModeEnum.Explain));
            request.Options = scratch.Options;
            if (cli)
            {
                return Command<SearchExplainRequest, SearchExplainResult>(spec, request, (e, c, r, t) => e.SearchExplainCliAsync(c, r, t), SearchReplies.ExplainCli);
            }
            return Command<SearchExplainRequest, SearchExplainResult>(spec, request, (e, c, r, t) => e.SearchExplainAsync(c, r, t), SearchReplies.Explain);
        }

        private static DataTypeCommand ParseAliasAdd(CommandArguments args, DataTypeCommandSpec spec)
        {
            SearchAliasRequest request = new SearchAliasRequest { Alias = args.Text(1), IndexName = args.Text(2) };
            return Command<SearchAliasRequest, OkResult>(spec, request, (e, c, r, t) => e.SearchAliasAddAsync(c, r, t), SearchReplies.Ok);
        }

        private static DataTypeCommand ParseAliasUpdate(CommandArguments args, DataTypeCommandSpec spec)
        {
            SearchAliasRequest request = new SearchAliasRequest { Alias = args.Text(1), IndexName = args.Text(2) };
            return Command<SearchAliasRequest, OkResult>(spec, request, (e, c, r, t) => e.SearchAliasUpdateAsync(c, r, t), SearchReplies.Ok);
        }

        private static DataTypeCommand ParseAliasDel(CommandArguments args, DataTypeCommandSpec spec)
        {
            SearchAliasRequest request = new SearchAliasRequest { Alias = args.Text(1) };
            return Command<SearchAliasRequest, OkResult>(spec, request, (e, c, r, t) => e.SearchAliasDeleteAsync(c, r, t), SearchReplies.Ok);
        }

        private static DataTypeCommand ParseAliasList(CommandArguments args, DataTypeCommandSpec spec)
        {
            SearchIndexNameRequest request = new SearchIndexNameRequest { IndexName = args.Text(1) };
            return Command<SearchIndexNameRequest, SearchStringsResult>(spec, request, (e, c, r, t) => e.SearchAliasListAsync(c, r, t), SearchReplies.Strings);
        }

        private static DataTypeCommand ParseTagValues(CommandArguments args, DataTypeCommandSpec spec)
        {
            SearchTagValuesRequest request = new SearchTagValuesRequest { IndexName = args.Text(1), FieldName = args.Text(2) };
            return Command<SearchTagValuesRequest, SearchStringsResult>(spec, request, (e, c, r, t) => e.SearchTagValuesAsync(c, r, t), SearchReplies.Strings);
        }

        private static DataTypeCommand ParseSpellCheck(CommandArguments args, DataTypeCommandSpec spec)
        {
            SearchSpellCheckRequest request = new SearchSpellCheckRequest { IndexName = args.Text(1), Query = args.Text(2) };
            request.ArgumentError = Deferred(() =>
            {
                int dialectIndex = ArgExists(args, "DIALECT", 3);
                if (dialectIndex > 0)
                {
                    SearchArgsCursor ac = new SearchArgsCursor(args, dialectIndex + 1, args.Count);
                    request.Options.Dialect = SearchQueryArgumentParser.ParseDialect(ac);
                }
                int paramsIndex = ArgExists(args, "PARAMS", 3);
                if (paramsIndex > 0)
                {
                    SearchArgsCursor ac = new SearchArgsCursor(args, paramsIndex + 1, args.Count);
                    SearchQueryArgumentParser.ParseParams(ac, request.Options, false);
                }
            });
            request.OptionError = Deferred(() => ParseSpellCheckOptions(args, request));
            if (ArgExists(args, "FULLSCOREINFO", 0) > 0) request.FullScoreInfo = true;
            return Command<SearchSpellCheckRequest, SearchSpellCheckResult>(spec, request, (e, c, r, t) => e.SearchSpellCheckAsync(c, r, t), SearchReplies.SpellCheck);
        }

        private static void ParseSpellCheckOptions(CommandArguments args, SearchSpellCheckRequest request)
        {
            int distancePos = ArgExists(args, "DISTANCE", 0);
            if (distancePos > 0)
            {
                if (distancePos + 1 >= args.Count) throw new CommandException(SearchErrors.SpellCheckDistanceMissing);
                long distance;
                if (!CommandArguments.TryParseLong(args.Span(distancePos + 1), out distance) || distance < 1 || distance > 4)
                {
                    throw new CommandException(SearchErrors.SpellCheckDistanceBad);
                }
                request.Distance = (int)distance;
            }
            int next = 0;
            while ((next = ArgExists(args, "TERMS", next + 1)) > 0)
            {
                if (next + 2 >= args.Count) throw new CommandException(SearchErrors.SpellCheckTermsMissing);
                string operation = args.Text(next + 1);
                string dictionary = args.Text(next + 2);
                if (SearchArgsCursor.AsciiEquals(operation, "INCLUDE")) request.IncludeDictionaries.Add(dictionary);
                else if (SearchArgsCursor.AsciiEquals(operation, "EXCLUDE")) request.ExcludeDictionaries.Add(dictionary);
                else throw new CommandException(SearchErrors.SpellCheckTermsBad);
            }
        }

        private static DataTypeCommand ParseDictAdd(CommandArguments args, DataTypeCommandSpec spec)
        {
            SearchDictionaryRequest request = new SearchDictionaryRequest { Dictionary = args.Text(1), Terms = args.BytesList(2, args.Count - 2) };
            return Command<SearchDictionaryRequest, CountResult>(spec, request, (e, c, r, t) => e.SearchDictionaryAddAsync(c, r, t), SearchReplies.Count);
        }

        private static DataTypeCommand ParseDictDel(CommandArguments args, DataTypeCommandSpec spec)
        {
            SearchDictionaryRequest request = new SearchDictionaryRequest { Dictionary = args.Text(1), Terms = args.BytesList(2, args.Count - 2) };
            return Command<SearchDictionaryRequest, CountResult>(spec, request, (e, c, r, t) => e.SearchDictionaryDeleteAsync(c, r, t), SearchReplies.Count);
        }

        private static DataTypeCommand ParseDictDump(CommandArguments args, DataTypeCommandSpec spec)
        {
            SearchDictionaryRequest request = new SearchDictionaryRequest { Dictionary = args.Text(1) };
            return Command<SearchDictionaryRequest, SearchStringsResult>(spec, request, (e, c, r, t) => e.SearchDictionaryDumpAsync(c, r, t), SearchReplies.Strings);
        }

        private static DataTypeCommand ParseSynUpdate(CommandArguments args, DataTypeCommandSpec spec)
        {
            SearchSynonymUpdateRequest request = new SearchSynonymUpdateRequest { IndexName = args.Text(1), GroupId = args.Text(2) };
            int offset = 3;
            if (args.Is(3, "SKIPINITIALSCAN"))
            {
                request.SkipInitialScan = true;
                offset = 4;
            }
            request.Terms = args.BytesList(offset, args.Count - offset);
            return Command<SearchSynonymUpdateRequest, OkResult>(spec, request, (e, c, r, t) => e.SearchSynonymUpdateAsync(c, r, t), SearchReplies.Ok);
        }

        private static DataTypeCommand ParseSynDump(CommandArguments args, DataTypeCommandSpec spec)
        {
            SearchIndexNameRequest request = new SearchIndexNameRequest { IndexName = args.Text(1) };
            return Command<SearchIndexNameRequest, SearchSynonymDumpResult>(spec, request, (e, c, r, t) => e.SearchSynonymDumpAsync(c, r, t), SearchReplies.SynonymDump);
        }

        private static DataTypeCommand ParseSynAdd(CommandArguments args, DataTypeCommandSpec spec)
        {
            throw new CommandException(SearchErrors.SynAddUnsupported);
        }

        private static DataTypeCommand ParseConfig(CommandArguments args, DataTypeCommandSpec spec, SearchConfigActionEnum action)
        {
            SearchConfigRequest request = new SearchConfigRequest { Action = action, Option = args.Text(2) };
            for (int i = 3; i < args.Count; i++) request.Values.Add(args.Text(i));
            if (action == SearchConfigActionEnum.Set)
            {
                return Command<SearchConfigRequest, SearchConfigResult>(spec, request, (e, c, r, t) => e.SearchConfigSetAsync(c, r, t), SearchReplies.Config);
            }
            if (action == SearchConfigActionEnum.Help)
            {
                return Command<SearchConfigRequest, SearchConfigResult>(spec, request, (e, c, r, t) => e.SearchConfigHelpAsync(c, r, t), SearchReplies.Config);
            }
            return Command<SearchConfigRequest, SearchConfigResult>(spec, request, (e, c, r, t) => e.SearchConfigGetAsync(c, r, t), SearchReplies.Config);
        }

        private static DataTypeCommand ParseSugAdd(CommandArguments args, DataTypeCommandSpec spec)
        {
            if (args.Count > 7) throw new CommandException(SearchErrors.WrongArity(spec.Name));
            SearchSuggestionAddRequest request = new SearchSuggestionAddRequest { Key = args.Key(1), Text = args.Bytes(2) };
            SearchArgsCursor ac = new SearchArgsCursor(args, 4, args.Count);
            while (!ac.IsAtEnd)
            {
                string s = ac.Next();
                if (SearchArgsCursor.AsciiEquals(s, "INCR"))
                {
                    request.Increment = true;
                }
                else if (SearchArgsCursor.AsciiEquals(s, "PAYLOAD"))
                {
                    if (ac.IsAtEnd) throw new CommandException("Invalid payload: " + SearchArgsCursor.Strerror(SearchArgsCursor.ErrNoArg));
                    request.Payload = ac.NextBytes();
                }
                else
                {
                    throw new CommandException("Unknown argument `" + s + "`");
                }
            }
            double score;
            if (!RedisDouble.TryParseStrict(args.Span(3), out score)) request.ScoreError = SearchErrors.SuggestionInvalidScore;
            else request.Score = score;
            return Command<SearchSuggestionAddRequest, CountResult>(spec, request, (e, c, r, t) => e.SearchSuggestionAddAsync(c, r, t), SearchReplies.Count);
        }

        private static DataTypeCommand ParseSugGet(CommandArguments args, DataTypeCommandSpec spec)
        {
            if (args.Count > 10) throw new CommandException(SearchErrors.WrongArity(spec.Name));
            if (args[2].Length > MaxSuggestionPrefixBytes) throw new CommandException(SearchErrors.SuggestionInvalidQueryLength);
            SearchSuggestionGetRequest request = new SearchSuggestionGetRequest { Key = args.Key(1), Prefix = args.Bytes(2) };
            SearchArgsCursor ac = new SearchArgsCursor(args, 3, args.Count);
            while (!ac.IsAtEnd)
            {
                string s = ac.Peek();
                if (SearchArgsCursor.AsciiEquals(s, "FUZZY")) request.Fuzzy = true;
                else if (SearchArgsCursor.AsciiEquals(s, "WITHSCORES")) request.WithScores = true;
                else if (SearchArgsCursor.AsciiEquals(s, "OPTIMIZE")) request.Optimize = true;
                else if (SearchArgsCursor.AsciiEquals(s, "TRIM")) request.Trim = true;
                else if (SearchArgsCursor.AsciiEquals(s, "WITHPAYLOADS")) request.WithPayloads = true;
                else if (SearchArgsCursor.AsciiEquals(s, "MAX"))
                {
                    ac.Advance();
                    long max;
                    int rv = ac.GetUnsigned(out max, SearchArgsCursor.FlagCoalesce | SearchArgsCursor.FlagGe1);
                    if (rv != SearchArgsCursor.Ok) throw new CommandException(SearchErrors.ParseArgs("MAX: " + SearchArgsCursor.Strerror(rv)));
                    request.Max = max;
                    continue;
                }
                else throw new CommandException(SearchErrors.ParseArgs("Unrecognized argument: " + s));
                ac.Advance();
            }
            return Command<SearchSuggestionGetRequest, SearchSuggestionsResult>(spec, request, (e, c, r, t) => e.SearchSuggestionGetAsync(c, r, t), SearchReplies.Suggestions);
        }

        private static DataTypeCommand ParseSugDel(CommandArguments args, DataTypeCommandSpec spec)
        {
            SearchSuggestionDeleteRequest request = new SearchSuggestionDeleteRequest { Key = args.Key(1), Text = args.Bytes(2) };
            return Command<SearchSuggestionDeleteRequest, CountResult>(spec, request, (e, c, r, t) => e.SearchSuggestionDeleteAsync(c, r, t), SearchReplies.Count);
        }

        private static DataTypeCommand ParseSugLen(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyRequest request = new KeyRequest { Key = args.Key(1) };
            return Command<KeyRequest, CountResult>(spec, request, (e, c, r, t) => e.SearchSuggestionLengthAsync(c, r, t), SearchReplies.Count);
        }

        #endregion
    }
}
