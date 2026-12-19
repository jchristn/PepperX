namespace Test.Shared.Suites.Search
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.DataTypes.Rdb;
    using PepperX.Core.DataTypes.Search.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Memory;
    using PepperX.Core.Responses;
    using Touchstone.Core;

    /// <summary>
    /// T-FTS engine cases: the Query Engine driven through the command parser against the Memory engine and the
    /// Durable engine (two nodes over one PostgreSQL database), covering background indexing, the write path
    /// (every mutation, key and field expiry, rename, type change, flush, eviction), FT.ALTER and FT.DROPINDEX,
    /// cursors with expiry, two-node consistency, and concurrent writers and searchers.
    /// </summary>
    internal static class FtsEngineCases
    {
        #region Internal-Methods

        /// <summary>
        /// Add the cases.
        /// </summary>
        /// <param name="cases">Case list.</param>
        internal static void Add(List<TestCaseDescriptor> cases)
        {
            Both(cases, "T-FTS-E01", "Background indexing of existing keys: FT.INFO indexing and percent_indexed, then every key searchable", BackgroundAsync);
            Both(cases, "T-FTS-E02", "Hash write path: HSET, partial update, HINCRBYFLOAT, HDEL, DEL, UNLINK, RENAME in and out of the prefix, COPY, type change", HashWritesAsync);
            Both(cases, "T-FTS-E03", "Key expiry and hash field expiry remove the document or the field from the index", ExpiryAsync);
            Both(cases, "T-FTS-E04", "JSON write path: JSON.SET at the root and at a path, JSON.NUMINCRBY, JSON.ARRAPPEND, JSON.DEL", JsonWritesAsync);
            Both(cases, "T-FTS-E05", "FLUSHDB frees every index and alias of the database, as RediSearch does; a new index starts empty", FlushAsync);
            Both(cases, "T-FTS-E06", "FT.ALTER indexes existing documents; FT.DROPINDEX keeps the keys and DD deletes them", AlterDropAsync);
            Both(cases, "T-FTS-E07", "Cursors: WITHCURSOR COUNT pages, FT.CURSOR READ to the end, FT.CURSOR DEL, MAXIDLE expiry", CursorAsync);
            Both(cases, "T-FTS-E08", "Every Query Engine operation runs through its command (no operation is unimplemented)", EveryOperationAsync);
            Both(cases, "T-FTS-E09", "200 concurrent writers and searchers: a written document is found whole by both of its fields at once", ConcurrentAsync);
            Both(cases, "T-FTS-E13", "RESTORE into the prefix indexes the document; RESTORE REPLACE reindexes it; a type change by RESTORE removes it", RestoreAsync);
            Both(cases, "T-FTS-E14", "FT.INFO field flags in Redis 8.12.1's order: inline in RESP2, a flags array in each RESP3 attribute map", InfoFlagsAsync);
            Both(cases, "T-FTS-E15", "FT.AGGREGATE over 1,500 matches loads the GROUPBY, reducer, and LOAD fields of every document (Durable loads them in parallel chunks) and returns the stored values", AggregateLoadAsync);
            Both(cases, "T-FTS-E16", "FT.SEARCH LIMIT pages over tied scores (PF6): every page is its slice of the full order, ties in indexing order, counts in full; after updates and deletes too", LimitPagesAsync);
            Both(cases, "T-FTS-E17", "An index that keeps what did not change answers as one that reads every value again: random writes, expiry, and index changes", ReuseAsync);
            Both(cases, "T-FTS-E18", "A write to one field of a large indexed hash does not read the other fields again", SmallWriteAsync);
            cases.Add(MemoryOnly("T-FTS-E10-Memory", "Eviction removes evicted documents from the index (allkeys-lru)", EvictionAsync));
            cases.Add(DurableOnly("T-FTS-E11-Durable", "Two nodes: definitions, aliases, synonyms, and dictionaries made on one node apply on the other", TwoNodeCatalogAsync));
            cases.Add(DurableOnly("T-FTS-E12-Durable", "Two nodes: a write on one node is searchable on the other as soon as it commits; deletes and updates too", TwoNodeWritesAsync));
        }

        #endregion

        #region Cases

        private static async Task BackgroundAsync(FtsEnv env, CancellationToken token)
        {
            int count = env.Durable ? 1500 : 12000;
            await env.BulkAsync(count, i => new string[] { "HSET", "bg:" + I(i), "t", "word" + I(i % 10) + " common", "n", I(i) }, token).ConfigureAwait(false);
            await env.OkAsync(token, "FT.CREATE", "bgi", "PREFIX", "1", "bg:", "SCHEMA", "t", "TEXT", "n", "NUMERIC", "SORTABLE").ConfigureAwait(false);
            string info = String.Empty;
            bool done = await TestWait.UntilAsync(async () =>
            {
                info = await env.OkAsync(token, "FT.INFO", "bgi").ConfigureAwait(false);
                return FtsKit.Info(info, "indexing") == "0";
            }, token, TimeSpan.FromSeconds(60)).ConfigureAwait(false);
            Check.True(done, "background indexing finished: " + FtsKit.Info(info, "percent_indexed"));
            Check.Equal(I(count), FtsKit.Info(info, "num_docs"), "num_docs");
            Check.Equal("1", FtsKit.Info(info, "percent_indexed"), "percent_indexed");
            Check.Equal((long)count, FtsKit.Total(await env.OkAsync(token, "FT.SEARCH", "bgi", "common", "LIMIT", "0", "0").ConfigureAwait(false)), "every key searchable");
            Check.Equal((long)(count / 10), FtsKit.Total(await env.OkAsync(token, "FT.SEARCH", "bgi", "word3", "LIMIT", "0", "0").ConfigureAwait(false)), "one tenth");
            Check.Equal("bg:7", String.Join(",", FtsKit.Keys(await env.OkAsync(token, "FT.SEARCH", "bgi", "@n:[7 7]", "NOCONTENT").ConfigureAwait(false))), "numeric");
        }

        private static async Task AggregateLoadAsync(FtsEnv env, CancellationToken token)
        {
            const int count = 1500;
            await env.OkAsync(token, "FT.CREATE", "agl", "PREFIX", "1", "agl:", "SCHEMA", "t", "TEXT", "n", "NUMERIC", "g", "TAG").ConfigureAwait(false);
            await env.BulkAsync(count, i => new string[] { "HSET", "agl:" + I(i), "t", "common", "n", I(i), "g", "Tag" + I(i % 7), "pad", "unused" }, token).ConfigureAwait(false);

            // GROUPBY on a non-sortable tag with COUNT and SUM: the original (not lowercased) tag values, from
            // the documents.
            StringBuilder expected = new StringBuilder("*8\r\n:7\r\n");
            for (int k = 0; k < 7; k++)
            {
                int members = 0;
                int sum = 0;
                for (int i = k; i < count; i += 7)
                {
                    members++;
                    sum += i;
                }
                expected.Append("*6\r\n$1\r\ng\r\n$4\r\nTag" + I(k) + "\r\n$1\r\nc\r\n$" + I(members).Length + "\r\n" + I(members) + "\r\n$1\r\ns\r\n$" + I(sum).Length + "\r\n" + I(sum) + "\r\n");
            }
            string grouped = await env.OkAsync(token, "FT.AGGREGATE", "agl", "common", "GROUPBY", "1", "@g", "REDUCE", "COUNT", "0", "AS", "c", "REDUCE", "SUM", "1", "@n", "AS", "s", "SORTBY", "2", "@g", "ASC").ConfigureAwait(false);
            Check.Equal(expected.ToString(), grouped, "groups of 1,500 documents");

            // LOAD of one field for every match: each row has the document's value and nothing else.
            string loaded = await env.OkAsync(token, "FT.AGGREGATE", "agl", "common", "LOAD", "1", "@g", "LIMIT", "0", I(count)).ConfigureAwait(false);
            Check.True(loaded.StartsWith("*1501\r\n:1500\r\n", StringComparison.Ordinal), "1,500 rows");
            for (int k = 0; k < 7; k++)
            {
                int rows = 0;
                int at = 0;
                string row = "*2\r\n$1\r\ng\r\n$4\r\nTag" + I(k) + "\r\n";
                while ((at = loaded.IndexOf(row, at, StringComparison.Ordinal)) >= 0)
                {
                    rows++;
                    at += row.Length;
                }
                Check.Equal(k < 2 ? 215 : 214, rows, "rows loading Tag" + I(k));
            }
            Check.False(loaded.Contains("unused", StringComparison.Ordinal), "LOAD reads only the named field");
        }

        private static async Task LimitPagesAsync(FtsEnv env, CancellationToken token)
        {
            // Three tie groups for "alpha" under BM25STD: twice in three words (best), once in two words, once in
            // four words. Within a group the order is the indexing order (document id).
            const int count = 120;
            await env.OkAsync(token, "FT.CREATE", "lp", "PREFIX", "1", "lp:", "SCHEMA", "t", "TEXT").ConfigureAwait(false);
            for (int i = 0; i < count; i++) await env.OkAsync(token, "HSET", "lp:" + I(i), "t", LimitText(i % 3)).ConfigureAwait(false);
            List<string> expected = new List<string>();
            for (int g = 0; g < 3; g++) for (int i = g; i < count; i += 3) expected.Add("lp:" + I(i));
            await CheckPagesAsync(env, expected, "inserted", token).ConfigureAwait(false);

            // Re-indexing a document (same text) gives it a new id: last of its group. A delete removes it.
            await env.OkAsync(token, "HSET", "lp:3", "t", LimitText(0)).ConfigureAwait(false);
            expected.Remove("lp:3");
            expected.Insert(count / 3 - 1, "lp:3");
            await env.OkAsync(token, "DEL", "lp:1").ConfigureAwait(false);
            expected.Remove("lp:1");
            await env.OkAsync(token, "HSET", "lp:4", "t", LimitText(2)).ConfigureAwait(false);
            expected.Remove("lp:4");
            expected.Add("lp:4");
            await CheckPagesAsync(env, expected, "after an update, a delete, and a move between groups", token).ConfigureAwait(false);

            // Several terms take the general path: the same slices of the full order.
            string all = await env.OkAsync(token, "FT.SEARCH", "lp", "alpha beta", "NOCONTENT", "LIMIT", "0", "1000").ConfigureAwait(false);
            List<string> full = FtsKit.Keys(all);
            Check.Equal((long)full.Count, FtsKit.Total(all), "two terms: full count");
            for (int offset = 0; offset < full.Count + 10; offset += 7)
            {
                string page = await env.OkAsync(token, "FT.SEARCH", "lp", "alpha beta", "NOCONTENT", "LIMIT", I(offset), "7").ConfigureAwait(false);
                Check.Equal((long)full.Count, FtsKit.Total(page), "two terms: total at offset " + I(offset));
                Check.Equal(String.Join(",", Slice(full, offset, 7)), String.Join(",", FtsKit.Keys(page)), "two terms: page at offset " + I(offset));
            }
        }

        private static async Task CheckPagesAsync(FtsEnv env, List<string> expected, string label, CancellationToken token)
        {
            string all = await env.OkAsync(token, "FT.SEARCH", "lp", "alpha", "NOCONTENT", "LIMIT", "0", "1000").ConfigureAwait(false);
            Check.Equal((long)expected.Count, FtsKit.Total(all), label + ": total");
            Check.Equal(String.Join(",", expected), String.Join(",", FtsKit.Keys(all)), label + ": full order");
            string first = await env.OkAsync(token, "FT.SEARCH", "lp", "alpha", "NOCONTENT").ConfigureAwait(false);
            Check.Equal(String.Join(",", Slice(expected, 0, 10)), String.Join(",", FtsKit.Keys(first)), label + ": default LIMIT 0 10");
            Check.Equal((long)expected.Count, FtsKit.Total(first), label + ": default LIMIT total");
            Check.Equal((long)expected.Count, FtsKit.Total(await env.OkAsync(token, "FT.SEARCH", "lp", "alpha", "LIMIT", "0", "0").ConfigureAwait(false)), label + ": LIMIT 0 0 count");
            foreach (int size in new int[] { 1, 9, 40 })
            {
                for (int offset = 0; offset <= expected.Count + size; offset += size)
                {
                    string page = await env.OkAsync(token, "FT.SEARCH", "lp", "alpha", "NOCONTENT", "LIMIT", I(offset), I(size)).ConfigureAwait(false);
                    string at = label + ": LIMIT " + I(offset) + " " + I(size);
                    Check.Equal((long)expected.Count, FtsKit.Total(page), at + " total");
                    Check.Equal(String.Join(",", Slice(expected, offset, size)), String.Join(",", FtsKit.Keys(page)), at);
                }
            }
        }

        private static string LimitText(int group)
        {
            if (group == 0) return "alpha alpha beta";
            if (group == 1) return "alpha beta";
            return "alpha beta gamma delta";
        }

        private static List<string> Slice(List<string> list, int offset, int size)
        {
            List<string> slice = new List<string>();
            for (int i = offset; i < list.Count && slice.Count < size; i++) slice.Add(list[i]);
            return slice;
        }

        private static async Task HashWritesAsync(FtsEnv env, CancellationToken token)
        {
            await env.OkAsync(token, "FT.CREATE", "hw", "PREFIX", "1", "hw:", "SCHEMA", "t", "TEXT", "n", "NUMERIC", "g", "TAG").ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "hw:1", "t", "alpha", "n", "1", "g", "x").ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "hw:2", "t", "alpha beta", "n", "2").ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "other:1", "t", "alpha").ConfigureAwait(false);
            Check.Equal("hw:1,hw:2", await env.FindAsync("hw", "alpha", token).ConfigureAwait(false), "insert, prefix filter");
            await env.OkAsync(token, "HSET", "hw:1", "t", "gamma").ConfigureAwait(false);
            Check.Equal("hw:2", await env.FindAsync("hw", "alpha", token).ConfigureAwait(false), "update removes old terms");
            Check.Equal("hw:1", await env.FindAsync("hw", "@g:{x} gamma", token).ConfigureAwait(false), "partial update keeps other fields");
            await env.OkAsync(token, "HINCRBYFLOAT", "hw:2", "n", "10.5").ConfigureAwait(false);
            Check.Equal("hw:2", await env.FindAsync("hw", "@n:[12.5 12.5]", token).ConfigureAwait(false), "HINCRBYFLOAT");
            await env.OkAsync(token, "HDEL", "hw:1", "g").ConfigureAwait(false);
            Check.Equal("", await env.FindAsync("hw", "@g:{x}", token).ConfigureAwait(false), "HDEL removes the field");
            await env.OkAsync(token, "HSETNX", "hw:3", "t", "delta").ConfigureAwait(false);
            await env.OkAsync(token, "HMSET", "hw:4", "t", "delta", "n", "4").ConfigureAwait(false);
            Check.Equal("hw:3,hw:4", await env.FindAsync("hw", "delta", token).ConfigureAwait(false), "HSETNX and HMSET");
            await env.OkAsync(token, "RENAME", "hw:3", "hw:9").ConfigureAwait(false);
            Check.Equal("hw:4,hw:9", await env.FindAsync("hw", "delta", token).ConfigureAwait(false), "RENAME within the prefix");
            await env.OkAsync(token, "RENAME", "hw:9", "elsewhere:9").ConfigureAwait(false);
            Check.Equal("hw:4", await env.FindAsync("hw", "delta", token).ConfigureAwait(false), "RENAME out of the prefix");
            await env.OkAsync(token, "RENAME", "elsewhere:9", "hw:8").ConfigureAwait(false);
            Check.Equal("hw:4,hw:8", await env.FindAsync("hw", "delta", token).ConfigureAwait(false), "RENAME into the prefix");
            await env.OkAsync(token, "COPY", "hw:8", "hw:7").ConfigureAwait(false);
            Check.Equal("hw:4,hw:7,hw:8", await env.FindAsync("hw", "delta", token).ConfigureAwait(false), "COPY");
            await env.OkAsync(token, "DEL", "hw:8").ConfigureAwait(false);
            await env.OkAsync(token, "UNLINK", "hw:7").ConfigureAwait(false);
            Check.Equal("hw:4", await env.FindAsync("hw", "delta", token).ConfigureAwait(false), "DEL and UNLINK");
            await env.OkAsync(token, "DEL", "hw:4").ConfigureAwait(false);
            await env.OkAsync(token, "SET", "hw:4", "delta").ConfigureAwait(false);
            Check.Equal("", await env.FindAsync("hw", "delta", token).ConfigureAwait(false), "type change to a string");
            await env.OkAsync(token, "DEL", "hw:4").ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "hw:4", "t", "delta").ConfigureAwait(false);
            Check.Equal("hw:4", await env.FindAsync("hw", "delta", token).ConfigureAwait(false), "back to a hash");
            string info = await env.OkAsync(token, "FT.INFO", "hw").ConfigureAwait(false);
            Check.Equal("3", FtsKit.Info(info, "num_docs"), "num_docs after the churn");
        }

        private static async Task ExpiryAsync(FtsEnv env, CancellationToken token)
        {
            await env.OkAsync(token, "FT.CREATE", "ex", "PREFIX", "1", "ex:", "SCHEMA", "a", "TEXT", "b", "TEXT").ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "ex:1", "a", "keep", "b", "fieldgone").ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "ex:2", "a", "keyexpires").ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "ex:3", "a", "keep").ConfigureAwait(false);
            await env.OkAsync(token, "PEXPIRE", "ex:2", "300").ConfigureAwait(false);
            await env.OkAsync(token, "HPEXPIRE", "ex:1", "300", "FIELDS", "1", "b").ConfigureAwait(false);
            Check.Equal("ex:2", await env.FindAsync("ex", "keyexpires", token).ConfigureAwait(false), "before expiry");
            bool gone = await TestWait.UntilAsync(async () => await env.FindAsync("ex", "keyexpires", token).ConfigureAwait(false) == "", token, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
            Check.True(gone, "an expired key leaves the index");
            bool fieldGone = await TestWait.UntilAsync(async () => await env.FindAsync("ex", "fieldgone", token).ConfigureAwait(false) == "", token, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
            Check.True(fieldGone, "an expired field leaves the index");
            Check.Equal("ex:1,ex:3", await env.FindAsync("ex", "keep", token).ConfigureAwait(false), "the rest of the document stays");
            await env.OkAsync(token, "PERSIST", "ex:3").ConfigureAwait(false);
            await env.OkAsync(token, "EXPIRE", "ex:3", "1000").ConfigureAwait(false);
            Check.Equal("ex:1,ex:3", await env.FindAsync("ex", "keep", token).ConfigureAwait(false), "a future expiry keeps the document");
        }

        private static async Task JsonWritesAsync(FtsEnv env, CancellationToken token)
        {
            await env.OkAsync(token, "FT.CREATE", "js", "ON", "JSON", "PREFIX", "1", "js:", "SCHEMA", "$.name", "AS", "name", "TEXT", "$.n", "AS", "n", "NUMERIC", "$.tags[*]", "AS", "tags", "TAG").ConfigureAwait(false);
            await env.OkAsync(token, "JSON.SET", "js:1", "$", "{\"name\":\"red apple\",\"n\":1,\"tags\":[\"a\"]}").ConfigureAwait(false);
            await env.OkAsync(token, "JSON.SET", "js:2", "$", "{\"name\":\"green pear\",\"n\":2,\"tags\":[]}").ConfigureAwait(false);
            Check.Equal("js:1", await env.FindAsync("js", "apple", token).ConfigureAwait(false), "root set");
            await env.OkAsync(token, "JSON.SET", "js:1", "$.name", "\"yellow banana\"").ConfigureAwait(false);
            Check.Equal("", await env.FindAsync("js", "apple", token).ConfigureAwait(false), "path set removes old terms");
            Check.Equal("js:1", await env.FindAsync("js", "banana", token).ConfigureAwait(false), "path set adds new terms");
            await env.OkAsync(token, "JSON.NUMINCRBY", "js:2", "$.n", "5").ConfigureAwait(false);
            Check.Equal("js:2", await env.FindAsync("js", "@n:[7 7]", token).ConfigureAwait(false), "NUMINCRBY");
            await env.OkAsync(token, "JSON.ARRAPPEND", "js:2", "$.tags", "\"b\"").ConfigureAwait(false);
            Check.Equal("js:2", await env.FindAsync("js", "@tags:{b}", token).ConfigureAwait(false), "ARRAPPEND");
            await env.OkAsync(token, "JSON.DEL", "js:1", "$.name").ConfigureAwait(false);
            Check.Equal("", await env.FindAsync("js", "banana", token).ConfigureAwait(false), "JSON.DEL at a path");
            Check.Equal("js:1", await env.FindAsync("js", "@tags:{a}", token).ConfigureAwait(false), "the rest stays");
            await env.OkAsync(token, "JSON.DEL", "js:1").ConfigureAwait(false);
            Check.Equal("", await env.FindAsync("js", "@tags:{a}", token).ConfigureAwait(false), "JSON.DEL of the key");
        }

        private static async Task InfoFlagsAsync(FtsEnv env, CancellationToken token)
        {
            // Expected layouts captured from Redis 8.12.1 (FT.INFO on the same schema, RESP2 and RESP3).
            await env.OkAsync(token, "FT.CREATE", "flg", "ON", "HASH", "PREFIX", "1", "flg:", "SCHEMA",
                "t", "TEXT", "WEIGHT", "2", "NOSTEM", "SORTABLE",
                "u", "TEXT", "NOINDEX", "SORTABLE", "UNF",
                "g", "TAG", "CASESENSITIVE", "SEPARATOR", ";", "WITHSUFFIXTRIE",
                "n", "NUMERIC", "INDEXMISSING",
                "s", "NUMERIC", "SORTABLE",
                "e", "TEXT", "PHONETIC", "dm:en", "INDEXEMPTY",
                "v", "VECTOR", "FLAT", "6", "TYPE", "FLOAT32", "DIM", "2", "DISTANCE_METRIC", "L2").ConfigureAwait(false);

            string resp2 = Words(await env.OkAsync(token, "FT.INFO", "flg").ConfigureAwait(false));
            string[] expected2 = new string[]
            {
                "identifier t attribute t type TEXT WEIGHT 2 SORTABLE NOSTEM identifier",
                "identifier u attribute u type TEXT WEIGHT 1 SORTABLE UNF NOINDEX identifier",
                "identifier g attribute g type TAG SEPARATOR ; CASESENSITIVE WITHSUFFIXTRIE identifier",
                "identifier n attribute n type NUMERIC INDEXMISSING identifier",
                "identifier s attribute s type NUMERIC SORTABLE UNF identifier",
                "identifier e attribute e type TEXT WEIGHT 1 INDEXEMPTY identifier",
                "identifier v attribute v type VECTOR algorithm FLAT data_type FLOAT32 dim 2 distance_metric L2 num_docs"
            };
            foreach (string row in expected2) Check.True(resp2.Contains(row, StringComparison.Ordinal), "RESP2 attribute row: " + row + " in " + resp2);

            DataTypeContext context = env.Context();
            context.ReplyProtocol = ReplyProtocolEnum.Resp3;
            string wire3 = await FtsKit.RunAsync(env.Engine, context, token, "FT.INFO", "flg").ConfigureAwait(false);
            string resp3 = Words(wire3);
            string[] expected3 = new string[]
            {
                "identifier t attribute t type TEXT WEIGHT 2 flags SORTABLE NOSTEM identifier",
                "identifier u attribute u type TEXT WEIGHT 1 flags SORTABLE UNF NOINDEX identifier",
                "identifier g attribute g type TAG SEPARATOR ; flags CASESENSITIVE WITHSUFFIXTRIE identifier",
                "identifier n attribute n type NUMERIC flags INDEXMISSING identifier",
                "identifier s attribute s type NUMERIC flags SORTABLE UNF identifier",
                "identifier e attribute e type TEXT WEIGHT 1 flags INDEXEMPTY identifier",
                "identifier v attribute v type VECTOR algorithm FLAT data_type FLOAT32 dim 2 distance_metric L2 flags num_docs"
            };
            foreach (string row in expected3) Check.True(resp3.Contains(row, StringComparison.Ordinal), "RESP3 attribute row: " + row + " in " + resp3);
            Check.True(wire3.Contains("%5\r\n+identifier\r\n+t\r\n", StringComparison.Ordinal), "a RESP3 attribute is a map");
            Check.True(wire3.Contains("+flags\r\n*0\r\n", StringComparison.Ordinal), "a field without flags has an empty flags array");
            await env.OkAsync(token, "FT.DROPINDEX", "flg").ConfigureAwait(false);
        }

        private static string Words(string wire)
        {
            // The payloads of a reply's simple, bulk, integer, and double elements, space separated; headers dropped.
            List<string> words = new List<string>();
            string[] lines = wire.Split("\r\n");
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.Length == 0) continue;
                char kind = line[0];
                if (kind == '+' || kind == ':' || kind == ',') words.Add(line.Substring(1));
                else if (kind == '$' && line != "$-1" && i + 1 < lines.Length) words.Add(lines[++i]);
            }
            return String.Join(" ", words);
        }

        private static async Task RestoreAsync(FtsEnv env, CancellationToken token)
        {
            await env.OkAsync(token, "FT.CREATE", "rs", "PREFIX", "1", "rs:", "SCHEMA", "t", "TEXT", "n", "NUMERIC").ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "src:1", "t", "alpha", "n", "1").ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "src:2", "t", "beta", "n", "2").ConfigureAwait(false);
            await env.OkAsync(token, "SADD", "src:3", "alpha").ConfigureAwait(false);
            byte[] first = (await env.Engine.DumpAsync(env.Context(), new KeyRequest { Key = "src:1" }, token).ConfigureAwait(false)).Payload!;
            byte[] second = (await env.Engine.DumpAsync(env.Context(), new KeyRequest { Key = "src:2" }, token).ConfigureAwait(false)).Payload!;
            byte[] set = (await env.Engine.DumpAsync(env.Context(), new KeyRequest { Key = "src:3" }, token).ConfigureAwait(false)).Payload!;
            await env.Engine.RestoreAsync(env.Context(), new RestoreRequest { Key = "rs:1", Payload = first }, token).ConfigureAwait(false);
            Check.Equal("rs:1", await env.FindAsync("rs", "alpha", token).ConfigureAwait(false), "RESTORE indexes the document");
            await env.Engine.RestoreAsync(env.Context(), new RestoreRequest { Key = "rs:1", Payload = second, Replace = true }, token).ConfigureAwait(false);
            Check.Equal("", await env.FindAsync("rs", "alpha", token).ConfigureAwait(false), "RESTORE REPLACE drops the old terms");
            Check.Equal("rs:1", await env.FindAsync("rs", "@n:[2 2]", token).ConfigureAwait(false), "RESTORE REPLACE indexes the new value");
            await env.Engine.RestoreAsync(env.Context(), new RestoreRequest { Key = "rs:1", Payload = set, Replace = true }, token).ConfigureAwait(false);
            Check.Equal("", await env.FindAsync("rs", "beta", token).ConfigureAwait(false), "a type change by RESTORE removes the document");
        }

        private static async Task SmallWriteAsync(FtsEnv env, CancellationToken token)
        {
            const int writes = 40;
            foreach (bool text in new bool[] { true, false })
            {
                string key = text ? "sw:text" : "sw:many";
                await env.OkAsync(token, "FT.CREATE", key, "PREFIX", "1", key, "SCHEMA", "t", "TEXT", "n", "NUMERIC").ConfigureAwait(false);
                List<string> args = new List<string> { "HSET", key };
                StringBuilder words = new StringBuilder();
                for (int i = 0; i < (text ? 100000 : 0); i++) words.Append('w').Append(I(i)).Append(' ');
                args.Add("t");
                args.Add(text ? words.ToString() : "one");
                for (int i = 0; i < (text ? 0 : 20000); i++)
                {
                    args.Add("field" + I(i));
                    args.Add("value" + I(i));
                }
                await env.OkAsync(token, args.ToArray()).ConfigureAwait(false);
                await env.OkAsync(token, "HSET", key, "n", "0").ConfigureAwait(false);
                await env.FindAsync(key, "@n:[0 0]", token).ConfigureAwait(false);

                long before = GC.GetTotalAllocatedBytes(true);
                for (int i = 1; i <= writes; i++)
                {
                    await env.OkAsync(token, "HINCRBY", key, "n", "1").ConfigureAwait(false);
                    if (env.Durable) await env.FindAsync(key, "@n:[" + I(i) + " " + I(i) + "]", token).ConfigureAwait(false);
                }
                long each = (GC.GetTotalAllocatedBytes(true) - before) / writes;
                Check.Equal(key, await env.FindAsync(key, "@n:[" + I(writes) + " " + I(writes) + "]", token).ConfigureAwait(false), key + " is found by the new value");
                Check.Equal(key, await env.FindAsync(key, text ? "w99999" : "one", token).ConfigureAwait(false), key + " is found by its text");

                // Durable reads the rows of a changed key again, once per search.
                long most = env.Durable ? 12000000 : 100000;
                Check.True(each < most, key + ": " + I((int)each) + " bytes allocated per write, at most " + I((int)most));
            }
        }

        private static async Task<SearchIndexHandle> ReadEverythingAsync(FtsEnv env, string index, CancellationToken token)
        {
            SearchContainerState state = env.Durable
                ? await ((PostgresqlDataTypeEngine)env.Engine).SearchOps.CatalogAsync(env.Context(), token).ConfigureAwait(false)
                : ((MemoryDataTypeEngine)env.Engine).Store.GetContainer(env.ContainerId)!.SearchState;
            SearchIndexHandle handle = state.Resolve(index) ?? throw new InvalidOperationException("no index " + index);
            handle.ReadsEverything = true;
            return handle;
        }

        private static async Task ReuseAsync(FtsEnv env, CancellationToken token)
        {
            string[] schema = new string[]
            {
                "SCHEMA", "t", "TEXT", "b", "TEXT", "WEIGHT", "2", "n", "NUMERIC", "SORTABLE", "g", "TAG", "INDEXMISSING", "p", "GEO",
                "v", "VECTOR", "FLAT", "6", "TYPE", "FLOAT32", "DIM", "1", "DISTANCE_METRIC", "L2", "x", "TEXT", "SORTABLE", "NOINDEX"
            };
            string[][] heads = new string[][]
            {
                new string[] { "PREFIX", "1", "ru:" },
                new string[] { "PREFIX", "1", "ru:", "FILTER", "@n < 80 || exists(@other)", "LANGUAGE_FIELD", "lang", "SCORE_FIELD", "score", "PAYLOAD_FIELD", "load" }
            };
            string[] texts = new string[] { "running fox", "quick brown fox jumps", "the lazy dogs", "fast running dogs run", "hello world hello", "" };
            string[] geo = new string[] { "13.36,38.11", "15.08,37.50", "-70.1,40.2", "not a place" };
            string[][] queries = new string[][]
            {
                new string[] { "*" }, new string[] { "fox" }, new string[] { "run" }, new string[] { "hello|dogs" }, new string[] { "@b:fox" },
                new string[] { "\"quick brown\"" }, new string[] { "@n:[10 60]" }, new string[] { "@g:{red}" }, new string[] { "ismissing(@g)", "DIALECT", "2" },
                new string[] { "@p:[13 38 300 km]" }, new string[] { "speedy" }, new string[] { "*", "SORTBY", "n", "DESC" }, new string[] { "*", "SORTBY", "x" },
                new string[] { "*=>[KNN 5 @v $q]", "PARAMS", "2", "q", "aaaa", "DIALECT", "2" }, new string[] { "@later:fox" }
            };
            Random random = new Random(20816);
            int steps = env.Durable ? 160 : 1500;

            async Task CreateAsync(int kind)
            {
                foreach (string name in new string[] { "keep" + I(kind), "full" + I(kind) })
                {
                    List<string> args = new List<string> { "FT.CREATE", name };
                    args.AddRange(heads[kind]);
                    args.AddRange(schema);
                    await env.OkAsync(token, args.ToArray()).ConfigureAwait(false);
                }
                await ReadEverythingAsync(env, "full" + I(kind), token).ConfigureAwait(false);
            }

            string Value(string field)
            {
                switch (field)
                {
                    case "n": return random.Next(40) == 0 ? "no number" : I(random.Next(100));
                    case "g": return new string[] { "red", "red,blue", "Green , red", "blue" }[random.Next(4)];
                    case "p": return random.Next(15) == 0 ? geo[3] : geo[random.Next(3)];
                    case "v": return random.Next(25) == 0 ? "bad" : new string[] { "aaaa", "aaab", "zzzz" }[random.Next(3)];
                    case "lang": return random.Next(20) == 0 ? "klingon" : new string[] { "english", "german", "french" }[random.Next(3)];
                    case "score": return random.Next(20) == 0 ? "7" : new string[] { "0.5", "1", "0.25" }[random.Next(3)];
                    default: return texts[random.Next(texts.Length)];
                }
            }

            await CreateAsync(0).ConfigureAwait(false);
            await CreateAsync(1).ConfigureAwait(false);
            string[] fields = new string[] { "t", "b", "n", "g", "p", "v", "x", "lang", "score", "load", "other", "later", "far1", "far2" };
            for (int i = 0; i < steps; i++)
            {
                string key = "ru:" + I(random.Next(8));
                string second = (random.Next(5) == 0 ? "out:" : "ru:") + I(random.Next(8));
                string field = fields[random.Next(fields.Length)];
                string did;
                bool expires = i >= steps / 2;
                int what = random.Next(100);
                if (what < 40) did = await env.RunAsync(token, "HSET", key, field, Value(field)).ConfigureAwait(false);
                else if (what < 48)
                {
                    List<string> args = new List<string> { "HSET", key };
                    foreach (string f in fields)
                    {
                        if (random.Next(2) == 0) continue;
                        args.Add(f);
                        args.Add(Value(f));
                    }
                    did = await env.RunAsync(token, args.ToArray()).ConfigureAwait(false);
                }
                else if (what < 58) did = await env.RunAsync(token, "HDEL", key, field).ConfigureAwait(false);
                else if (what < 66) did = await env.RunAsync(token, "HINCRBY", key, "n", I(random.Next(9) - 4)).ConfigureAwait(false);
                else if (what < 72) did = await env.RunAsync(token, "HINCRBYFLOAT", key, "n", "0.5").ConfigureAwait(false);
                else if (what < 76)
                {
                    did = await env.RunAsync(token, "HPEXPIRE", key, expires ? "20" : "3600000", "FIELDS", "1", field).ConfigureAwait(false);
                    if (expires) await Task.Delay(45, token).ConfigureAwait(false);
                }
                else if (what < 81) did = await env.RunAsync(token, "RENAME", key, second).ConfigureAwait(false);
                else if (what < 86) did = await env.RunAsync(token, "COPY", second, key, "REPLACE").ConfigureAwait(false);
                else if (what < 90)
                {
                    byte[]? dump = (await env.Engine.DumpAsync(env.Context(), new KeyRequest { Key = key }, token).ConfigureAwait(false)).Payload;
                    if (dump != null) await env.Engine.RestoreAsync(env.Context(), new RestoreRequest { Key = second, Payload = dump, Replace = true }, token).ConfigureAwait(false);
                    did = "restored";
                }
                else if (what < 94) did = await env.RunAsync(token, "DEL", key).ConfigureAwait(false);
                else if (what < 96)
                {
                    string group = "g" + I(random.Next(2));
                    string term = new string[] { "fast", "quick", "fox", "dogs" }[random.Next(4)];
                    bool skip = random.Next(2) == 0;
                    foreach (string name in new string[] { "keep0", "full0", "keep1", "full1" })
                    {
                        if (skip) await env.OkAsync(token, "FT.SYNUPDATE", name, group, "SKIPINITIALSCAN", "speedy", term).ConfigureAwait(false);
                        else await env.OkAsync(token, "FT.SYNUPDATE", name, group, "speedy", term).ConfigureAwait(false);
                    }
                    did = "synonyms";
                }
                else if (what < 98)
                {
                    foreach (string name in new string[] { "keep0", "full0", "keep1", "full1" }) await env.RunAsync(token, "FT.ALTER", name, "SCHEMA", "ADD", "later", "TEXT").ConfigureAwait(false);
                    did = "altered";
                }
                else
                {
                    int kind = random.Next(2);
                    await env.OkAsync(token, "FT.DROPINDEX", "keep" + I(kind)).ConfigureAwait(false);
                    await env.OkAsync(token, "FT.DROPINDEX", "full" + I(kind)).ConfigureAwait(false);
                    await CreateAsync(kind).ConfigureAwait(false);
                    did = "created again";
                }
                if (env.Durable && i % 2 == 1) continue;

                string step = "step " + I(i) + " (" + I(what) + ", " + key + ", " + field + ", " + did.Trim() + ")";
                for (int kind = 0; kind < 2; kind++)
                {
                    SearchIndexHandle full = await ReadEverythingAsync(env, "full" + I(kind), token).ConfigureAwait(false);
                    foreach (string[] query in env.Durable ? new string[][] { queries[0], queries[random.Next(queries.Length)] } : queries)
                    {
                        List<string> args = new List<string> { "FT.SEARCH", "keep" + I(kind), query[0], "WITHSCORES", "WITHPAYLOADS", "LIMIT", "0", "50" };
                        args.AddRange(query[1..]);
                        string keep = await env.RunAsync(token, args.ToArray()).ConfigureAwait(false);
                        args[1] = "full" + I(kind);
                        Check.Equal((await env.RunAsync(token, args.ToArray()).ConfigureAwait(false)).Replace("full", "keep", StringComparison.Ordinal), keep, step + ", index " + I(kind) + ", " + query[0]);
                    }
                    string tags = await env.RunAsync(token, "FT.TAGVALS", "keep" + I(kind), "g").ConfigureAwait(false);
                    Check.Equal(await env.RunAsync(token, "FT.TAGVALS", "full" + I(kind), "g").ConfigureAwait(false), tags, step + ", tags");
                    string one = await env.OkAsync(token, "FT.INFO", "keep" + I(kind)).ConfigureAwait(false);
                    string two = await env.OkAsync(token, "FT.INFO", "full" + I(kind)).ConfigureAwait(false);
                    foreach (string item in new string[] { "num_docs", "max_doc_id", "num_terms", "num_records", "inverted_sz_mb", "hash_indexing_failures" })
                    {
                        // The index that is searched first after a field has expired takes the document in twice.
                        if (item == "max_doc_id" && expires) continue;
                        Check.Equal(FtsKit.Info(two, item), FtsKit.Info(one, item), step + ", index " + I(kind) + ", " + item);
                    }
                }
            }
        }

        private static async Task FlushAsync(FtsEnv env, CancellationToken token)
        {
            await env.OkAsync(token, "FT.CREATE", "fl", "PREFIX", "1", "fl:", "SCHEMA", "t", "TEXT").ConfigureAwait(false);
            await env.OkAsync(token, "FT.ALIASADD", "fla", "fl").ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "fl:1", "t", "hello").ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "fl:2", "t", "hello").ConfigureAwait(false);
            Check.Equal("fl:1,fl:2", await env.FindAsync("fl", "hello", token).ConfigureAwait(false), "before");
            await env.OkAsync(token, "FLUSHDB").ConfigureAwait(false);
            Check.Equal("*0\r\n", await env.RunAsync(token, "FT._LIST").ConfigureAwait(false), "RediSearch frees every index on a flush");
            Check.Equal("-SEARCH_INDEX_NOT_FOUND Index not found: fla\r\n", await env.RunAsync(token, "FT.INFO", "fla").ConfigureAwait(false), "and the aliases");
            await env.OkAsync(token, "HSET", "fl:3", "t", "hello").ConfigureAwait(false);
            await env.OkAsync(token, "FT.CREATE", "fl", "PREFIX", "1", "fl:", "SCHEMA", "t", "TEXT").ConfigureAwait(false);
            bool loaded = await TestWait.UntilAsync(async () => await env.FindAsync("fl", "hello", token).ConfigureAwait(false) == "fl:3", token, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            Check.True(loaded, "a new index over the flushed database holds only the new key");
        }

        private static async Task AlterDropAsync(FtsEnv env, CancellationToken token)
        {
            await env.OkAsync(token, "FT.CREATE", "al", "PREFIX", "1", "al:", "SCHEMA", "t", "TEXT").ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "al:1", "t", "one", "n", "3").ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "al:2", "t", "two", "n", "9").ConfigureAwait(false);
            await env.OkAsync(token, "FT.ALTER", "al", "SCHEMA", "ADD", "n", "NUMERIC").ConfigureAwait(false);
            bool indexed = await TestWait.UntilAsync(async () => await env.FindAsync("al", "@n:[1 5]", token).ConfigureAwait(false) == "al:1", token, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            Check.True(indexed, "FT.ALTER indexes the new attribute of existing documents");
            await env.OkAsync(token, "FT.DROPINDEX", "al").ConfigureAwait(false);
            Check.Equal(":2\r\n", await env.RunAsync(token, "EXISTS", "al:1", "al:2").ConfigureAwait(false), "keys kept without DD");
            await env.OkAsync(token, "FT.CREATE", "al", "PREFIX", "1", "al:", "SCHEMA", "t", "TEXT").ConfigureAwait(false);
            bool loaded = await TestWait.UntilAsync(async () => FtsKit.Info(await env.OkAsync(token, "FT.INFO", "al").ConfigureAwait(false), "indexing") == "0", token, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            Check.True(loaded, "re-created index loaded");
            await env.OkAsync(token, "FT.DROPINDEX", "al", "DD").ConfigureAwait(false);
            Check.Equal(":0\r\n", await env.RunAsync(token, "EXISTS", "al:1", "al:2").ConfigureAwait(false), "DD deletes the documents");
            Check.True((await env.RunAsync(token, "FT.INFO", "al").ConfigureAwait(false)).StartsWith("-", StringComparison.Ordinal), "the index is gone");
        }

        private static async Task CursorAsync(FtsEnv env, CancellationToken token)
        {
            await env.OkAsync(token, "FT.CREATE", "cu", "PREFIX", "1", "cu:", "SCHEMA", "n", "NUMERIC", "SORTABLE").ConfigureAwait(false);
            for (int i = 0; i < 7; i++) await env.OkAsync(token, "HSET", "cu:" + I(i), "n", I(i)).ConfigureAwait(false);
            string first = await env.OkAsync(token, "FT.AGGREGATE", "cu", "*", "LOAD", "1", "@n", "SORTBY", "2", "@n", "ASC", "WITHCURSOR", "COUNT", "3").ConfigureAwait(false);
            long cursor = FtsKit.CursorId(first);
            Check.True(cursor != 0, "a cursor is open after the first page");
            int rows = FtsKit.CountOccurrences(first, "$1\r\nn\r\n");
            int pages = 1;
            while (cursor != 0)
            {
                string page = await env.OkAsync(token, "FT.CURSOR", "READ", "cu", cursor.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                rows += FtsKit.CountOccurrences(page, "$1\r\nn\r\n");
                cursor = FtsKit.CursorId(page);
                pages++;
            }
            Check.Equal(7, rows, "every row exactly once");
            Check.Equal(3, pages, "3 + 3 + 1");
            string open = await env.OkAsync(token, "FT.AGGREGATE", "cu", "*", "LOAD", "1", "@n", "WITHCURSOR", "COUNT", "2").ConfigureAwait(false);
            string id = FtsKit.CursorId(open).ToString(CultureInfo.InvariantCulture);
            Check.Equal("+OK\r\n", await env.RunAsync(token, "FT.CURSOR", "DEL", "cu", id).ConfigureAwait(false), "FT.CURSOR DEL");
            Check.Equal("-Cursor does not exist\r\n", await env.RunAsync(token, "FT.CURSOR", "DEL", "cu", id).ConfigureAwait(false), "deleted twice");
            Check.Equal("-Cursor not found, id: " + id + "\r\n", await env.RunAsync(token, "FT.CURSOR", "READ", "cu", id).ConfigureAwait(false), "read after DEL");
            string idle = await env.OkAsync(token, "FT.AGGREGATE", "cu", "*", "LOAD", "1", "@n", "WITHCURSOR", "COUNT", "2", "MAXIDLE", "200").ConfigureAwait(false);
            string idleId = FtsKit.CursorId(idle).ToString(CultureInfo.InvariantCulture);
            bool expired = await TestWait.UntilAsync(async () => (await env.RunAsync(token, "FT.CURSOR", "READ", "cu", idleId).ConfigureAwait(false)).StartsWith("-Cursor not found", StringComparison.Ordinal), token, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            Check.True(expired, "an idle cursor expires after MAXIDLE");
        }

        internal static async Task EveryOperationAsync(FtsEnv env, CancellationToken token)
        {
            await env.OkAsync(token, "HSET", "op:1", "t", "hello world", "g", "a,b", "n", "1").ConfigureAwait(false);
            string[][] commands = new string[][]
            {
                new string[] { "FT.CREATE", "op", "PREFIX", "1", "op:", "SCHEMA", "t", "TEXT", "g", "TAG", "n", "NUMERIC" },
                new string[] { "FT.ALTER", "op", "SCHEMA", "ADD", "u", "TEXT" },
                new string[] { "FT.INFO", "op" },
                new string[] { "FT._LIST" },
                new string[] { "FT.ALIASADD", "opa", "op" },
                new string[] { "FT.ALIASUPDATE", "opa", "op" },
                new string[] { "FT.SEARCH", "opa", "hello" },
                new string[] { "FT.ALIASDEL", "opa" },
                new string[] { "FT.TAGVALS", "op", "g" },
                new string[] { "FT.DICTADD", "opd", "hullo" },
                new string[] { "FT.DICTDUMP", "opd" },
                new string[] { "FT.DICTDEL", "opd", "hullo" },
                new string[] { "FT.SYNUPDATE", "op", "s1", "hello", "hi" },
                new string[] { "FT.SYNDUMP", "op" },
                new string[] { "FT.CONFIG", "GET", "TIMEOUT" },
                new string[] { "FT.CONFIG", "SET", "TIMEOUT", "500" },
                new string[] { "FT.CONFIG", "HELP", "TIMEOUT" },
                new string[] { "FT.SEARCH", "op", "hello", "WITHSCORES", "EXPLAINSCORE" },
                new string[] { "FT.AGGREGATE", "op", "*", "LOAD", "1", "@t" },
                new string[] { "FT.AGGREGATE", "op", "*", "LOAD", "1", "@t", "WITHCURSOR", "COUNT", "1" },
                new string[] { "FT.EXPLAIN", "op", "hello world" },
                new string[] { "FT.EXPLAINCLI", "op", "hello world" },
                new string[] { "FT.PROFILE", "op", "SEARCH", "QUERY", "hello" },
                new string[] { "FT.PROFILE", "op", "AGGREGATE", "QUERY", "*" },
                new string[] { "FT.SPELLCHECK", "op", "helo" },
                new string[] { "FT.HYBRID", "op", "SEARCH", "hello", "VSIM", "@v", "$q", "PARAMS", "2", "q", "xxxx" },
                new string[] { "FT.DROPINDEX", "op" }
            };
            foreach (string[] c in commands)
            {
                string wire = await env.RunAsync(token, c).ConfigureAwait(false);
                Check.False(wire.Contains("not implement", StringComparison.OrdinalIgnoreCase), String.Join(" ", c) + " is implemented: " + wire.TrimEnd());
                if (c[0] != "FT.HYBRID") Check.False(wire.StartsWith("-", StringComparison.Ordinal), String.Join(" ", c) + ": " + wire.TrimEnd());
            }
            await env.OkAsync(token, "FT.CONFIG", "SET", "TIMEOUT", "500").ConfigureAwait(false);
            await env.OkAsync(token, "FT.CREATE", "op2", "PREFIX", "1", "op:", "SCHEMA", "t", "TEXT").ConfigureAwait(false);
            string cursorWire = await env.OkAsync(token, "FT.AGGREGATE", "op2", "*", "WITHCURSOR", "COUNT", "1").ConfigureAwait(false);
            Check.Equal(0L, FtsKit.CursorId(cursorWire), "one row fits the first page");
            foreach (string sug in new string[] { "FT.SUGADD", "FT.SUGGET", "FT.SUGDEL", "FT.SUGLEN" })
            {
                string[] args = sug == "FT.SUGADD" ? new string[] { sug, "sg", "hello", "1" } : sug == "FT.SUGLEN" ? new string[] { sug, "sg" } : new string[] { sug, "sg", "hello" };
                string wire = await env.RunAsync(token, args).ConfigureAwait(false);
                Check.True(wire.StartsWith("-ERR the FT.SUG* suggestion dictionaries are not supported", StringComparison.Ordinal), sug + " is refused (recorded deviation): " + wire.TrimEnd());
            }
        }

        private static async Task ConcurrentAsync(FtsEnv env, CancellationToken token)
        {
            await env.OkAsync(token, "FT.CREATE", "cc", "PREFIX", "1", "cc:", "SCHEMA", "t", "TEXT", "n", "NUMERIC").ConfigureAwait(false);
            List<Task> tasks = new List<Task>();
            List<string> failures = new List<string>();
            object gate = new object();
            for (int w = 0; w < 200; w++)
            {
                int id = w;
                tasks.Add(Task.Run(async () =>
                {
                    IDataTypeEngine writer = id % 2 == 0 ? env.Engine : env.Other;
                    IDataTypeEngine reader = id % 2 == 0 ? env.Other : env.Engine;
                    string key = "cc:" + I(id);
                    string word = "w" + I(id);
                    await FtsKit.OkAsync(writer, env.Context(), token, "HSET", key, "t", word + " shared", "n", I(id)).ConfigureAwait(false);
                    string wire = await FtsKit.OkAsync(reader, env.Context(), token, "FT.SEARCH", "cc", "@t:" + word + " @n:[" + I(id) + " " + I(id) + "]", "NOCONTENT").ConfigureAwait(false);
                    string any = await FtsKit.OkAsync(reader, env.Context(), token, "FT.SEARCH", "cc", "shared", "NOCONTENT", "LIMIT", "0", "0").ConfigureAwait(false);
                    string got = String.Join(",", FtsKit.Keys(wire));
                    if (got != key || FtsKit.Total(any) < 1)
                    {
                        lock (gate) failures.Add(key + " found as [" + got + "]");
                    }
                }, token));
            }
            await Task.WhenAll(tasks).ConfigureAwait(false);
            Check.Equal(0, failures.Count, String.Join("; ", failures));
            Check.Equal(200L, FtsKit.Total(await env.OkAsync(token, "FT.SEARCH", "cc", "shared", "LIMIT", "0", "0").ConfigureAwait(false)), "all 200");
        }

        private static async Task EvictionAsync(CancellationToken token)
        {
            MemoryStore store = MemoryTestHelper.NewStore(8L * 1024 * 1024, "allkeys-lru", 16);
            using (MemoryDataTypeEngine engine = new MemoryDataTypeEngine(store, null, true))
            {
                FtsEnv env = new FtsEnv(engine, engine, false);
                await env.OkAsync(token, "FT.CREATE", "ev", "PREFIX", "1", "ev:", "SCHEMA", "t", "TEXT").ConfigureAwait(false);
                string payload = new string('x', 2000);
                for (int i = 0; i < 20000; i++)
                {
                    await env.RunAsync(token, "HSET", "ev:" + I(i), "t", "doc" + I(i) + " common", "pad", payload).ConfigureAwait(false);
                }
                long size = Int64.Parse((await env.OkAsync(token, "DBSIZE").ConfigureAwait(false)).Substring(1).TrimEnd(), CultureInfo.InvariantCulture);
                Check.True(size < 20000, "eviction happened (" + size + " keys left)");
                long total = FtsKit.Total(await env.OkAsync(token, "FT.SEARCH", "ev", "common", "LIMIT", "0", "0").ConfigureAwait(false));
                Check.Equal(size, total, "the index holds exactly the surviving keys");
                Check.Equal(I((int)size), FtsKit.Info(await env.OkAsync(token, "FT.INFO", "ev").ConfigureAwait(false), "num_docs"), "num_docs");
            }
        }

        private static async Task TwoNodeCatalogAsync(FtsEnv env, CancellationToken token)
        {
            IDataTypeEngine a = env.Engine;
            IDataTypeEngine b = env.Other;
            DataTypeContext ctx = env.Context();
            await FtsKit.OkAsync(a, ctx, token, "FT.CREATE", "tn", "PREFIX", "1", "tn:", "SCHEMA", "t", "TEXT").ConfigureAwait(false);
            Check.True((await FtsKit.OkAsync(b, ctx, token, "FT._LIST").ConfigureAwait(false)).Contains("tn\r\n", StringComparison.Ordinal), "FT.CREATE on A is listed on B");
            await FtsKit.OkAsync(b, ctx, token, "HSET", "tn:1", "t", "car").ConfigureAwait(false);
            await FtsKit.OkAsync(b, ctx, token, "FT.ALIASADD", "tna", "tn").ConfigureAwait(false);
            Check.Equal(1L, FtsKit.Total(await FtsKit.OkAsync(a, ctx, token, "FT.SEARCH", "tna", "car").ConfigureAwait(false)), "alias made on B resolves on A");
            await FtsKit.OkAsync(a, ctx, token, "FT.SYNUPDATE", "tn", "g1", "car", "automobile").ConfigureAwait(false);
            Check.Equal(1L, FtsKit.Total(await FtsKit.OkAsync(b, ctx, token, "FT.SEARCH", "tn", "automobile", "NOCONTENT").ConfigureAwait(false)), "synonyms made on A apply on B");
            await FtsKit.OkAsync(a, ctx, token, "FT.DICTADD", "tnd", "zebra").ConfigureAwait(false);
            Check.Equal("*1\r\n$5\r\nzebra\r\n", await FtsKit.OkAsync(b, ctx, token, "FT.DICTDUMP", "tnd").ConfigureAwait(false), "dictionary terms added on A are on B");
            await FtsKit.OkAsync(b, ctx, token, "FT.ALTER", "tn", "SCHEMA", "ADD", "n", "NUMERIC").ConfigureAwait(false);
            await FtsKit.OkAsync(a, ctx, token, "HSET", "tn:2", "n", "5").ConfigureAwait(false);
            Check.Equal("tn:2", String.Join(",", FtsKit.Keys(await FtsKit.OkAsync(b, ctx, token, "FT.SEARCH", "tn", "@n:[5 5]", "NOCONTENT").ConfigureAwait(false))), "FT.ALTER on B applies to writes on A");
            await FtsKit.OkAsync(a, ctx, token, "FT.DROPINDEX", "tn").ConfigureAwait(false);
            Check.True((await FtsKit.RunAsync(b, ctx, token, "FT.INFO", "tn").ConfigureAwait(false)).StartsWith("-SEARCH_INDEX_NOT_FOUND", StringComparison.Ordinal), "FT.DROPINDEX on A is seen on B");
            await FtsKit.OkAsync(a, ctx, token, "FT.DICTDEL", "tnd", "zebra").ConfigureAwait(false);
        }

        private static async Task TwoNodeWritesAsync(FtsEnv env, CancellationToken token)
        {
            IDataTypeEngine a = env.Engine;
            IDataTypeEngine b = env.Other;
            DataTypeContext ctx = env.Context();
            await FtsKit.OkAsync(a, ctx, token, "FT.CREATE", "tw", "PREFIX", "1", "tw:", "SCHEMA", "t", "TEXT", "n", "NUMERIC", "SORTABLE").ConfigureAwait(false);
            for (int i = 0; i < 20; i++)
            {
                IDataTypeEngine w = i % 2 == 0 ? a : b;
                IDataTypeEngine r = i % 2 == 0 ? b : a;
                await FtsKit.OkAsync(w, ctx, token, "HSET", "tw:" + I(i), "t", "item" + I(i), "n", I(i)).ConfigureAwait(false);
                Check.Equal("tw:" + I(i), String.Join(",", FtsKit.Keys(await FtsKit.OkAsync(r, ctx, token, "FT.SEARCH", "tw", "item" + I(i), "NOCONTENT").ConfigureAwait(false))), "write " + i + " visible on the other node at once");
            }
            await FtsKit.OkAsync(a, ctx, token, "HSET", "tw:3", "t", "changed").ConfigureAwait(false);
            Check.Equal(0L, FtsKit.Total(await FtsKit.OkAsync(b, ctx, token, "FT.SEARCH", "tw", "item3").ConfigureAwait(false)), "update on A seen on B");
            await FtsKit.OkAsync(b, ctx, token, "DEL", "tw:4").ConfigureAwait(false);
            Check.Equal(0L, FtsKit.Total(await FtsKit.OkAsync(a, ctx, token, "FT.SEARCH", "tw", "item4").ConfigureAwait(false)), "delete on B seen on A");
            string onA = await FtsKit.OkAsync(a, ctx, token, "FT.SEARCH", "tw", "*", "SORTBY", "n", "NOCONTENT", "LIMIT", "0", "100").ConfigureAwait(false);
            string onB = await FtsKit.OkAsync(b, ctx, token, "FT.SEARCH", "tw", "*", "SORTBY", "n", "NOCONTENT", "LIMIT", "0", "100").ConfigureAwait(false);
            Check.Equal(onA, onB, "both nodes answer identically");
            string aggA = await FtsKit.OkAsync(a, ctx, token, "FT.AGGREGATE", "tw", "*", "LOAD", "1", "@n").ConfigureAwait(false);
            string aggB = await FtsKit.OkAsync(b, ctx, token, "FT.AGGREGATE", "tw", "*", "LOAD", "1", "@n").ConfigureAwait(false);
            Check.Equal(aggA, aggB, "document id order is the same on both nodes");
        }

        #endregion

        #region Harness

        /// <summary>
        /// Add a case twice: on the Memory engine and on two Durable nodes (skipped without PostgreSQL).
        /// </summary>
        /// <param name="cases">Case list.</param>
        /// <param name="id">Case id; the targets add -Memory and -Durable.</param>
        /// <param name="name">Display name.</param>
        /// <param name="body">Body.</param>
        internal static void Both(List<TestCaseDescriptor> cases, string id, string name, Func<FtsEnv, CancellationToken, Task> body)
        {
            cases.Add(FtsKit.Async(id + "-Memory", "[Memory] " + name, async ct =>
            {
                using (MemoryDataTypeEngine engine = new MemoryDataTypeEngine(TestTarget.NewStore(), null, true))
                {
                    await body(new FtsEnv(engine, engine, false), ct).ConfigureAwait(false);
                }
            }));
            cases.Add(DurableOnly(id + "-Durable", "[Durable 2N] " + name, body));
        }

        private static TestCaseDescriptor MemoryOnly(string id, string name, Func<CancellationToken, Task> body)
        {
            return FtsKit.Async(id, "[Memory] " + name, body);
        }

        internal static TestCaseDescriptor DurableOnly(string id, string name, Func<FtsEnv, CancellationToken, Task> body)
        {
            if (!PostgresTestFixture.IsAvailable()) return FtsKit.Skipped(id, name, FtsKit.NoDatabase);
            return FtsKit.Async(id, name, async ct =>
            {
                IMetadataDatabaseDriver driver = await PostgresTestFixture.GetSharedAsync(ct).ConfigureAwait(false);
                string root = StorageTestHelper.NewRoot();
                try
                {
                    using (ServiceStack node1 = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, "ftsnode1", ct).ConfigureAwait(false))
                    using (ServiceStack node2 = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, "ftsnode2", ct).ConfigureAwait(false))
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(node1, ct).ConfigureAwait(false);
                        using (PostgresqlDataTypeEngine one = node1.CreateEngine())
                        using (PostgresqlDataTypeEngine two = node2.CreateEngine())
                        {
                            FtsEnv env = new FtsEnv(one, two, true);
                            env.Node = node1;
                            env.ContainerId = c.Id;
                            env.ContainerName = c.Name;
                            try
                            {
                                await body(env, ct).ConfigureAwait(false);
                            }
                            finally
                            {
                                await env.DropAllAsync(CancellationToken.None).ConfigureAwait(false);
                            }
                        }
                    }
                }
                finally
                {
                    StorageTestHelper.Cleanup(root);
                }
            });
        }

        private static string I(int i)
        {
            return i.ToString(CultureInfo.InvariantCulture);
        }

        #endregion
    }
}
