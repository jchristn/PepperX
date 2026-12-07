namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;

    /// <summary>
    /// RESP2 and RESP3 reply mappers for the Query Engine commands, built from RediSearch 8.12.1's reply code
    /// (<c>sendChunk</c>, <c>serializeResult</c>, <c>SpellCheck_Reply</c>, <c>RSConfig_DumpProto</c>, ...).
    /// </summary>
    public static class SearchReplies
    {
        #region Public-Methods

        /// <summary>
        /// <c>+OK</c>.
        /// </summary>
        /// <typeparam name="TRequest">Request type.</typeparam>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Ok<TRequest>(TRequest request, OkResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Ok;
        }

        /// <summary>
        /// An integer.
        /// </summary>
        /// <typeparam name="TRequest">Request type.</typeparam>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Count<TRequest>(TRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            return CommandReply.Int(result.Count);
        }

        /// <summary>
        /// An open-ended reply (<c>FT.INFO</c>).
        /// </summary>
        /// <typeparam name="TRequest">Request type.</typeparam>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Value<TRequest>(TRequest request, SearchValueResult result, ReplyProtocolEnum protocol)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            if (protocol == ReplyProtocolEnum.Resp3 && result.Resp3Value != null) return ToReply(result.Resp3Value, false);
            return ToReply(result.Value, false);
        }

        /// <summary>
        /// A set of strings (<c>FT.TAGVALS</c>, <c>FT.ALIASLIST</c>, <c>FT.DICTDUMP</c>; RESP2 an array).
        /// </summary>
        /// <typeparam name="TRequest">Request type.</typeparam>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Strings<TRequest>(TRequest request, SearchStringsResult result, ReplyProtocolEnum protocol)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            return BulkSet(result.Values);
        }

        /// <summary>
        /// <c>FT._LIST</c>: a set of names, or the cluster-state payload.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply List(SearchListRequest request, SearchListResult result, ReplyProtocolEnum protocol)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            if (result.ClusterState != null) return ToReply(result.ClusterState, false);
            return BulkSet(result.Names);
        }

        /// <summary>
        /// <c>FT.SEARCH</c>. RESP2: <c>[total, key, [score], [payload], [sortkey], [field, value, ...], ...]</c>.
        /// RESP3: a map of <c>attributes</c>, <c>format</c>, <c>results</c> (one map per row), <c>total_results</c>,
        /// <c>warning</c>. With <c>WITHCURSOR</c> wrapped as <c>[reply, cursor id]</c>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Search(SearchQueryRequest request, SearchQueryResult result, ReplyProtocolEnum protocol)
        {
            return Query(request, result, protocol);
        }

        /// <summary>
        /// <c>FT.AGGREGATE</c>: as <see cref="Search"/> without keys.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Aggregate(SearchAggregateRequest request, SearchQueryResult result, ReplyProtocolEnum protocol)
        {
            return Query(request, result, protocol);
        }

        /// <summary>
        /// <c>FT.CURSOR READ</c>: <c>[reply, cursor id]</c>, rows shaped by <see cref="SearchQueryResult.Origin"/>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply CursorRead(SearchCursorRequest request, SearchQueryResult result, ReplyProtocolEnum protocol)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            SearchQueryRequestBase origin = result.Origin ?? new SearchAggregateRequest();
            CommandReply body = QueryBody(origin, result, protocol, result.IsSearch || origin.IsSearch);
            return CommandReply.Arr(body, CommandReply.Int(result.CursorId ?? 0));
        }

        /// <summary>
        /// <c>FT.PROFILE</c>. RESP2: <c>[reply, profile]</c>. RESP3: <c>{Results: reply, Profile: profile}</c>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Profile(SearchProfileRequest request, SearchQueryResult result, ReplyProtocolEnum protocol)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (result == null) throw new ArgumentNullException(nameof(result));
            SearchQueryRequestBase inner = request.Query ?? new SearchAggregateRequest();
            CommandReply body = QueryBody(inner, result, protocol, inner.IsSearch);
            CommandReply profile = result.Profile != null ? ToReply(result.Profile, false) : CommandReply.EmptyArray;
            if (protocol == ReplyProtocolEnum.Resp3)
            {
                return CommandReply.MapOf(new List<KeyValuePair<CommandReply, CommandReply>>
                {
                    Entry("Results", body),
                    Entry("Profile", profile)
                });
            }
            return CommandReply.Arr(body, profile);
        }

        /// <summary>
        /// <c>FT.HYBRID</c>: the engine's reply tree.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Hybrid(SearchHybridRequest request, SearchValueResult result, ReplyProtocolEnum protocol)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            return ToReply(result.Value, false);
        }

        /// <summary>
        /// <c>FT.EXPLAIN</c>: one bulk string.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Explain(SearchExplainRequest request, SearchExplainResult result, ReplyProtocolEnum protocol)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            return CommandReply.Bulk(Encoding.UTF8.GetBytes(result.Text));
        }

        /// <summary>
        /// <c>FT.EXPLAINCLI</c>: the text split at each newline (<c>strsep</c>, so a trailing newline gives a final
        /// empty line), each a simple string with <c>\r</c> and <c>\n</c> escaped.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply ExplainCli(SearchExplainRequest request, SearchExplainResult result, ReplyProtocolEnum protocol)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            List<CommandReply> lines = new List<CommandReply>();
            foreach (string line in result.Text.Split('\n'))
            {
                lines.Add(CommandReply.Simple(line.Replace("\r", "\\r")));
            }
            return CommandReply.Arr(lines);
        }

        /// <summary>
        /// <c>FT.SPELLCHECK</c>. RESP2: <c>[[TERM, term, [[score, suggestion], ...]], ...]</c> (with
        /// <c>FULLSCOREINFO</c> the document count first, and found terms as <c>[TERM, term, term exists in index]</c>).
        /// RESP3: <c>{results: {term: [{suggestion: score}, ...]}}</c> (with <c>FULLSCOREINFO</c> a <c>total_docs</c>
        /// entry first, and found terms mapped to an error).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply SpellCheck(SearchSpellCheckRequest request, SearchSpellCheckResult result, ReplyProtocolEnum protocol)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (result == null) throw new ArgumentNullException(nameof(result));
            if (protocol == ReplyProtocolEnum.Resp3)
            {
                List<KeyValuePair<CommandReply, CommandReply>> terms = new List<KeyValuePair<CommandReply, CommandReply>>();
                foreach (SearchSpellCheckTerm term in result.Terms)
                {
                    if (term.FoundInIndex)
                    {
                        terms.Add(new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk(term.Term), CommandReply.Error("term exists in index")));
                        continue;
                    }
                    List<CommandReply> suggestions = new List<CommandReply>();
                    foreach (SearchSpellCheckSuggestion s in term.Suggestions)
                    {
                        suggestions.Add(CommandReply.MapOf(new List<KeyValuePair<CommandReply, CommandReply>>
                        {
                            new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk(s.Suggestion), CommandReply.Dbl(s.Score))
                        }));
                    }
                    terms.Add(new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk(term.Term), CommandReply.Arr(suggestions)));
                }
                List<KeyValuePair<CommandReply, CommandReply>> root = new List<KeyValuePair<CommandReply, CommandReply>>();
                if (request.FullScoreInfo) root.Add(Entry("total_docs", CommandReply.Int(result.TotalDocs)));
                root.Add(Entry("results", CommandReply.MapOf(terms)));
                return CommandReply.MapOf(root);
            }
            List<CommandReply> items = new List<CommandReply>();
            if (request.FullScoreInfo) items.Add(CommandReply.Int(result.TotalDocs));
            foreach (SearchSpellCheckTerm term in result.Terms)
            {
                if (term.FoundInIndex)
                {
                    items.Add(CommandReply.Arr(CommandReply.Simple("TERM"), CommandReply.Bulk(term.Term), CommandReply.Simple("term exists in index")));
                    continue;
                }
                List<CommandReply> suggestions = new List<CommandReply>();
                foreach (SearchSpellCheckSuggestion s in term.Suggestions)
                {
                    suggestions.Add(CommandReply.Arr(CommandReply.Dbl(s.Score), CommandReply.Bulk(s.Suggestion)));
                }
                items.Add(CommandReply.Arr(CommandReply.Simple("TERM"), CommandReply.Bulk(term.Term), CommandReply.Arr(suggestions)));
            }
            return CommandReply.Arr(items);
        }

        /// <summary>
        /// <c>FT.SYNDUMP</c>: a map of term to group ids (RESP2 flat).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply SynonymDump(SearchIndexNameRequest request, SearchSynonymDumpResult result, ReplyProtocolEnum protocol)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            List<KeyValuePair<CommandReply, CommandReply>> entries = new List<KeyValuePair<CommandReply, CommandReply>>();
            foreach (SearchSynonymTerm term in result.Terms)
            {
                List<CommandReply> ids = new List<CommandReply>();
                foreach (string id in term.GroupIds) ids.Add(CommandReply.Bulk(Encoding.UTF8.GetBytes(id)));
                entries.Add(new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk(term.Term), CommandReply.Arr(ids)));
            }
            return CommandReply.MapOf(entries);
        }

        /// <summary>
        /// <c>FT.CONFIG</c>. GET: RESP2 <c>[[name, value], ...]</c>, RESP3 <c>{name: value}</c>. HELP: RESP2
        /// <c>[[name, Description, text, Value, value], ...]</c>, RESP3 <c>{name: {Description: text, Value: value}}</c>.
        /// SET: <c>+OK</c> or <c>+EXCESSARGS</c>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Config(SearchConfigRequest request, SearchConfigResult result, ReplyProtocolEnum protocol)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (result == null) throw new ArgumentNullException(nameof(result));
            if (request.Action == SearchConfigActionEnum.Set) return CommandReply.Simple(result.ExcessArguments ? "EXCESSARGS" : "OK");
            bool help = request.Action == SearchConfigActionEnum.Help;
            if (protocol == ReplyProtocolEnum.Resp3)
            {
                List<KeyValuePair<CommandReply, CommandReply>> map = new List<KeyValuePair<CommandReply, CommandReply>>();
                foreach (SearchConfigOption o in result.Options)
                {
                    CommandReply value = BulkOrNil(o.Value);
                    if (help)
                    {
                        value = CommandReply.MapOf(new List<KeyValuePair<CommandReply, CommandReply>>
                        {
                            Entry("Description", CommandReply.Simple(o.Description)),
                            Entry("Value", value)
                        });
                    }
                    map.Add(new KeyValuePair<CommandReply, CommandReply>(CommandReply.Simple(o.Name), value));
                }
                return CommandReply.MapOf(map);
            }
            List<CommandReply> items = new List<CommandReply>();
            foreach (SearchConfigOption o in result.Options)
            {
                if (help)
                {
                    items.Add(CommandReply.Arr(CommandReply.Simple(o.Name), CommandReply.Simple("Description"), CommandReply.Simple(o.Description), CommandReply.Simple("Value"), BulkOrNil(o.Value)));
                }
                else
                {
                    items.Add(CommandReply.Arr(CommandReply.Simple(o.Name), BulkOrNil(o.Value)));
                }
            }
            return CommandReply.Arr(items);
        }

        /// <summary>
        /// <c>FT.SUGGET</c>: a flat array of suggestion, [score], [payload or null].
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Suggestions(SearchSuggestionGetRequest request, SearchSuggestionsResult result, ReplyProtocolEnum protocol)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (result == null) throw new ArgumentNullException(nameof(result));
            List<CommandReply> items = new List<CommandReply>();
            foreach (SearchSuggestion s in result.Suggestions)
            {
                items.Add(CommandReply.Bulk(s.Text));
                if (request.WithScores) items.Add(CommandReply.Dbl(s.Score));
                if (request.WithPayloads) items.Add(CommandReply.BulkOrNil(s.Payload));
            }
            return CommandReply.Arr(items);
        }

        /// <summary>
        /// Map a <see cref="SearchValue"/> to a reply.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <param name="expand">True under <c>FORMAT EXPAND</c>: numbers typed (integer when integral, else double).</param>
        /// <returns>Reply.</returns>
        public static CommandReply ToReply(SearchValue? value, bool expand)
        {
            if (value == null) return CommandReply.Nil;
            switch (value.Kind)
            {
                case SearchValueKindEnum.Bulk:
                    return CommandReply.Bulk(value.Bytes ?? Array.Empty<byte>());
                case SearchValueKindEnum.Simple:
                    // Through the key codec so a simple string holding key bytes (an FT.INFO prefix) keeps them exactly.
                    return CommandReply.Simple(RedisKeyCodec.Decode(value.Bytes ?? Array.Empty<byte>()));
                case SearchValueKindEnum.Error:
                    return CommandReply.Error(Encoding.UTF8.GetString(value.Bytes ?? Array.Empty<byte>()));
                case SearchValueKindEnum.Integer:
                    return CommandReply.Int(value.Integer);
                case SearchValueKindEnum.Double:
                    return CommandReply.Dbl(value.Number);
                case SearchValueKindEnum.Number:
                    if (expand)
                    {
                        long l;
                        if (!Double.IsNaN(value.Number) && !Double.IsInfinity(value.Number) && Math.Floor(value.Number) == value.Number && value.Number >= -9223372036854775808.0 && value.Number < 9223372036854775807.0)
                        {
                            l = (long)value.Number;
                            return CommandReply.Int(l);
                        }
                        return CommandReply.Dbl(value.Number);
                    }
                    return CommandReply.Bulk(Encoding.ASCII.GetBytes(SearchNumberFormat.RowNumber(value.Number)));
                case SearchValueKindEnum.Array:
                    List<CommandReply> items = new List<CommandReply>();
                    foreach (SearchValue v in value.Items) items.Add(ToReply(v, expand));
                    return CommandReply.Arr(items);
                case SearchValueKindEnum.Set:
                    List<CommandReply> members = new List<CommandReply>();
                    foreach (SearchValue v in value.Items) members.Add(ToReply(v, expand));
                    return CommandReply.SetOf(members);
                case SearchValueKindEnum.Map:
                    List<KeyValuePair<CommandReply, CommandReply>> entries = new List<KeyValuePair<CommandReply, CommandReply>>();
                    foreach (KeyValuePair<SearchValue, SearchValue> e in value.Entries)
                    {
                        entries.Add(new KeyValuePair<CommandReply, CommandReply>(ToReply(e.Key, expand), ToReply(e.Value, expand)));
                    }
                    return CommandReply.MapOf(entries);
                default:
                    return CommandReply.Nil;
            }
        }

        #endregion

        #region Private-Methods

        private static KeyValuePair<CommandReply, CommandReply> Entry(string key, CommandReply value)
        {
            return new KeyValuePair<CommandReply, CommandReply>(CommandReply.Simple(key), value);
        }

        private static CommandReply BulkOrNil(string? s)
        {
            return s == null ? CommandReply.Nil : CommandReply.Bulk(Encoding.UTF8.GetBytes(s));
        }

        private static CommandReply BulkSet(List<byte[]> values)
        {
            List<CommandReply> items = new List<CommandReply>();
            foreach (byte[] v in values) items.Add(CommandReply.Bulk(v));
            return CommandReply.SetOf(items);
        }

        private static CommandReply Query(SearchQueryRequestBase request, SearchQueryResult result, ReplyProtocolEnum protocol)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (result == null) throw new ArgumentNullException(nameof(result));
            CommandReply body = QueryBody(request, result, protocol, request.IsSearch);
            if (request.Cursor != null) return CommandReply.Arr(body, CommandReply.Int(result.CursorId ?? 0));
            return body;
        }

        private static CommandReply QueryBody(SearchQueryRequestBase request, SearchQueryResult result, ReplyProtocolEnum protocol, bool isSearch)
        {
            bool expand = request.Format == SearchReplyFormatEnum.Expand;
            if (protocol == ReplyProtocolEnum.Resp3)
            {
                List<CommandReply> rows = new List<CommandReply>();
                foreach (SearchResultRow row in result.Rows) rows.Add(RowMap(request, row, isSearch, expand));
                List<CommandReply> warnings = new List<CommandReply>();
                foreach (string w in result.Warnings) warnings.Add(CommandReply.Simple(w));
                return CommandReply.MapOf(new List<KeyValuePair<CommandReply, CommandReply>>
                {
                    Entry("attributes", CommandReply.EmptyArray),
                    Entry("format", CommandReply.Simple(expand ? "EXPAND" : "STRING")),
                    Entry("results", CommandReply.Arr(rows)),
                    Entry("total_results", CommandReply.Int(result.TotalResults)),
                    Entry("warning", CommandReply.Arr(warnings))
                });
            }
            List<CommandReply> items = new List<CommandReply>();
            items.Add(CommandReply.Int(result.TotalResults));
            foreach (SearchResultRow row in result.Rows)
            {
                if (isSearch) items.Add(CommandReply.Bulk(row.Key ?? Array.Empty<byte>()));
                if (request.WithScores) items.Add(Score(request, row));
                if (request.WithPayloads) items.Add(CommandReply.BulkOrNil(row.Payload));
                if (request.WithSortKeys) items.Add(SortKey(row.SortKey));
                if (!request.SendNoFields) items.Add(Fields(row, expand));
            }
            return CommandReply.Arr(items);
        }

        private static CommandReply RowMap(SearchQueryRequestBase request, SearchResultRow row, bool isSearch, bool expand)
        {
            List<KeyValuePair<CommandReply, CommandReply>> entries = new List<KeyValuePair<CommandReply, CommandReply>>();
            if (isSearch) entries.Add(Entry("id", CommandReply.Bulk(row.Key ?? Array.Empty<byte>())));
            if (request.WithScores) entries.Add(Entry("score", Score(request, row)));
            if (request.WithPayloads) entries.Add(Entry("payload", CommandReply.BulkOrNil(row.Payload)));
            if (request.WithSortKeys) entries.Add(Entry("sortkey", SortKey(row.SortKey)));
            if (!request.SendNoFields) entries.Add(Entry("extra_attributes", Fields(row, expand)));
            entries.Add(Entry("values", CommandReply.EmptyArray));
            return CommandReply.MapOf(entries);
        }

        private static CommandReply Score(SearchQueryRequestBase request, SearchResultRow row)
        {
            if (!request.ExplainScore) return CommandReply.Dbl(row.Score);
            return CommandReply.Arr(CommandReply.Dbl(row.Score), ToReply(row.ScoreExplanation, false));
        }

        private static CommandReply SortKey(SearchValue? key)
        {
            if (key == null) return CommandReply.Nil;
            if (key.Kind == SearchValueKindEnum.Number || key.Kind == SearchValueKindEnum.Double)
            {
                return CommandReply.Bulk(Encoding.ASCII.GetBytes(SearchNumberFormat.SortKeyNumber(key.Number)));
            }
            if (key.Kind == SearchValueKindEnum.Bulk || key.Kind == SearchValueKindEnum.Simple)
            {
                byte[] bytes = key.Bytes ?? Array.Empty<byte>();
                byte[] prefixed = new byte[bytes.Length + 1];
                prefixed[0] = (byte)'$';
                Buffer.BlockCopy(bytes, 0, prefixed, 1, bytes.Length);
                return CommandReply.Bulk(prefixed);
            }
            return CommandReply.Nil;
        }

        private static CommandReply Fields(SearchResultRow row, bool expand)
        {
            List<KeyValuePair<CommandReply, CommandReply>> entries = new List<KeyValuePair<CommandReply, CommandReply>>();
            foreach (SearchResultField f in row.Fields)
            {
                entries.Add(new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk(f.Name), ToReply(f.Value, expand)));
            }
            return CommandReply.MapOf(entries);
        }

        #endregion
    }
}
