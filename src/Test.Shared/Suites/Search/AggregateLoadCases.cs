namespace Test.Shared.Suites.Search
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;

    /// <summary>
    /// T-FTS-E20 to T-FTS-E24: FT.AGGREGATE replies pinned while the engine loads only the fields a pipeline
    /// references (PF7.1): pipelines with and without <c>LOAD</c>, <c>APPLY</c> and <c>FILTER</c> on fields that are
    /// not loaded, <c>LOAD *</c>, and <c>SORTBY</c> on fields nothing else references, through the Memory engine and
    /// the two-node Durable engine. The expected replies are the ones PepperX gave while it still loaded whole
    /// documents.
    /// </summary>
    internal static class AggregateLoadCases
    {
        #region Internal-Methods

        /// <summary>
        /// Add the cases.
        /// </summary>
        /// <param name="cases">Case list.</param>
        internal static void Add(List<TestCaseDescriptor> cases)
        {
            FtsEngineCases.Both(cases, "T-FTS-E20", "FT.AGGREGATE without LOAD (PF7.1): GROUPBY and reducers read fields that are not SORTABLE from the documents and SORTABLE ones from the index", WithoutLoadAsync);
            FtsEngineCases.Both(cases, "T-FTS-E21", "FT.AGGREGATE with LOAD (PF7.1): the named fields as stored, a SORTBY field nothing else names, a field a document lacks left out", WithLoadAsync);
            FtsEngineCases.Both(cases, "T-FTS-E22", "FT.AGGREGATE APPLY and FILTER on fields not loaded (PF7.1): refused unless SORTABLE (read from the index) or LOADed", ApplyUnloadedAsync);
            FtsEngineCases.Both(cases, "T-FTS-E23", "FT.AGGREGATE LOAD * (PF7.1): every field of every document in hash order, with SORTBY and APPLY", LoadAllAsync);
            FtsEngineCases.Both(cases, "T-FTS-E24", "FT.AGGREGATE SORTBY on fields nothing else references (PF7.1): not SORTABLE, SORTABLE, outside the schema, missing from a document, and unknown", SortOnlyAsync);
        }

        #endregion

        #region Cases

        private static async Task WithoutLoadAsync(FtsEnv env, CancellationToken token)
        {
            await SetupAsync(env, token).ConfigureAwait(false);
            Check.Equal(Reply(2, Row("g", "Green", "total", "30"), Row("g", "Red", "total", "30")),
                await AggAsync(env, token, "common", "GROUPBY", "1", "@g", "REDUCE", "SUM", "1", "@n", "AS", "total", "SORTBY", "2", "@g", "ASC").ConfigureAwait(false),
                "GROUPBY and SUM over fields that are not SORTABLE");
            Check.Equal(Reply(2, Row("s", "blue", "c", "2", "t2", "4"), Row("s", "gold", "c", "1", "t2", "2")),
                await AggAsync(env, token, "common", "GROUPBY", "1", "@s", "REDUCE", "COUNT", "0", "AS", "c", "REDUCE", "SUM", "1", "@sn", "AS", "t2", "SORTBY", "2", "@s", "ASC").ConfigureAwait(false),
                "GROUPBY and SUM over SORTABLE fields: the index's lowercased tag, not the document's");
            Check.Equal(Reply(3, Row("g", "Green", "s", "blue", "c", "1"), Row("g", "Red", "s", "blue", "c", "1"), Row("g", "Red", "s", "gold", "c", "1")),
                await AggAsync(env, token, "common", "GROUPBY", "2", "@g", "@s", "REDUCE", "COUNT", "0", "AS", "c", "SORTBY", "4", "@g", "ASC", "@s", "ASC").ConfigureAwait(false),
                "GROUPBY a field that is not SORTABLE and one that is");
            Check.Equal(Reply(2, Row("g", "Red", "m", "20"), Row("g", "Green", "m", "30")),
                await AggAsync(env, token, "common", "GROUPBY", "1", "@g", "REDUCE", "MAX", "1", "@n", "AS", "m", "SORTBY", "2", "@m", "ASC").ConfigureAwait(false),
                "SORTBY a reducer's alias");
            Check.Equal(Reply(1, Row("c", "3", "u", "2")),
                await AggAsync(env, token, "common", "GROUPBY", "0", "REDUCE", "COUNT", "0", "AS", "c", "REDUCE", "COUNT_DISTINCT", "1", "@g", "AS", "u").ConfigureAwait(false),
                "GROUPBY 0");
            string outside = await AggAsync(env, token, "common", "GROUPBY", "0", "REDUCE", "COUNT_DISTINCT", "1", "@pad", "AS", "u").ConfigureAwait(false);
            Check.True(outside.Contains("Property not loaded nor in pipeline: `pad`", StringComparison.Ordinal), "a reducer over a field outside the schema is refused: " + outside.TrimEnd());
        }

        private static async Task WithLoadAsync(FtsEnv env, CancellationToken token)
        {
            await SetupAsync(env, token).ConfigureAwait(false);
            Check.Equal(Reply(3, Row("t", "beta common", "pad", "p2", "n", "30"), Row("t", "gamma common", "pad", "p3", "n", "20"), Row("t", "alpha common", "pad", "p1", "n", "10")),
                await AggAsync(env, token, "common", "LOAD", "2", "@t", "@pad", "SORTBY", "2", "@n", "DESC").ConfigureAwait(false),
                "LOAD two fields, SORTBY a third that is not SORTABLE");
            Check.Equal(Reply(4, Row("name", "beta common", "sn", "1"), Row("name", "gamma common", "sn", "2"), Row("name", "alpha common", "sn", "3"), Row("name", "delta other", "sn", "4")),
                await AggAsync(env, token, "*", "LOAD", "3", "@t", "AS", "name", "SORTBY", "2", "@sn", "ASC").ConfigureAwait(false),
                "LOAD AS, SORTBY a SORTABLE field");
            Check.Equal(Reply(4, Row("sn", "4"), Row("pad", "p1", "sn", "3"), Row("pad", "p3", "sn", "2"), Row("pad", "p2", "sn", "1")),
                await AggAsync(env, token, "*", "LOAD", "1", "@pad", "SORTBY", "2", "@sn", "DESC").ConfigureAwait(false),
                "LOAD a field one document lacks");
            Check.Equal(Reply(3, Row("s", "blue", "sn", "1"), Row("s", "Gold", "sn", "2"), Row("s", "Blue", "sn", "3")),
                await AggAsync(env, token, "common", "LOAD", "1", "@s", "SORTBY", "2", "@sn", "ASC").ConfigureAwait(false),
                "LOAD a SORTABLE field: the document's value, not the index's");
            Check.Equal(Reply(3, Row("s", "Blue", "c", "1"), Row("s", "Gold", "c", "1"), Row("s", "blue", "c", "1")),
                await AggAsync(env, token, "common", "LOAD", "1", "@s", "GROUPBY", "1", "@s", "REDUCE", "COUNT", "0", "AS", "c", "SORTBY", "2", "@s", "ASC").ConfigureAwait(false),
                "GROUPBY a LOADed SORTABLE field groups the document's values");
        }

        private static async Task ApplyUnloadedAsync(FtsEnv env, CancellationToken token)
        {
            await SetupAsync(env, token).ConfigureAwait(false);
            string apply = await AggAsync(env, token, "common", "APPLY", "@n * 2", "AS", "d").ConfigureAwait(false);
            Check.True(apply.Contains("Property not loaded nor in pipeline: `n`", StringComparison.Ordinal), "APPLY on a field that is neither loaded nor SORTABLE: " + apply.TrimEnd());
            string filter = await AggAsync(env, token, "common", "FILTER", "@g=='Red'").ConfigureAwait(false);
            Check.True(filter.Contains("Property not loaded nor in pipeline: `g`", StringComparison.Ordinal), "FILTER on a field that is neither loaded nor SORTABLE: " + filter.TrimEnd());
            string later = await AggAsync(env, token, "common", "APPLY", "@n", "AS", "x", "SORTBY", "2", "@n", "ASC").ConfigureAwait(false);
            Check.True(later.Contains("Property not loaded nor in pipeline: `n`", StringComparison.Ordinal), "APPLY before the SORTBY that would load the field: " + later.TrimEnd());
            Check.Equal(Reply(3, Row("sn", "1", "d", "2"), Row("sn", "2", "d", "4"), Row("sn", "3", "d", "6")),
                await AggAsync(env, token, "common", "APPLY", "@sn * 2", "AS", "d", "SORTBY", "2", "@d", "ASC").ConfigureAwait(false),
                "APPLY on a SORTABLE field reads the index");
            Check.Equal(Reply(3, Row("n", "30", "d", "60")),
                await AggAsync(env, token, "common", "LOAD", "1", "@n", "APPLY", "@n * 2", "AS", "d", "SORTBY", "2", "@d", "DESC", "MAX", "1").ConfigureAwait(false),
                "APPLY on a LOADed field");
            Check.Equal(Reply(2, Row("g", "Red"), Row("g", "Red")),
                await AggAsync(env, token, "common", "LOAD", "1", "@g", "FILTER", "@g=='Red'").ConfigureAwait(false),
                "FILTER on a LOADed field");
            Check.Equal(Reply(1, Row("sn", "3")),
                await AggAsync(env, token, "common", "FILTER", "@sn>2").ConfigureAwait(false),
                "FILTER on a SORTABLE field reads the index");
        }

        private static async Task LoadAllAsync(FtsEnv env, CancellationToken token)
        {
            await SetupAsync(env, token).ConfigureAwait(false);
            Check.Equal(Reply(3, Row("t", "beta common", "n", "30", "g", "Green", "s", "blue", "sn", "1", "pad", "p2")),
                await AggAsync(env, token, "common", "LOAD", "*", "SORTBY", "2", "@sn", "ASC", "MAX", "1").ConfigureAwait(false),
                "LOAD * with SORTBY");
            Check.Equal(Reply(4, Row("t", "delta other", "n", "40", "g", "Red", "s", "Gold", "sn", "4")),
                await AggAsync(env, token, "*", "LOAD", "*", "SORTBY", "2", "@sn", "DESC", "MAX", "1").ConfigureAwait(false),
                "LOAD * of a document without a field");
            Check.Equal(Reply(3, Row("t", "beta common", "n", "30", "g", "Green", "s", "blue", "sn", "1", "pad", "p2", "z", "31")),
                await AggAsync(env, token, "common", "LOAD", "*", "APPLY", "@n + @sn", "AS", "z", "SORTBY", "2", "@z", "DESC", "MAX", "1").ConfigureAwait(false),
                "LOAD * with APPLY");
            Check.Equal(Reply(3, Row("t", "alpha common", "n", "10", "g", "Red", "s", "Blue", "sn", "3", "pad", "p1"), Row("t", "beta common", "n", "30", "g", "Green", "s", "blue", "sn", "1", "pad", "p2"), Row("t", "gamma common", "n", "20", "g", "Red", "s", "Gold", "sn", "2", "pad", "p3")),
                await AggAsync(env, token, "common", "LOAD", "*").ConfigureAwait(false),
                "LOAD * alone, in document order");
        }

        private static async Task SortOnlyAsync(FtsEnv env, CancellationToken token)
        {
            await SetupAsync(env, token).ConfigureAwait(false);
            Check.Equal(Reply(3, Row("n", "10"), Row("n", "20")),
                await AggAsync(env, token, "common", "SORTBY", "2", "@n", "ASC", "MAX", "2").ConfigureAwait(false),
                "SORTBY a NUMERIC field that is not SORTABLE");
            Check.Equal(Reply(3, Row("sn", "3"), Row("sn", "2")),
                await AggAsync(env, token, "common", "SORTBY", "2", "@sn", "DESC", "MAX", "2").ConfigureAwait(false),
                "SORTBY a SORTABLE field");
            Check.Equal(Reply(3, Row("t", "gamma common")),
                await AggAsync(env, token, "common", "SORTBY", "2", "@t", "DESC", "MAX", "1").ConfigureAwait(false),
                "SORTBY a TEXT field that is not SORTABLE");
            Check.Equal(Reply(3, Row("pad", "p3"), Row("pad", "p2"), Row("pad", "p1")),
                await AggAsync(env, token, "common", "SORTBY", "2", "@pad", "DESC").ConfigureAwait(false),
                "SORTBY a field outside the schema");
            Check.Equal(Reply(4, Row("pad", "p1"), Row("pad", "p2"), Row("pad", "p3"), Row()),
                await AggAsync(env, token, "*", "SORTBY", "2", "@pad", "ASC").ConfigureAwait(false),
                "SORTBY a field one document lacks: that document last, with no fields");
            Check.Equal(Reply(3, Row("g", "Red", "n", "20")),
                await AggAsync(env, token, "common", "SORTBY", "4", "@g", "DESC", "@n", "DESC", "MAX", "1").ConfigureAwait(false),
                "SORTBY two fields that are not SORTABLE");
            string unknown = await AggAsync(env, token, "common", "SORTBY", "2", "@nosuch", "ASC").ConfigureAwait(false);
            Check.True(unknown.Contains("not loaded nor in schema", StringComparison.Ordinal), "SORTBY an unknown field: " + unknown.TrimEnd());
        }

        #endregion

        #region Private-Methods

        private static async Task SetupAsync(FtsEnv env, CancellationToken token)
        {
            await env.OkAsync(token, "FT.CREATE", "agf", "PREFIX", "1", "agf:", "SCHEMA", "t", "TEXT", "n", "NUMERIC", "g", "TAG", "s", "TAG", "SORTABLE", "sn", "NUMERIC", "SORTABLE").ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "agf:1", "t", "alpha common", "n", "10", "g", "Red", "s", "Blue", "sn", "3", "pad", "p1").ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "agf:2", "t", "beta common", "n", "30", "g", "Green", "s", "blue", "sn", "1", "pad", "p2").ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "agf:3", "t", "gamma common", "n", "20", "g", "Red", "s", "Gold", "sn", "2", "pad", "p3").ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "agf:4", "t", "delta other", "n", "40", "g", "Red", "s", "Gold", "sn", "4").ConfigureAwait(false);
        }

        private static Task<string> AggAsync(FtsEnv env, CancellationToken token, string query, params string[] pipeline)
        {
            List<string> args = new List<string> { "FT.AGGREGATE", "agf", query };
            args.AddRange(pipeline);
            return env.RunAsync(token, args.ToArray());
        }

        private static string Reply(long total, params string[] rows)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append('*').Append((rows.Length + 1).ToString(CultureInfo.InvariantCulture)).Append("\r\n");
            sb.Append(':').Append(total.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
            foreach (string r in rows) sb.Append(r);
            return sb.ToString();
        }

        private static string Row(params string[] items)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append('*').Append(items.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
            foreach (string i in items) sb.Append('$').Append(Encoding.UTF8.GetByteCount(i).ToString(CultureInfo.InvariantCulture)).Append("\r\n").Append(i).Append("\r\n");
            return sb.ToString();
        }

        #endregion
    }
}
