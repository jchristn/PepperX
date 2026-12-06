namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Search.Aggregate;
    using Touchstone.Core;

    /// <summary>
    /// T-SAG: the FT.AGGREGATE pipeline (<see cref="AggregatePipeline"/>), the reducers, and APPLY/FILTER expressions
    /// (<see cref="ApplyExpression"/>, <see cref="ApplyFunctions"/>). Expected values and error texts were captured
    /// from Redis 8.12.1 with FT.AGGREGATE over index m11eb_t (four hashes) and are embedded here. Rows stand in for
    /// what the query stage would produce (all four documents in doc id order, fields loaded).
    /// </summary>
    public static class SearchAggregateSuite
    {
        private const string Suite = "SearchAggregate";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            AddReducerCases(cases);
            AddExpressionCases(cases);
            AddPipelineCases(cases);
            cases.Add(Test.Shared.Suites.Search.FtsParity.Case(Suite, "T-SAG-90", "FT.AGGREGATE reply through the engine equals Redis 8.12.1 (LOAD, SORTABLE properties, reducers, cursor, schema property checks)", RedisScript.Parse("T-SAG-90",
                "FT.CREATE {p}t PREFIX 1 {p}t: SCHEMA title TEXT body TEXT tags TAG price NUMERIC SORTABLE\n" +
                "HSET {p}t:1 title \"red shoes\" body \"comfortable running shoes\" tags \"sport,red\" price 50 sc 1\n" +
                "HSET {p}t:2 title \"blue shirt\" body \"cotton shirt\" tags casual price 20 sc 2\n" +
                "HSET {p}t:3 title \"red hat\" body \"wool hat for winter\" tags \"casual,red\" price 15 sc 3\n" +
                "HSET {p}t:4 title \"green socks\" body \"running socks\" tags sport price 5\n" +
                "FT.AGGREGATE {p}t * LOAD 3 @title @price @sc\n" +
                "FT.AGGREGATE {p}t * LOAD 3 @title AS name SORTBY 2 @price DESC\n" +
                "FT.AGGREGATE {p}t * LOAD *\n" +
                "FT.AGGREGATE {p}t * APPLY \"@price * 2\" AS dbl SORTBY 2 @dbl ASC\n" +
                "FT.AGGREGATE {p}t * GROUPBY 1 @tags REDUCE COUNT 0 AS n REDUCE SUM 1 @price AS total REDUCE TOLIST 1 @title AS titles SORTBY 2 @tags ASC\n" +
                "FT.AGGREGATE {p}t red GROUPBY 0 REDUCE AVG 1 @price AS avg REDUCE RANDOM_SAMPLE 2 @price 0 AS none\n" +
                "FT.AGGREGATE {p}t * GROUPBY 1 @nosuch\n" +
                "FT.AGGREGATE {p}t * SORTBY 2 @nosuch ASC\n" +
                "@len FT.AGGREGATE {p}t * LOAD 1 @title WITHCURSOR COUNT 3\n" +
                "FT.AGGREGATE {p}t * LOAD 1 @title SORTBY 2 @price ASC LIMIT 1 2\n")));
            cases.Add(Test.Shared.Suites.Search.FtsParity.Case(Suite, "T-SAG-91", "compile-time 'Property not loaded nor in pipeline' checks equal Redis 8.12.1, also with no matching document", RedisScript.Parse("T-SAG-91",
                "FT.CREATE {p}u PREFIX 1 {p}u: SCHEMA t TEXT n NUMERIC SORTABLE\n" +
                "FT.AGGREGATE {p}u * APPLY \"@t\" AS x\n" +
                "FT.AGGREGATE {p}u * FILTER \"@t=='a'\"\n" +
                "FT.AGGREGATE {p}u * APPLY \"@n+1\" AS x\n" +
                "FT.AGGREGATE {p}u * LOAD 1 @t APPLY \"@t\" AS x GROUPBY 1 @x REDUCE COUNT 0 AS c\n" +
                "HSET {p}u:1 t hello n 1\n" +
                "FT.AGGREGATE {p}u * APPLY \"@t\" AS x\n" +
                "FT.AGGREGATE {p}u * APPLY \"@n+1\" AS x\n" +
                "FT.AGGREGATE {p}u * GROUPBY 1 @n REDUCE COUNT 0 AS c APPLY \"@t\" AS y\n" +
                "FT.AGGREGATE {p}u * GROUPBY 1 @n REDUCE COUNT 0 AS c FILTER \"@c>0\"\n")));
            return new TestSuiteDescriptor(Suite, "Search aggregate pipeline, reducers, APPLY (T-SAG)", cases);
        }

        #region Fixtures

        /// <summary>
        /// The m11eb_t documents: title TEXT, body TEXT, tags TAG, price NUMERIC SORTABLE, score field sc.
        /// </summary>
        private static List<AggregateRow> Rows()
        {
            List<AggregateRow> rows = new List<AggregateRow>();
            rows.Add(Row(1, "running shoes", "sport,Shoes", 100, "0.5"));
            rows.Add(Row(2, "red shoes", "fashion", 50, null));
            rows.Add(Row(3, "blue jacket", "sport,winter", 200, "2"));
            rows.Add(Row(4, "runner manual", "books", 15, null));
            return rows;
        }

        private static AggregateRow Row(long id, string title, string tags, double price, string? sc)
        {
            AggregateRow r = new AggregateRow();
            r.DocId = id;
            r.Key = "m11eb:t:" + id;
            r.Set("title", title);
            r.Set("tags", tags);
            r.Set("price", price);
            if (sc != null) r.Set("sc", sc);
            return r;
        }

        private static List<AggregateRow> Run(params string[] args)
        {
            string? error;
            AggregatePipeline? p = AggregatePipeline.Parse(args, out error);
            if (p == null) throw new InvalidOperationException("parse failed: " + error);
            return p.Execute(Rows());
        }

        private static void ExpectError(string expected, params string[] args)
        {
            string? error;
            AggregatePipeline? p = AggregatePipeline.Parse(args, out error);
            if (p != null)
            {
                try
                {
                    p.Execute(Rows());
                    error = null;
                }
                catch (SearchExpressionException e)
                {
                    error = e.Message;
                }
            }
            Check.Equal(expected, error, String.Join(" ", args));
        }

        private static string Show(SearchValue? v)
        {
            if (v == null) return "(missing)";
            if (v.Kind == SearchValueKindEnum.Array)
            {
                List<string> parts = new List<string>();
                foreach (SearchValue i in v.Items!) parts.Add(Show(i));
                return "[" + String.Join(",", parts) + "]";
            }
            return v.ToReplyString() ?? "(nil)";
        }

        private static void ExpectFields(AggregateRow row, string label, params string[] pairs)
        {
            for (int i = 0; i < pairs.Length; i += 2) Check.Equal(pairs[i + 1], Show(row.Get(pairs[i])), label + " " + pairs[i]);
        }

        private static string Column(List<AggregateRow> rows, string field)
        {
            List<string> parts = new List<string>();
            foreach (AggregateRow r in rows) parts.Add(Show(r.Get(field)));
            return String.Join("|", parts);
        }

        private static string Registers(SearchValue v)
        {
            byte[] b = Encoding.Latin1.GetBytes(v.Text!);
            StringBuilder sb = new StringBuilder();
            sb.Append(b.Length).Append(':').Append(b[4]);
            for (int i = 5; i < b.Length; i++) if (b[i] != 0) sb.Append(' ').Append(i - 5).Append('=').Append(b[i]);
            return sb.ToString();
        }

        private static TestCaseDescriptor Fixed(string id, string name, Action body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, _ =>
            {
                body();
                return Task.CompletedTask;
            });
        }

        #endregion

        #region Reducers

        private static void AddReducerCases(List<TestCaseDescriptor> cases)
        {
            cases.Add(Fixed("T-SAG-01", "GROUPBY 0 with every numeric reducer and generated aliases", () =>
            {
                List<AggregateRow> rows = Run("LOAD", "2", "@price", "@tags", "GROUPBY", "0", "REDUCE", "COUNT", "0", "REDUCE", "SUM", "1", "@price",
                    "REDUCE", "AVG", "1", "@price", "REDUCE", "MIN", "1", "@price", "REDUCE", "MAX", "1", "@price", "REDUCE", "STDDEV", "1", "@price",
                    "REDUCE", "COUNT_DISTINCT", "1", "@tags", "REDUCE", "COUNT_DISTINCTISH", "1", "@tags", "REDUCE", "QUANTILE", "2", "@price", "0.5");
                Check.Equal(1, rows.Count, "rows");
                ExpectFields(rows[0], "T-SAG-01",
                    "__generated_aliascount", "4", "__generated_aliassumprice", "365", "__generated_aliasavgprice", "91.25",
                    "__generated_aliasminprice", "15", "__generated_aliasmaxprice", "200", "__generated_aliasstddevprice", "80.4544384522",
                    "__generated_aliascount_distincttags", "4", "__generated_aliascount_distinctishtags", "4", "__generated_aliasquantileprice,0.5", "50");
            }));
            cases.Add(Fixed("T-SAG-02", "GROUPBY @tags with TOLIST and FIRST_VALUE BY DESC, then SORTBY", () =>
            {
                List<AggregateRow> rows = Run("LOAD", "1", "@price", "GROUPBY", "1", "@tags", "REDUCE", "COUNT", "0", "REDUCE", "TOLIST", "1", "@price",
                    "REDUCE", "FIRST_VALUE", "4", "@price", "BY", "@price", "DESC", "SORTBY", "2", "@tags", "ASC");
                Check.Equal("books|fashion|sport,Shoes|sport,winter", Column(rows, "tags"), "tags");
                Check.Equal("[15]|[50]|[100]|[200]", Column(rows, "__generated_aliastolistprice"), "tolist");
                Check.Equal("15|50|100|200", Column(rows, "__generated_aliasfirst_valueprice,by,price,desc"), "first_value");
            }));
            cases.Add(Fixed("T-SAG-03", "HLL registers match Redis (strings and numbers) and COUNT_DISTINCTISH agrees", () =>
            {
                List<AggregateRow> rows = Run("GROUPBY", "0", "REDUCE", "HLL", "1", "@tags", "AS", "h");
                Check.Equal("261:8 98=1 109=1 175=1 248=1", Registers(rows[0].Get("h")!), "tags registers");
                rows = Run("GROUPBY", "0", "REDUCE", "HLL", "1", "@price", "AS", "h", "REDUCE", "COUNT_DISTINCTISH", "1", "@price", "AS", "c");
                Check.Equal("261:8 19=3 85=2 145=1 213=3", Registers(rows[0].Get("h")!), "price registers");
                Check.Equal("4", Show(rows[0].Get("c")), "count_distinctish");
                rows = Run("GROUPBY", "0", "REDUCE", "HLL", "1", "@tags", "AS", "h", "GROUPBY", "0", "REDUCE", "HLL_SUM", "1", "@h", "AS", "s");
                Check.Equal("4", Show(rows[0].Get("s")), "hll_sum");
            }));
            cases.Add(Fixed("T-SAG-04", "Reducers over non-numeric values: nan, inf, -inf, 0", () =>
            {
                List<AggregateRow> rows = Run("GROUPBY", "0", "REDUCE", "SUM", "1", "@title", "AS", "s", "REDUCE", "AVG", "1", "@title", "AS", "a",
                    "REDUCE", "MIN", "1", "@title", "AS", "mn", "REDUCE", "MAX", "1", "@title", "AS", "mx", "REDUCE", "STDDEV", "1", "@title", "AS", "sd",
                    "REDUCE", "QUANTILE", "2", "@title", "0.5", "AS", "q", "REDUCE", "COUNT_DISTINCTISH", "1", "@title", "AS", "cd2");
                ExpectFields(rows[0], "T-SAG-04", "s", "nan", "a", "nan", "mn", "inf", "mx", "-inf", "sd", "0", "q", "nan", "cd2", "4");
            }));
            cases.Add(Fixed("T-SAG-05", "Reducer argument errors and extra arguments", () =>
            {
                ExpectError("SEARCH_PARSE_ARGS Percentage must be between 0.0 and 1.0", "GROUPBY", "0", "REDUCE", "QUANTILE", "2", "@price", "1.5");
                ExpectError("SEARCH_PARSE_ARGS Sample size too large", "GROUPBY", "0", "REDUCE", "RANDOM_SAMPLE", "2", "@price", "1001");
                ExpectError("SEARCH_REDUCER_NOT_FOUND No such reducer: NOPE", "GROUPBY", "0", "REDUCE", "NOPE", "0");
                List<AggregateRow> rows = Run("GROUPBY", "0", "REDUCE", "SUM", "1", "price");
                Check.Equal("365", Show(rows[0].Get("__generated_aliassumprice")), "SUM without @");
                rows = Run("GROUPBY", "0", "REDUCE", "SUM", "2", "@price", "x");
                Check.Equal("365", Show(rows[0].Get("__generated_aliassumprice,x")), "SUM extra argument");
            }));
            cases.Add(Fixed("T-SAG-06", "QuantileStream, RANDOM_SAMPLE, COLLECT (unit)", () =>
            {
                QuantileStream qs = new QuantileStream(500);
                for (int i = 1; i <= 1000; i++) qs.Insert(i);
                double median = qs.Query(0.5);
                Check.True(median >= 490 && median <= 510, "median " + median);
                List<AggregateRow> rows = Run("GROUPBY", "0", "REDUCE", "RANDOM_SAMPLE", "2", "@price", "2", "AS", "r");
                Check.Equal(2, rows[0].Get("r")!.Items!.Count, "sample size");
                rows = Run("GROUPBY", "0", "REDUCE", "COLLECT", "10", "FIELDS", "1", "@price", "SORTBY", "2", "@price", "DESC", "LIMIT", "0", "2", "AS", "c");
                SearchValue c = rows[0].Get("c")!;
                Check.Equal(2, c.Items!.Count, "collect count");
                Check.Equal("200", Show(c.Items[0].Entries![0].Value), "collect first");
            }));
        }

        #endregion

        #region Expressions

        private static void AddExpressionCases(List<TestCaseDescriptor> cases)
        {
            cases.Add(Fixed("T-SAG-10", "Syntax errors: offsets and near-text follow the lexer", () =>
            {
                ExpectError("SEARCH_EXPR Syntax error at offset 1 near '-3'", "APPLY", "4-3", "AS", "x");
                ExpectError("SEARCH_EXPR Syntax error at offset 3 near '+0.2'", "APPLY", "0.1+0.2", "AS", "x");
                ExpectError("SEARCH_EXPR Syntax error at offset 3 near '1'", "APPLY", "(1 + ", "AS", "x");
                ExpectError("SEARCH_EXPR Syntax error at offset 6 near '2'", "APPLY", "1 < 2 < 3", "AS", "x");
                ExpectError("SEARCH_EXPR Unknown symbol 'inf'", "APPLY", "inf", "AS", "x");
                ExpectError("SEARCH_EXPR Unknown symbol 'bar'", "APPLY", "bar", "AS", "x");
                ExpectError("SEARCH_EXPR Unknown function name 'foo'", "APPLY", "foo(@title)", "AS", "x");
                ExpectError("SEARCH_EXPR Function 'upper' expects 1 arguments, but got 2", "APPLY", "upper(@title, 1)", "AS", "x");
                ExpectError("SEARCH_EXPR Function 'substr' expects 3 arguments, but got 2", "APPLY", "substr(@title, 1)", "AS", "x");
            }));
            cases.Add(Fixed("T-SAG-11", "Arithmetic, precedence, and number formatting", () =>
            {
                List<AggregateRow> rows = Run("APPLY", "7 % 3", "AS", "a", "APPLY", "-7 % 3", "AS", "b", "APPLY", "2 ^ 3 ^ 2", "AS", "c", "APPLY", "1 / 0", "AS", "d",
                    "APPLY", "0 / 0", "AS", "e", "APPLY", "2 ^ 0.5", "AS", "f", "APPLY", "1e20", "AS", "g", "APPLY", "0.1 + 0.2", "AS", "h",
                    "APPLY", "0.000001234", "AS", "i", "APPLY", "123456789012345", "AS", "j", "APPLY", "1e15 + 0.5", "AS", "k", "APPLY", "1e19", "AS", "l",
                    "APPLY", "-0.0", "AS", "m", "APPLY", "10 - 2 * 3 + 1", "AS", "n", "APPLY", "!1 + 1", "AS", "o", "APPLY", "1 + 2 == 3", "AS", "p",
                    "APPLY", "-inf", "AS", "q", "APPLY", "+inf", "AS", "r", "APPLY", "4 - 3", "AS", "s", "LIMIT", "0", "1");
                ExpectFields(rows[0], "T-SAG-11", "a", "1", "b", "-1", "c", "512", "d", "inf", "e", "-nan", "f", "1.41421356237", "g", "1e+20", "h", "0.3",
                    "i", "1.234e-06", "j", "123456789012345", "k", "1e+15", "l", "1e+19", "m", "0", "n", "5", "o", "0", "p", "1", "q", "-inf", "r", "inf", "s", "1");
            }));
            cases.Add(Fixed("T-SAG-12", "Comparisons, logic, NULL, exists", () =>
            {
                List<AggregateRow> rows = Run("APPLY", "\"3\" + 1", "AS", "y", "APPLY", "\"abc\" == \"abc\"", "AS", "e", "APPLY", "\"10\" == 10", "AS", "e2",
                    "APPLY", "\"b\" > \"a\"", "AS", "g", "APPLY", "NULL", "AS", "n", "APPLY", "exists(NULL)", "AS", "en", "APPLY", "!0 && 1 || 0", "AS", "b",
                    "APPLY", "case(1 > 2, \"a\", \"b\")", "AS", "cs", "LIMIT", "0", "1");
                ExpectFields(rows[0], "T-SAG-12", "y", "4", "e", "1", "e2", "1", "g", "1", "n", "(nil)", "en", "1", "b", "1", "cs", "b");
                rows = Run("APPLY", "exists(@sc)", "AS", "x");
                Check.Equal("1|0|1|0", Column(rows, "x"), "exists(@sc)");
            }));
            cases.Add(Fixed("T-SAG-13", "Evaluation errors", () =>
            {
                ExpectError("SEARCH_VALUE_NOT_FOUND Could not find the value for a parameter name, consider using EXISTS if applicable for sc", "APPLY", "@sc*2", "AS", "x");
                ExpectError("Error converting string", "APPLY", "@title < 3", "AS", "x");
                ExpectError("SEARCH_NUMERIC_VALUE_INVALID Invalid numeric value", "APPLY", "\"a\" + 1", "AS", "y");
                ExpectError("SEARCH_PARSE_ARGS Unknown format specifier passed", "APPLY", "format(\"%d\", 1)", "AS", "y");
                ExpectError("SEARCH_PARSE_ARGS Not enough arguments for format", "APPLY", "format(\"%s %s\", 1)", "AS", "y");
                ExpectError("SEARCH_PARSE_ARGS Bad format string!", "APPLY", "format(\"abc%\")", "AS", "y");
                ExpectError("SEARCH_PARSE_ARGS Invalid type (2) for argument 1 in function 'substr'. VALIDATE_ARG__TYPE(v, RSValueType_Number) was false.", "APPLY", "substr(\"hello\", \"1\", 2)", "AS", "a");
                ExpectError("SEARCH_PARSE_ARGS Invalid type for substr. Expected string", "APPLY", "substr(5, 1, 2)", "AS", "a");
                ExpectError("SEARCH_PARSE_ARGS Invalid type (1) for argument 0 in function 'strlen'. VALIDATE_ARG__STRING(v, 0) was false.", "APPLY", "strlen(5)", "AS", "a");
                ExpectError("SEARCH_PARSE_ARGS to_number: cannot convert string 'x1'", "APPLY", "to_number(\"x1\")", "AS", "a");
                ExpectError("SEARCH_PARSE_ARGS Invalid geo string: missing separator", "APPLY", "geodistance(\"bad\", \"-122.41,37.77\")", "AS", "b");
            }));
            cases.Add(Fixed("T-SAG-14", "String functions", () =>
            {
                List<AggregateRow> rows = Run("APPLY", "upper(@title)", "AS", "u", "APPLY", "strlen(@title)", "AS", "l", "APPLY", "substr(@title, 1, 3)", "AS", "s",
                    "APPLY", "format(\"%s-%s\", @title, 7)", "AS", "f", "SORTBY", "2", "@title", "ASC");
                Check.Equal("BLUE JACKET|RED SHOES|RUNNER MANUAL|RUNNING SHOES", Column(rows, "u"), "upper");
                Check.Equal("11|9|13|13", Column(rows, "l"), "strlen");
                Check.Equal("lue|ed |unn|unn", Column(rows, "s"), "substr");
                Check.Equal("blue jacket-7|red shoes-7|runner manual-7|running shoes-7", Column(rows, "f"), "format");
                rows = Run("APPLY", "split(\"a, b,,c \")", "AS", "sp", "APPLY", "contains(\"banana\", \"an\")", "AS", "c", "APPLY", "startswith(\"banana\", \"ban\")", "AS", "sw",
                    "APPLY", "to_number(\"3.5\")", "AS", "tn", "APPLY", "to_str(2.50)", "AS", "ts", "APPLY", "lower(\"AbC\")", "AS", "lo",
                    "APPLY", "geodistance(\"-73.99,40.73\", \"-122.41,37.77\")", "AS", "gd", "APPLY", "log2(8) + sqrt(16) + abs(-2) + floor(2.7) + ceil(2.1)", "AS", "m",
                    "APPLY", "substr(\"hello\", -3, -1)", "AS", "s1", "APPLY", "substr(\"hello\", 1, 100)", "AS", "s2", "APPLY", "substr(\"hello\", 10, 2)", "AS", "s3",
                    "APPLY", "strlen(\"héllo\")", "AS", "sl", "APPLY", "contains(\"abc\", \"\")", "AS", "ce", "APPLY", "upper(5)", "AS", "up",
                    "APPLY", "log(-1)", "AS", "lg", "APPLY", "sqrt(\"x\")", "AS", "sq", "LIMIT", "0", "1");
                ExpectFields(rows[0], "T-SAG-14", "sp", "[a,b,c]", "c", "2", "sw", "1", "tn", "3.5", "ts", "2.5", "lo", "abc", "gd", "4130596.93", "m", "14",
                    "s1", "ll", "s2", "ello", "s3", "", "sl", "6", "ce", "4", "up", "(nil)", "lg", "-nan", "sq", "nan");
            }));
            cases.Add(Fixed("T-SAG-15", "Date functions", () =>
            {
                List<AggregateRow> rows = Run("APPLY", "timefmt(1700000000)", "AS", "t", "APPLY", "hour(1700000000)", "AS", "h", "APPLY", "day(1700000000)", "AS", "d",
                    "APPLY", "month(1700000000)", "AS", "mo", "APPLY", "year(1700000000)", "AS", "y", "APPLY", "dayofweek(1700000000)", "AS", "dw",
                    "APPLY", "dayofyear(1700000000)", "AS", "dy", "APPLY", "monthofyear(1700000000)", "AS", "my", "APPLY", "minute(1700000123)", "AS", "mi",
                    "APPLY", "parsetime(\"2023-11-14\", \"%Y-%m-%d\")", "AS", "pt", "APPLY", "timefmt(1700000000, \"%a %b %e %j %I%p %y\")", "AS", "a",
                    "APPLY", "parsetime(\"14/Nov/2023 10:05:07\", \"%d/%b/%Y %H:%M:%S\")", "AS", "b", "APPLY", "timefmt(-1)", "AS", "c", "APPLY", "hour(-5)", "AS", "hn",
                    "LIMIT", "0", "1");
                ExpectFields(rows[0], "T-SAG-15", "t", "2023-11-14T22:13:20Z", "h", "1699999200", "d", "1699920000", "mo", "1698796800", "y", "2023", "dw", "2",
                    "dy", "317", "my", "10", "mi", "1700000100", "pt", "1699920000", "a", "Tue Nov 14 318 10PM 23", "b", "1699956307", "c", "1969-12-31T23:59:59Z", "hn", "(nil)");
            }));
        }

        #endregion

        #region Pipeline

        private static void AddPipelineCases(List<TestCaseDescriptor> cases)
        {
            cases.Add(Fixed("T-SAG-20", "FILTER then SORTBY DESC", () =>
            {
                Check.Equal("200|100", Column(Run("FILTER", "@price > 60", "SORTBY", "2", "@price", "DESC"), "price"), "filter");
            }));
            cases.Add(Fixed("T-SAG-21", "SORTBY with MAX, LIMIT, and LIMIT before SORTBY (one arrange step)", () =>
            {
                Check.Equal("15|50", Column(Run("SORTBY", "2", "@price", "ASC", "MAX", "2"), "price"), "max");
                Check.Equal("15|50|100|200", Column(Run("SORTBY", "2", "@price", "ASC"), "price"), "plain");
                Check.Equal("50|100", Column(Run("SORTBY", "2", "@price", "ASC", "LIMIT", "1", "2"), "price"), "limit");
                Check.Equal("15", Column(Run("LIMIT", "0", "1", "SORTBY", "2", "@price", "ASC"), "price"), "limit first");
                Check.Equal("200|100|50", Column(Run("SORTBY", "4", "@price", "DESC", "@title", "ASC", "MAX", "3"), "price"), "two keys");
            }));
            cases.Add(Fixed("T-SAG-22", "Arrange errors", () =>
            {
                ExpectError("SEARCH_PARSE_ARGS Multiple SORTBY steps are not allowed. Sort multiple fields in a single step", "SORTBY", "1", "@price", "SORTBY", "1", "@price");
                ExpectError("SEARCH_PARSE_ARGS LIMIT requires two arguments", "LIMIT", "0");
            }));
            cases.Add(Fixed("T-SAG-23", "APPLY without AS uses the expression text; %.12g in replies", () =>
            {
                List<AggregateRow> rows = Run("APPLY", "upper(@title)");
                Check.Equal("RUNNING SHOES|RED SHOES|BLUE JACKET|RUNNER MANUAL", Column(rows, "upper(@title)"), "alias");
                rows = Run("APPLY", "@price / 3", "AS", "x", "SORTBY", "2", "@x", "DESC");
                Check.Equal("66.6666666667|33.3333333333|16.6666666667|5", Column(rows, "x"), "x");
            }));
            cases.Add(Fixed("T-SAG-24", "GROUPBY @tags (group order is first-seen; Redis uses hash order)", () =>
            {
                List<AggregateRow> rows = Run("GROUPBY", "1", "@tags", "REDUCE", "COUNT", "0", "REDUCE", "SUM", "1", "@price", "SORTBY", "2", "@tags", "ASC");
                Check.Equal("books|fashion|sport,Shoes|sport,winter", Column(rows, "tags"), "tags");
                Check.Equal("15|50|100|200", Column(rows, "__generated_aliassumprice"), "sum");
                Check.Equal("1|1|1|1", Column(rows, "__generated_aliascount"), "count");
            }));
        }

        #endregion
    }
}
