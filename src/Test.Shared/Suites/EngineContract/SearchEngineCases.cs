namespace Test.Shared.Suites.EngineContract
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Models;
    using Touchstone.Core;

    /// <summary>
    /// T-ENG cases for <see cref="PepperX.Core.DataTypes.Search.ISearchEngine"/>, one per operation in interface order.
    /// They are engine-only: the reference Redis keeps search indexes in database 0 only (T-ENG uses database 15), so
    /// reply parity is checked by T-FTS against Redis in database 0. Replies are RESP3; variable parts are matched by
    /// pattern.
    /// </summary>
    internal static class SearchEngineCases
    {
        private const string Db0 = "Redis keeps search indexes in database 0 only; T-FTS checks parity there";
        private const string Ok = "+OK\r\n";
        private const string NoSug = "-ERR the FT\\.SUG\\* suggestion dictionaries are not supported.*";

        internal static void Add(List<EngineCase> cases)
        {
            EngineCase c;

            c = Case(cases, 1, "SearchCreateAsync", "FT.CREATE creates an index once over a prefix");
            c.EngineReply(Ok, "FT.CREATE", P(c, "ix"), "PREFIX", "1", P(c, "d:"), "SCHEMA", "t", "TEXT");
            c.EnginePattern("-.*already exists.*", "FT.CREATE", P(c, "ix"), "PREFIX", "1", P(c, "d:"), "SCHEMA", "t", "TEXT");

            c = Case(cases, 2, "SearchAlterAsync", "FT.ALTER adds an attribute; a missing index is an error");
            c.EngineReply(Ok, "FT.CREATE", P(c, "ix"), "PREFIX", "1", P(c, "d:"), "SCHEMA", "t", "TEXT");
            c.EngineReply(Ok, "FT.ALTER", P(c, "ix"), "SCHEMA", "ADD", "n", "NUMERIC");
            c.EnginePattern("-SEARCH_INDEX_NOT_FOUND .*", "FT.ALTER", P(c, "nosuch"), "SCHEMA", "ADD", "n", "NUMERIC");

            c = Case(cases, 3, "SearchDropIndexAsync", "FT.DROPINDEX drops once; DD deletes the documents");
            c.EngineReply(Ok, "FT.CREATE", P(c, "ix"), "PREFIX", "1", P(c, "d:"), "SCHEMA", "t", "TEXT");
            c.EngineReply(":1\r\n", "HSET", P(c, "d:1"), "t", "hello");
            c.EngineReply(Ok, "FT.DROPINDEX", P(c, "ix"), "DD");
            c.EngineReply(":0\r\n", "EXISTS", P(c, "d:1"));
            c.EnginePattern("-SEARCH_INDEX_NOT_FOUND .*", "FT.DROPINDEX", P(c, "ix"));

            c = Case(cases, 4, "SearchInfoAsync", "FT.INFO describes the index and its documents");
            c.EngineReply(Ok, "FT.CREATE", P(c, "ix"), "PREFIX", "1", P(c, "d:"), "SCHEMA", "t", "TEXT");
            c.EngineReply(":1\r\n", "HSET", P(c, "d:1"), "t", "hello");
            c.EnginePattern("%.*\\+index_name\r\n\\+" + R(P(c, "ix")) + "\r\n.*\\+num_docs\r\n:1\r\n.*", "FT.INFO", P(c, "ix"));

            c = Case(cases, 5, "SearchListAsync", "FT._LIST names the indexes");
            c.EngineReply(Ok, "FT.CREATE", P(c, "ix"), "SCHEMA", "t", "TEXT");
            c.EnginePattern(".*" + R(P(c, "ix")) + "\r\n.*", "FT._LIST");

            c = Case(cases, 6, "SearchQueryAsync", "FT.SEARCH finds an indexed document");
            c.EngineReply(Ok, "FT.CREATE", P(c, "ix"), "PREFIX", "1", P(c, "d:"), "SCHEMA", "t", "TEXT");
            c.EngineReply(":1\r\n", "HSET", P(c, "d:1"), "t", "hello world");
            c.EnginePattern("%.*\\+total_results\r\n:1\r\n.*", "FT.SEARCH", P(c, "ix"), "hello");
            c.EnginePattern("%.*\\+total_results\r\n:0\r\n.*", "FT.SEARCH", P(c, "ix"), "nothing");

            c = Case(cases, 7, "SearchAggregateAsync", "FT.AGGREGATE groups and counts");
            c.EngineReply(Ok, "FT.CREATE", P(c, "ix"), "PREFIX", "1", P(c, "d:"), "SCHEMA", "g", "TAG");
            c.EngineReply(":1\r\n", "HSET", P(c, "d:1"), "g", "a");
            c.EngineReply(":1\r\n", "HSET", P(c, "d:2"), "g", "a");
            c.EnginePattern("%.*\\$1\r\nc\r\n\\$1\r\n2\r\n.*", "FT.AGGREGATE", P(c, "ix"), "*", "GROUPBY", "1", "@g", "REDUCE", "COUNT", "0", "AS", "c");

            c = Case(cases, 8, "SearchHybridAsync", "FT.HYBRID fuses text and vector results");
            c.EngineReply(Ok, "FT.CREATE", P(c, "ix"), "PREFIX", "1", P(c, "d:"), "SCHEMA", "t", "TEXT", "v", "VECTOR", "FLAT", "6", "TYPE", "FLOAT32", "DIM", "1", "DISTANCE_METRIC", "L2");
            c.EngineReply(":2\r\n", "HSET", P(c, "d:1"), "t", "hello", "v", "\0\0\0@");
            c.EnginePattern("%.*total_results.*", "FT.HYBRID", P(c, "ix"), "SEARCH", "hello", "VSIM", "@v", "$q", "PARAMS", "2", "q", "\0\0\0@");

            c = Case(cases, 9, "SearchProfileAsync", "FT.PROFILE returns results and the profile");
            c.EngineReply(Ok, "FT.CREATE", P(c, "ix"), "SCHEMA", "t", "TEXT");
            c.EnginePattern("[%*].*", "FT.PROFILE", P(c, "ix"), "SEARCH", "QUERY", "hello");

            c = Case(cases, 10, "SearchCursorReadAsync", "FT.CURSOR READ pages a cursor; an unknown id is an error");
            c.EngineReply(Ok, "FT.CREATE", P(c, "ix"), "PREFIX", "1", P(c, "d:"), "SCHEMA", "t", "TEXT");
            c.EngineReply(":1\r\n", "HSET", P(c, "d:1"), "t", "a");
            c.EngineReply(":1\r\n", "HSET", P(c, "d:2"), "t", "b");
            c.EnginePattern("\\*2\r\n.*:[1-9][0-9]*\r\n", "FT.AGGREGATE", P(c, "ix"), "*", "WITHCURSOR", "COUNT", "1");
            c.EngineReply("-Cursor not found, id: 999\r\n", "FT.CURSOR", "READ", P(c, "ix"), "999");

            c = Case(cases, 11, "SearchCursorDeleteAsync", "FT.CURSOR DEL of an unknown cursor is an error");
            c.EngineReply(Ok, "FT.CREATE", P(c, "ix"), "SCHEMA", "t", "TEXT");
            c.EngineReply("-Cursor does not exist\r\n", "FT.CURSOR", "DEL", P(c, "ix"), "999");

            c = Case(cases, 12, "SearchCursorGcAsync", "FT.CURSOR GC collects idle cursors; it needs the index and an id");
            c.EngineReply(Ok, "FT.CREATE", P(c, "ix"), "SCHEMA", "t", "TEXT");
            c.EnginePattern(":[0-9-]+\r\n", "FT.CURSOR", "GC", P(c, "ix"), "0");
            c.EngineReply("-ERR wrong number of arguments for 'FT.CURSOR|GC' command\r\n", "FT.CURSOR", "GC", P(c, "ix"));

            c = Case(cases, 13, "SearchExplainAsync", "FT.EXPLAIN prints the query plan");
            c.EngineReply(Ok, "FT.CREATE", P(c, "ix"), "SCHEMA", "t", "TEXT");
            c.EnginePattern("\\$.*INTERSECT.*", "FT.EXPLAIN", P(c, "ix"), "hello world");

            c = Case(cases, 14, "SearchExplainCliAsync", "FT.EXPLAINCLI prints the plan as lines");
            c.EngineReply(Ok, "FT.CREATE", P(c, "ix"), "SCHEMA", "t", "TEXT");
            c.EnginePattern("\\*.*INTERSECT.*", "FT.EXPLAINCLI", P(c, "ix"), "hello world");

            c = Case(cases, 15, "SearchAliasAddAsync", "FT.ALIASADD adds an alias once");
            c.EngineReply(Ok, "FT.CREATE", P(c, "ix"), "SCHEMA", "t", "TEXT");
            c.EngineReply(Ok, "FT.ALIASADD", P(c, "a"), P(c, "ix"));
            c.EnginePattern("-.*", "FT.ALIASADD", P(c, "a"), P(c, "ix"));

            c = Case(cases, 16, "SearchAliasUpdateAsync", "FT.ALIASUPDATE moves or creates an alias");
            c.EngineReply(Ok, "FT.CREATE", P(c, "ix"), "SCHEMA", "t", "TEXT");
            c.EngineReply(Ok, "FT.ALIASUPDATE", P(c, "a"), P(c, "ix"));

            c = Case(cases, 17, "SearchAliasDeleteAsync", "FT.ALIASDEL removes an alias once");
            c.EngineReply(Ok, "FT.CREATE", P(c, "ix"), "SCHEMA", "t", "TEXT");
            c.EngineReply(Ok, "FT.ALIASADD", P(c, "a"), P(c, "ix"));
            c.EngineReply(Ok, "FT.ALIASDEL", P(c, "a"));
            c.EnginePattern("-.*", "FT.ALIASDEL", P(c, "a"));

            c = Case(cases, 18, "SearchAliasListAsync", "FT.ALIASLIST names an index's aliases");
            c.EngineReply(Ok, "FT.CREATE", P(c, "ix"), "SCHEMA", "t", "TEXT");
            c.EngineReply(Ok, "FT.ALIASADD", P(c, "a"), P(c, "ix"));
            c.EnginePattern(".*" + R(P(c, "a")) + ".*", "FT.ALIASLIST", P(c, "ix"));

            c = Case(cases, 19, "SearchTagValuesAsync", "FT.TAGVALS lists the distinct tag values");
            c.EngineReply(Ok, "FT.CREATE", P(c, "ix"), "PREFIX", "1", P(c, "d:"), "SCHEMA", "g", "TAG");
            c.EngineReply(":1\r\n", "HSET", P(c, "d:1"), "g", "x,y");
            c.EngineUnordered("~2\r\n$1\r\nx\r\n$1\r\ny\r\n", "FT.TAGVALS", P(c, "ix"), "g");

            c = Case(cases, 20, "SearchSpellCheckAsync", "FT.SPELLCHECK suggests index terms");
            c.EngineReply(Ok, "FT.CREATE", P(c, "ix"), "PREFIX", "1", P(c, "d:"), "SCHEMA", "t", "TEXT");
            c.EngineReply(":1\r\n", "HSET", P(c, "d:1"), "t", "hello");
            c.EnginePattern(".*hello.*", "FT.SPELLCHECK", P(c, "ix"), "helo");

            c = Case(cases, 21, "SearchDictionaryAddAsync", "FT.DICTADD counts the new terms");
            c.EngineReply(":2\r\n", "FT.DICTADD", P(c, "dict"), "a", "b");
            c.EngineReply(":0\r\n", "FT.DICTADD", P(c, "dict"), "a");

            c = Case(cases, 22, "SearchDictionaryDeleteAsync", "FT.DICTDEL counts the removed terms");
            c.EngineReply(":2\r\n", "FT.DICTADD", P(c, "dict"), "a", "b");
            c.EngineReply(":1\r\n", "FT.DICTDEL", P(c, "dict"), "a", "zz");

            c = Case(cases, 23, "SearchDictionaryDumpAsync", "FT.DICTDUMP lists the terms");
            c.EngineReply(":2\r\n", "FT.DICTADD", P(c, "dict"), "b", "a");
            c.EngineUnordered("~2\r\n$1\r\na\r\n$1\r\nb\r\n", "FT.DICTDUMP", P(c, "dict"));

            c = Case(cases, 24, "SearchSynonymUpdateAsync", "FT.SYNUPDATE makes terms match each other");
            c.EngineReply(Ok, "FT.CREATE", P(c, "ix"), "PREFIX", "1", P(c, "d:"), "SCHEMA", "t", "TEXT");
            c.EngineReply(Ok, "FT.SYNUPDATE", P(c, "ix"), "g1", "car", "auto");
            c.EngineReply(":1\r\n", "HSET", P(c, "d:1"), "t", "car");
            c.EnginePattern("%.*\\+total_results\r\n:1\r\n.*", "FT.SEARCH", P(c, "ix"), "auto");

            c = Case(cases, 25, "SearchSynonymDumpAsync", "FT.SYNDUMP maps terms to groups");
            c.EngineReply(Ok, "FT.CREATE", P(c, "ix"), "SCHEMA", "t", "TEXT");
            c.EngineReply(Ok, "FT.SYNUPDATE", P(c, "ix"), "g1", "car");
            c.EnginePattern(".*car.*g1.*", "FT.SYNDUMP", P(c, "ix"));

            c = Case(cases, 26, "SearchConfigGetAsync", "FT.CONFIG GET reads an option");
            c.EnginePattern(".*TIMEOUT.*", "FT.CONFIG", "GET", "TIMEOUT");

            c = Case(cases, 27, "SearchConfigSetAsync", "FT.CONFIG SET changes an option; unknown options are errors");
            c.EnginePattern("[+-].*", "FT.CONFIG", "SET", "NOSUCHOPTION", "1");

            c = Case(cases, 28, "SearchConfigHelpAsync", "FT.CONFIG HELP describes an option");
            c.EnginePattern(".*TIMEOUT.*", "FT.CONFIG", "HELP", "TIMEOUT");

            c = Case(cases, 29, "SearchSuggestionAddAsync", "FT.SUGADD is refused (recorded deviation)");
            c.EnginePattern(NoSug, "FT.SUGADD", P(c, "s"), "hello", "1");

            c = Case(cases, 30, "SearchSuggestionGetAsync", "FT.SUGGET is refused (recorded deviation)");
            c.EnginePattern(NoSug, "FT.SUGGET", P(c, "s"), "he");

            c = Case(cases, 31, "SearchSuggestionDeleteAsync", "FT.SUGDEL is refused (recorded deviation)");
            c.EnginePattern(NoSug, "FT.SUGDEL", P(c, "s"), "hello");

            c = Case(cases, 32, "SearchSuggestionLengthAsync", "FT.SUGLEN is refused (recorded deviation)");
            c.EnginePattern(NoSug, "FT.SUGLEN", P(c, "s"));

            c = Case(cases, 33, "SearchCatalogExportAsync", "the catalog holds each index's FT.CREATE and FT.ALTER arguments, aliases, synonym groups, and the dictionaries");
            c.TypedBody = CatalogExportAsync;
        }

        private static async Task CatalogExportAsync(IDataTypeEngine e, DataTypeContext c, CancellationToken t)
        {
            string p = "teng:fts33:";
            await EngineScript.ExpectAsync(e, c, Ok, t, "FT.CREATE", p + "ix", "PREFIX", "1", p + "d:", "SCHEMA", "t", "TEXT").ConfigureAwait(false);
            await EngineScript.ExpectAsync(e, c, Ok, t, "FT.ALTER", p + "ix", "SCHEMA", "ADD", "n", "NUMERIC").ConfigureAwait(false);
            await EngineScript.ExpectAsync(e, c, Ok, t, "FT.ALIASADD", p + "al", p + "ix").ConfigureAwait(false);
            await EngineScript.ExpectAsync(e, c, Ok, t, "FT.SYNUPDATE", p + "ix", "g1", "car", "auto").ConfigureAwait(false);
            await EngineScript.ExpectAsync(e, c, ":2\r\n", t, "FT.DICTADD", p + "dict", "b", "a").ConfigureAwait(false);

            SearchCatalogExport catalog = await e.SearchCatalogExportAsync(c, t).ConfigureAwait(false);
            SearchCatalogIndex? index = catalog.Indexes.Find(i => i.Name == p + "ix");
            Check.NotNull(index, "the index is exported");
            Check.Equal("FT.CREATE", Encoding.UTF8.GetString(Convert.FromBase64String(index!.CreateArguments[0])), "FT.CREATE arguments, the command first");
            Check.Equal(8, index.CreateArguments.Count, "every FT.CREATE argument");
            Check.Equal(1, index.AlterArguments.Count, "one FT.ALTER");
            Check.Equal("NUMERIC", Encoding.UTF8.GetString(Convert.FromBase64String(index.AlterArguments[0][index.AlterArguments[0].Count - 1])), "FT.ALTER arguments");
            Check.Equal(p + "al", String.Join(",", index.Aliases), "the alias");
            Check.Equal("car,auto", String.Join(",", index.SynonymGroups["g1"]), "the synonym group");
            Check.Equal("a,b", String.Join(",", catalog.Dictionaries[p + "dict"]), "the dictionary, sorted");
            await EngineScript.ExpectAsync(e, c, Ok, t, "FT.DROPINDEX", p + "ix").ConfigureAwait(false);
            await EngineScript.ExpectAsync(e, c, ":2\r\n", t, "FT.DICTDEL", p + "dict", "a", "b").ConfigureAwait(false);
            catalog = await e.SearchCatalogExportAsync(c, t).ConfigureAwait(false);
            Check.True(catalog.Indexes.Find(i => i.Name == p + "ix") == null && !catalog.Dictionaries.ContainsKey(p + "dict"), "a dropped index and an emptied dictionary are gone");
        }

        private static EngineCase Case(List<EngineCase> cases, int n, string method, string check)
        {
            EngineCase c = new EngineCase("T-ENG-FTS-" + n.ToString("00", System.Globalization.CultureInfo.InvariantCulture), method, check, Db0);
            cases.Add(c);
            return c;
        }

        private static string P(EngineCase c, string name)
        {
            return c.Prefix + name;
        }

        private static string R(string text)
        {
            return System.Text.RegularExpressions.Regex.Escape(text);
        }
    }
}
