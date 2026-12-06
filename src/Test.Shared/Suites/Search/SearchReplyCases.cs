namespace Test.Shared.Suites.Search
{
    using System.Collections.Generic;
    using System.Text;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Search;
    using PepperX.Core.Enums;
    using Touchstone.Core;

    /// <summary>
    /// T-SRCH reply cases: the RESP2 and RESP3 wire shapes of every Query Engine reply mapper, written from
    /// RediSearch 8.12.1's reply code.
    /// </summary>
    internal static class SearchReplyCases
    {
        private const ReplyProtocolEnum R2 = ReplyProtocolEnum.Resp2;
        private const ReplyProtocolEnum R3 = ReplyProtocolEnum.Resp3;

        internal static void Add(List<TestCaseDescriptor> cases)
        {
            cases.Add(SearchKit.Fixed("T-SRCH-20", "FT.SEARCH replies with keys, scores, payloads, sort keys, and fields", () =>
            {
                DataTypeCommand command = SearchKit.Parse("FT.SEARCH", "idx", "q", "WITHSCORES", "WITHPAYLOADS", "WITHSORTKEYS");
                SearchQueryResult result = new SearchQueryResult { TotalResults = 2, IsSearch = true };
                result.Rows.Add(Row("d1", 1.5, Bytes("p"), Num(3), Field("a", Bulk("x"))));
                result.Rows.Add(Row("d2", 0.5, null, Bulk("abc"), Field("n", Num(2.5))));
                SearchKit.Wire("*11\r\n:2\r\n$2\r\nd1\r\n$3\r\n1.5\r\n$1\r\np\r\n$2\r\n#3\r\n*2\r\n$1\r\na\r\n$1\r\nx\r\n"
                    + "$2\r\nd2\r\n$3\r\n0.5\r\n$-1\r\n$4\r\n$abc\r\n*2\r\n$1\r\nn\r\n$3\r\n2.5\r\n",
                    SearchKit.Map<SearchQueryRequest, SearchQueryResult>(command, result, R2), R2, "search");
                SearchKit.Wire("%5\r\n+attributes\r\n*0\r\n+format\r\n+STRING\r\n+results\r\n*2\r\n"
                    + "%6\r\n+id\r\n$2\r\nd1\r\n+score\r\n,1.5\r\n+payload\r\n$1\r\np\r\n+sortkey\r\n$2\r\n#3\r\n+extra_attributes\r\n%1\r\n$1\r\na\r\n$1\r\nx\r\n+values\r\n*0\r\n"
                    + "%6\r\n+id\r\n$2\r\nd2\r\n+score\r\n,0.5\r\n+payload\r\n_\r\n+sortkey\r\n$4\r\n$abc\r\n+extra_attributes\r\n%1\r\n$1\r\nn\r\n$3\r\n2.5\r\n+values\r\n*0\r\n"
                    + "+total_results\r\n:2\r\n+warning\r\n*0\r\n",
                    SearchKit.Map<SearchQueryRequest, SearchQueryResult>(command, result, R3), R3, "search");

                DataTypeCommand noContent = SearchKit.Parse("FT.SEARCH", "idx", "q", "NOCONTENT");
                SearchQueryResult keys = new SearchQueryResult { TotalResults = 5, IsSearch = true };
                keys.Rows.Add(Row("d1", 0, null, null));
                keys.Rows.Add(Row("d2", 0, null, null));
                keys.Warnings.Add("Timeout limit was reached");
                SearchKit.Wire("*3\r\n:5\r\n$2\r\nd1\r\n$2\r\nd2\r\n", SearchKit.Map<SearchQueryRequest, SearchQueryResult>(noContent, keys, R2), R2, "NOCONTENT");
                SearchKit.Wire("%5\r\n+attributes\r\n*0\r\n+format\r\n+STRING\r\n+results\r\n*2\r\n%2\r\n+id\r\n$2\r\nd1\r\n+values\r\n*0\r\n%2\r\n+id\r\n$2\r\nd2\r\n+values\r\n*0\r\n"
                    + "+total_results\r\n:5\r\n+warning\r\n*1\r\n+Timeout limit was reached\r\n",
                    SearchKit.Map<SearchQueryRequest, SearchQueryResult>(noContent, keys, R3), R3, "NOCONTENT");

                DataTypeCommand explain = SearchKit.Parse("FT.SEARCH", "idx", "q", "WITHSCORES", "EXPLAINSCORE", "NOCONTENT");
                SearchQueryResult explained = new SearchQueryResult { TotalResults = 1, IsSearch = true };
                SearchResultRow row = Row("d1", 2, null, null);
                row.ScoreExplanation = new SearchValue { Kind = SearchValueKindEnum.Array, Items = new List<SearchValue> { Simple("Final TFIDF") } };
                explained.Rows.Add(row);
                SearchKit.Wire("*3\r\n:1\r\n$2\r\nd1\r\n*2\r\n$1\r\n2\r\n*1\r\n+Final TFIDF\r\n",
                    SearchKit.Map<SearchQueryRequest, SearchQueryResult>(explain, explained, R2), R2, "EXPLAINSCORE");
            }));

            cases.Add(SearchKit.Fixed("T-SRCH-21", "FT.AGGREGATE replies, with cursors and FORMAT EXPAND", () =>
            {
                DataTypeCommand cursor = SearchKit.Parse("FT.AGGREGATE", "idx", "*", "WITHCURSOR");
                SearchQueryResult result = new SearchQueryResult { TotalResults = 1, CursorId = 42 };
                result.Rows.Add(Row(null, 0, null, null, Field("a", Num(1))));
                SearchKit.Wire("*2\r\n*2\r\n:1\r\n*2\r\n$1\r\na\r\n$1\r\n1\r\n:42\r\n",
                    SearchKit.Map<SearchAggregateRequest, SearchQueryResult>(cursor, result, R2), R2, "cursor");
                SearchKit.Wire("*2\r\n%5\r\n+attributes\r\n*0\r\n+format\r\n+STRING\r\n+results\r\n*1\r\n%2\r\n+extra_attributes\r\n%1\r\n$1\r\na\r\n$1\r\n1\r\n+values\r\n*0\r\n"
                    + "+total_results\r\n:1\r\n+warning\r\n*0\r\n:42\r\n",
                    SearchKit.Map<SearchAggregateRequest, SearchQueryResult>(cursor, result, R3), R3, "cursor");

                DataTypeCommand expand = SearchKit.Parse("FT.AGGREGATE", "idx", "*", "FORMAT", "EXPAND", "DIALECT", "3");
                SearchQueryResult typed = new SearchQueryResult { TotalResults = 1 };
                typed.Rows.Add(Row(null, 0, null, null, Field("a", Num(1)), Field("b", Num(1.5))));
                SearchKit.Wire("%5\r\n+attributes\r\n*0\r\n+format\r\n+EXPAND\r\n+results\r\n*1\r\n%2\r\n+extra_attributes\r\n%2\r\n$1\r\na\r\n:1\r\n$1\r\nb\r\n,1.5\r\n+values\r\n*0\r\n"
                    + "+total_results\r\n:1\r\n+warning\r\n*0\r\n",
                    SearchKit.Map<SearchAggregateRequest, SearchQueryResult>(expand, typed, R3), R3, "EXPAND");

                DataTypeCommand read = SearchKit.Parse("FT.CURSOR", "READ", "idx", "42");
                SearchQueryResult chunk = new SearchQueryResult { TotalResults = 1, CursorId = 0 };
                chunk.Rows.Add(Row(null, 0, null, null, Field("a", Bulk("x"))));
                SearchKit.Wire("*2\r\n*2\r\n:1\r\n*2\r\n$1\r\na\r\n$1\r\nx\r\n:0\r\n",
                    SearchKit.Map<SearchCursorRequest, SearchQueryResult>(read, chunk, R2), R2, "FT.CURSOR READ");
                SearchKit.Wire("+OK\r\n", SearchKit.Map<SearchCursorRequest, OkResult>(SearchKit.Parse("FT.CURSOR", "DEL", "idx", "42"), new OkResult(), R2), R2, "FT.CURSOR DEL");
                SearchKit.Wire(":-1\r\n", SearchKit.Map<SearchIndexNameRequest, CountResult>(SearchKit.Parse("FT.CURSOR", "GC", "idx", "0"), new CountResult { Count = -1 }, R2), R2, "FT.CURSOR GC");
            }));

            cases.Add(SearchKit.Fixed("T-SRCH-22", "FT.PROFILE wraps the reply with the profile", () =>
            {
                DataTypeCommand command = SearchKit.Parse("FT.PROFILE", "idx", "AGGREGATE", "QUERY", "*");
                SearchQueryResult result = new SearchQueryResult
                {
                    TotalResults = 0,
                    Profile = new SearchValue { Kind = SearchValueKindEnum.Array, Items = new List<SearchValue> { Bulk("Shards") } }
                };
                SearchKit.Wire("*2\r\n*1\r\n:0\r\n*1\r\n$6\r\nShards\r\n", SearchKit.Map<SearchProfileRequest, SearchQueryResult>(command, result, R2), R2, "profile");
                SearchKit.Wire("%2\r\n+Results\r\n%5\r\n+attributes\r\n*0\r\n+format\r\n+STRING\r\n+results\r\n*0\r\n+total_results\r\n:0\r\n+warning\r\n*0\r\n+Profile\r\n*1\r\n$6\r\nShards\r\n",
                    SearchKit.Map<SearchProfileRequest, SearchQueryResult>(command, result, R3), R3, "profile");
            }));

            cases.Add(SearchKit.Fixed("T-SRCH-23", "FT.EXPLAIN is one bulk string; FT.EXPLAINCLI one simple string per line", () =>
            {
                SearchExplainResult text = new SearchExplainResult { Text = "INTERSECT {\n  a\n}\n" };
                SearchKit.Wire("$18\r\nINTERSECT {\n  a\n}\n\r\n", SearchKit.Map<SearchExplainRequest, SearchExplainResult>(SearchKit.Parse("FT.EXPLAIN", "idx", "q"), text, R2), R2, "explain");
                CommandReply cli = SearchKit.Map<SearchExplainRequest, SearchExplainResult>(SearchKit.Parse("FT.EXPLAINCLI", "idx", "q"), text, R3);
                SearchKit.Wire("*4\r\n+INTERSECT {\r\n+  a\r\n+}\r\n+\r\n", cli, R3, "explaincli");
            }));

            cases.Add(SearchKit.Fixed("T-SRCH-24", "FT.SPELLCHECK replies", () =>
            {
                DataTypeCommand command = SearchKit.Parse("FT.SPELLCHECK", "idx", "helo world", "FULLSCOREINFO");
                SearchSpellCheckResult result = new SearchSpellCheckResult { TotalDocs = 10 };
                SearchSpellCheckTerm missing = new SearchSpellCheckTerm { Term = Bytes("helo") };
                missing.Suggestions.Add(new SearchSpellCheckSuggestion { Suggestion = Bytes("hello"), Score = 0.5 });
                result.Terms.Add(missing);
                result.Terms.Add(new SearchSpellCheckTerm { Term = Bytes("world"), FoundInIndex = true });
                SearchKit.Wire("*3\r\n:10\r\n*3\r\n+TERM\r\n$4\r\nhelo\r\n*1\r\n*2\r\n$3\r\n0.5\r\n$5\r\nhello\r\n*3\r\n+TERM\r\n$5\r\nworld\r\n+term exists in index\r\n",
                    SearchKit.Map<SearchSpellCheckRequest, SearchSpellCheckResult>(command, result, R2), R2, "spellcheck");
                SearchKit.Wire("%2\r\n+total_docs\r\n:10\r\n+results\r\n%2\r\n$4\r\nhelo\r\n*1\r\n%1\r\n$5\r\nhello\r\n,0.5\r\n$5\r\nworld\r\n-term exists in index\r\n",
                    SearchKit.Map<SearchSpellCheckRequest, SearchSpellCheckResult>(command, result, R3), R3, "spellcheck");
                DataTypeCommand plain = SearchKit.Parse("FT.SPELLCHECK", "idx", "helo");
                SearchSpellCheckResult empty = new SearchSpellCheckResult();
                empty.Terms.Add(new SearchSpellCheckTerm { Term = Bytes("helo") });
                SearchKit.Wire("*1\r\n*3\r\n+TERM\r\n$4\r\nhelo\r\n*0\r\n", SearchKit.Map<SearchSpellCheckRequest, SearchSpellCheckResult>(plain, empty, R2), R2, "no suggestions");
                SearchKit.Wire("%1\r\n+results\r\n%1\r\n$4\r\nhelo\r\n*0\r\n", SearchKit.Map<SearchSpellCheckRequest, SearchSpellCheckResult>(plain, empty, R3), R3, "no suggestions");
            }));

            cases.Add(SearchKit.Fixed("T-SRCH-25", "FT.SYNDUMP and FT.CONFIG replies", () =>
            {
                SearchSynonymDumpResult syn = new SearchSynonymDumpResult();
                syn.Terms.Add(new SearchSynonymTerm { Term = Bytes("a"), GroupIds = new List<string> { "g1", "g2" } });
                DataTypeCommand dump = SearchKit.Parse("FT.SYNDUMP", "idx");
                SearchKit.Wire("*2\r\n$1\r\na\r\n*2\r\n$2\r\ng1\r\n$2\r\ng2\r\n", SearchKit.Map<SearchIndexNameRequest, SearchSynonymDumpResult>(dump, syn, R2), R2, "syndump");
                SearchKit.Wire("%1\r\n$1\r\na\r\n*2\r\n$2\r\ng1\r\n$2\r\ng2\r\n", SearchKit.Map<SearchIndexNameRequest, SearchSynonymDumpResult>(dump, syn, R3), R3, "syndump");

                SearchConfigResult config = new SearchConfigResult();
                config.Options.Add(new SearchConfigOption { Name = "TIMEOUT", Value = "500", Description = "Query timeout" });
                config.Options.Add(new SearchConfigOption { Name = "X", Value = null, Description = "Unset" });
                DataTypeCommand get = SearchKit.Parse("FT.CONFIG", "GET", "*");
                SearchKit.Wire("*2\r\n*2\r\n+TIMEOUT\r\n$3\r\n500\r\n*2\r\n+X\r\n$-1\r\n", SearchKit.Map<SearchConfigRequest, SearchConfigResult>(get, config, R2), R2, "config get");
                SearchKit.Wire("%2\r\n+TIMEOUT\r\n$3\r\n500\r\n+X\r\n_\r\n", SearchKit.Map<SearchConfigRequest, SearchConfigResult>(get, config, R3), R3, "config get");
                SearchConfigResult one = new SearchConfigResult();
                one.Options.Add(config.Options[0]);
                DataTypeCommand help = SearchKit.Parse("FT.CONFIG", "HELP", "TIMEOUT");
                SearchKit.Wire("*1\r\n*5\r\n+TIMEOUT\r\n+Description\r\n+Query timeout\r\n+Value\r\n$3\r\n500\r\n", SearchKit.Map<SearchConfigRequest, SearchConfigResult>(help, one, R2), R2, "config help");
                SearchKit.Wire("%1\r\n+TIMEOUT\r\n%2\r\n+Description\r\n+Query timeout\r\n+Value\r\n$3\r\n500\r\n", SearchKit.Map<SearchConfigRequest, SearchConfigResult>(help, one, R3), R3, "config help");
                DataTypeCommand set = SearchKit.Parse("FT.CONFIG", "SET", "TIMEOUT", "100");
                SearchKit.Wire("+OK\r\n", SearchKit.Map<SearchConfigRequest, SearchConfigResult>(set, new SearchConfigResult(), R2), R2, "config set");
                SearchKit.Wire("+EXCESSARGS\r\n", SearchKit.Map<SearchConfigRequest, SearchConfigResult>(set, new SearchConfigResult { ExcessArguments = true }, R3), R3, "config set excess");
            }));

            cases.Add(SearchKit.Fixed("T-SRCH-26", "Suggestions, sets, counts, and OK", () =>
            {
                SearchSuggestionsResult sugs = new SearchSuggestionsResult();
                sugs.Suggestions.Add(new SearchSuggestion { Text = Bytes("hello"), Score = 2, Payload = Bytes("p") });
                sugs.Suggestions.Add(new SearchSuggestion { Text = Bytes("help"), Score = 0.25, Payload = null });
                DataTypeCommand full = SearchKit.Parse("FT.SUGGET", "k", "he", "WITHSCORES", "WITHPAYLOADS");
                SearchKit.Wire("*6\r\n$5\r\nhello\r\n$1\r\n2\r\n$1\r\np\r\n$4\r\nhelp\r\n$4\r\n0.25\r\n$-1\r\n", SearchKit.Map<SearchSuggestionGetRequest, SearchSuggestionsResult>(full, sugs, R2), R2, "sugget");
                SearchKit.Wire("*6\r\n$5\r\nhello\r\n,2\r\n$1\r\np\r\n$4\r\nhelp\r\n,0.25\r\n_\r\n", SearchKit.Map<SearchSuggestionGetRequest, SearchSuggestionsResult>(full, sugs, R3), R3, "sugget");
                SearchKit.Wire("*2\r\n$5\r\nhello\r\n$4\r\nhelp\r\n", SearchKit.Map<SearchSuggestionGetRequest, SearchSuggestionsResult>(SearchKit.Parse("FT.SUGGET", "k", "he"), sugs, R2), R2, "sugget plain");

                SearchStringsResult strings = new SearchStringsResult();
                strings.Values.Add(Bytes("a"));
                strings.Values.Add(Bytes("b"));
                foreach (string[] call in new[] { new[] { "FT.TAGVALS", "idx", "t" }, new[] { "FT.ALIASLIST", "idx" } })
                {
                    DataTypeCommand c = SearchKit.Parse(call);
                    SearchKit.Wire("*2\r\n$1\r\na\r\n$1\r\nb\r\n", MapStrings(c, strings, R2), R2, call[0]);
                    SearchKit.Wire("~2\r\n$1\r\na\r\n$1\r\nb\r\n", MapStrings(c, strings, R3), R3, call[0]);
                }
                SearchKit.Wire("~2\r\n$1\r\na\r\n$1\r\nb\r\n", SearchKit.Map<SearchDictionaryRequest, SearchStringsResult>(SearchKit.Parse("FT.DICTDUMP", "d"), strings, R3), R3, "dictdump");
                SearchListResult list = new SearchListResult();
                list.Names.Add(Bytes("idx"));
                SearchKit.Wire("~1\r\n$3\r\nidx\r\n", SearchKit.Map<SearchListRequest, SearchListResult>(SearchKit.Parse("FT._LIST"), list, R3), R3, "_list");
                SearchKit.Wire("*1\r\n$3\r\nidx\r\n", SearchKit.Map<SearchListRequest, SearchListResult>(SearchKit.Parse("FT._LIST"), list, R2), R2, "_list");
                SearchKit.Wire(":3\r\n", SearchKit.Map<KeyRequest, CountResult>(SearchKit.Parse("FT.SUGLEN", "k"), new CountResult { Count = 3 }, R2), R2, "suglen");
                SearchKit.Wire(":1\r\n", SearchKit.Map<SearchSuggestionAddRequest, CountResult>(SearchKit.Parse("FT.SUGADD", "k", "s", "1"), new CountResult { Count = 1 }, R3), R3, "sugadd");
                SearchKit.Wire(":0\r\n", SearchKit.Map<SearchSuggestionDeleteRequest, CountResult>(SearchKit.Parse("FT.SUGDEL", "k", "s"), new CountResult { Count = 0 }, R2), R2, "sugdel");
                SearchKit.Wire(":2\r\n", SearchKit.Map<SearchDictionaryRequest, CountResult>(SearchKit.Parse("FT.DICTADD", "d", "a", "b"), new CountResult { Count = 2 }, R2), R2, "dictadd");
                foreach (string[] call in new[]
                {
                    new[] { "FT.ALIASADD", "a", "idx" }, new[] { "FT.ALIASUPDATE", "a", "idx" }, new[] { "FT.ALIASDEL", "a" },
                    new[] { "FT.DROPINDEX", "idx" }, new[] { "FT.SYNUPDATE", "idx", "g", "a" }, new[] { "FT.ALTER", "idx", "SCHEMA", "ADD", "f", "TEXT" }
                })
                {
                    DataTypeCommand c = SearchKit.Parse(call);
                    SearchKit.Wire("+OK\r\n", c.ExecuteReplyForOk(), R3, call[0]);
                }
            }));

            cases.Add(SearchKit.Fixed("T-SRCH-27", "FT.INFO, FT.HYBRID, and value mapping", () =>
            {
                SearchValue info = new SearchValue { Kind = SearchValueKindEnum.Map };
                info.Entries.Add(new KeyValuePair<SearchValue, SearchValue>(Simple("index_name"), Bulk("idx")));
                info.Entries.Add(new KeyValuePair<SearchValue, SearchValue>(Simple("num_docs"), new SearchValue { Kind = SearchValueKindEnum.Integer, Integer = 7 }));
                info.Entries.Add(new KeyValuePair<SearchValue, SearchValue>(Simple("ratio"), new SearchValue { Kind = SearchValueKindEnum.Double, Number = 0.5 }));
                info.Entries.Add(new KeyValuePair<SearchValue, SearchValue>(Simple("missing"), new SearchValue()));
                DataTypeCommand command = SearchKit.Parse("FT.INFO", "idx");
                SearchKit.Wire("*8\r\n+index_name\r\n$3\r\nidx\r\n+num_docs\r\n:7\r\n+ratio\r\n$3\r\n0.5\r\n+missing\r\n$-1\r\n",
                    SearchKit.Map<SearchIndexNameRequest, SearchValueResult>(command, new SearchValueResult { Value = info }, R2), R2, "info");
                SearchKit.Wire("%4\r\n+index_name\r\n$3\r\nidx\r\n+num_docs\r\n:7\r\n+ratio\r\n,0.5\r\n+missing\r\n_\r\n",
                    SearchKit.Map<SearchIndexNameRequest, SearchValueResult>(command, new SearchValueResult { Value = info }, R3), R3, "info");
                SearchValue hybrid = new SearchValue { Kind = SearchValueKindEnum.Set, Items = new List<SearchValue> { Bulk("x"), new SearchValue { Kind = SearchValueKindEnum.Error, Bytes = Bytes("oops") } } };
                SearchKit.Wire("~2\r\n$1\r\nx\r\n-oops\r\n",
                    SearchKit.Map<SearchHybridRequest, SearchValueResult>(SearchKit.Parse("FT.HYBRID", "idx", "SEARCH", "q", "VSIM", "@v", "$b"), new SearchValueResult { Value = hybrid }, R3), R3, "hybrid");
                SearchKit.Wire("$3\r\n2.5\r\n", SearchReplies.ToReply(Num(2.5), false), R3, "number as text");
                SearchKit.Wire(":2\r\n", SearchReplies.ToReply(Num(2), true), R3, "integral number expanded");
                SearchKit.Wire(",2.5\r\n", SearchReplies.ToReply(Num(2.5), true), R3, "number expanded");
                SearchKit.Wire("_\r\n", SearchReplies.ToReply(null, false), R3, "null");
            }));

            cases.Add(SearchKit.Fixed("T-SRCH-28", "Number texts follow RediSearch (integers, %.12g, and #%.17g sort keys)", () =>
            {
                Check.Equal("1", SearchNumberFormat.RowNumber(1.0), "integral");
                Check.Equal("-42", SearchNumberFormat.RowNumber(-42.0), "negative integral");
                Check.Equal("0.1", SearchNumberFormat.RowNumber(0.1), "0.1");
                Check.Equal("0.333333333333", SearchNumberFormat.RowNumber(1.0 / 3), "a third");
                Check.Equal("1e+20", SearchNumberFormat.RowNumber(1e20), "beyond 64 bits");
                Check.Equal("1e-05", SearchNumberFormat.RowNumber(0.00001), "small");
                Check.Equal("inf", SearchNumberFormat.RowNumber(double.PositiveInfinity), "inf");
                Check.Equal("-inf", SearchNumberFormat.RowNumber(double.NegativeInfinity), "-inf");
                Check.Equal("#0.10000000000000001", SearchNumberFormat.SortKeyNumber(0.1), "sort key");
                Check.Equal("#3", SearchNumberFormat.SortKeyNumber(3), "integral sort key");
                Check.Equal("1.23456789012e+14", SearchNumberFormat.FormatG(123456789012345, 12), "exponent form");
                Check.Equal("123456", SearchNumberFormat.FormatG(123456, 6), "six digits");
                Check.Equal("1.23457e+06", SearchNumberFormat.FormatG(1234567, 6), "rounds into exponent form");
                Check.Equal("0.0001", SearchNumberFormat.FormatG(0.0001, 6), "-4 exponent stays fixed");
            }));
        }

        private static CommandReply ExecuteReplyForOk(this DataTypeCommand command)
        {
            if (command is DataTypeCommand<SearchAliasRequest, OkResult> alias) return alias.MapReply(new OkResult(), R3);
            if (command is DataTypeCommand<SearchDropIndexRequest, OkResult> drop) return drop.MapReply(new OkResult(), R3);
            if (command is DataTypeCommand<SearchSynonymUpdateRequest, OkResult> syn) return syn.MapReply(new OkResult(), R3);
            if (command is DataTypeCommand<SearchAlterRequest, OkResult> alter) return alter.MapReply(new OkResult(), R3);
            throw new System.InvalidOperationException(command.Name + " does not reply OK");
        }

        private static CommandReply MapStrings(DataTypeCommand command, SearchStringsResult result, ReplyProtocolEnum protocol)
        {
            if (command is DataTypeCommand<SearchTagValuesRequest, SearchStringsResult> tags) return tags.MapReply(result, protocol);
            return SearchKit.Map<SearchIndexNameRequest, SearchStringsResult>(command, result, protocol);
        }

        private static byte[] Bytes(string s)
        {
            return Encoding.UTF8.GetBytes(s);
        }

        private static SearchValue Bulk(string s)
        {
            return new SearchValue { Kind = SearchValueKindEnum.Bulk, Bytes = Bytes(s) };
        }

        private static SearchValue Simple(string s)
        {
            return new SearchValue { Kind = SearchValueKindEnum.Simple, Bytes = Bytes(s) };
        }

        private static SearchValue Num(double d)
        {
            return new SearchValue { Kind = SearchValueKindEnum.Number, Number = d };
        }

        private static SearchResultField Field(string name, SearchValue value)
        {
            return new SearchResultField { Name = Bytes(name), Value = value };
        }

        private static SearchResultRow Row(string? key, double score, byte[]? payload, SearchValue? sortKey, params SearchResultField[] fields)
        {
            SearchResultRow row = new SearchResultRow { Key = key == null ? null : Bytes(key), Score = score, Payload = payload, SortKey = sortKey };
            row.Fields.AddRange(fields);
            return row;
        }
    }
}
