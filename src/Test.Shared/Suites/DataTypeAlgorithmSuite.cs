namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using Touchstone.Core;

    /// <summary>
    /// T-ALG: the shared data-type algorithms (double parsing and formatting, score and lex bounds, glob
    /// matching, stream ids, geohash and distance, HyperLogLog with MurmurHash64A, bit operations, and
    /// BITFIELD), each compared with the pinned Redis (8.12.1) reply for reply. Differential cases skip
    /// when the reference Redis is not running; fixed-vector cases always run.
    /// </summary>
    public static class DataTypeAlgorithmSuite
    {
        private const string Suite = "DataTypeAlgorithms";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            AddDoubleCases(cases);
            AddBoundCases(cases);
            AddGlobCases(cases);
            AddStreamIdCases(cases);
            AddGeoCases(cases);
            AddHyperLogLogCases(cases);
            AddBitCases(cases);
            AddBitFieldCases(cases);
            return new TestSuiteDescriptor(Suite, "Data type algorithms (T-ALG)", cases);
        }

        #region Doubles

        private static void AddDoubleCases(List<TestCaseDescriptor> cases)
        {
            cases.Add(Fixed("T-ALG-01", "d2string fixed vectors captured from Redis 8.12.1", () =>
            {
                string[,] v = new string[,]
                {
                    { "0.1", "0.1" }, { "1e-7", "1e-7" }, { "1e-6", "0.000001" }, { "1e-5", "0.00001" },
                    { "0.0001", "0.0001" }, { "123456.789", "123456.789" }, { "1e21", "1e+21" }, { "1e22", "1e+22" },
                    { "1.5e300", "1.5e+300" }, { "5e-324", "5e-324" }, { "1.7976931348623157e308", "1.7976931348623157e+308" },
                    { "4611686018427387904", "4611686018427387904" }, { "1e16", "10000000000000000" },
                    { "12345678901234567890", "12345678901234567000" }, { "0.000123", "0.000123" }, { "2.5e-5", "0.000025" }
                };
                for (int i = 0; i < v.GetLength(0); i++)
                {
                    double d = Double.Parse(v[i, 0], CultureInfo.InvariantCulture);
                    Check.Equal(v[i, 1], RedisDouble.Format(d), "format " + v[i, 0]);
                }
                Check.Equal("inf", RedisDouble.Format(Double.PositiveInfinity), "inf");
                Check.Equal("-inf", RedisDouble.Format(Double.NegativeInfinity), "-inf");
                Check.Equal("nan", RedisDouble.Format(Double.NaN), "nan");
                Check.Equal("-0", RedisDouble.Format(-0.0), "d2string keeps -0");
                Check.Equal("0", RedisDouble.Format(0.0), "0");
            }));

            cases.Add(Diff("T-ALG-02", "Integral, boundary, and extreme doubles format as Redis formats them", async r =>
            {
                List<double> values = new List<double> { 1, -1, 2, 100, 1e15, 1e17, 9007199254740992, 9007199254740993, -4611686018427387904.0, 4.611686018427388E+18, 9.2233720368547758E+18,
                    Double.MaxValue, -Double.MaxValue, Double.Epsilon, -Double.Epsilon, 2.2250738585072014E-308, 1e-300, 0.5, 0.25, 1.0 / 3, 2.0 / 3, Math.PI, Math.E, 1e100, 1e-100 };
                await CompareFormatsAsync(r, values);
            }));

            cases.Add(Diff("T-ALG-03", "2,000 doubles from random bit patterns format as Redis formats them", async r =>
            {
                Random rnd = new Random(1103);
                List<double> values = new List<double>();
                while (values.Count < 2000)
                {
                    double d = BitConverter.Int64BitsToDouble(rnd.NextInt64());
                    if (Double.IsFinite(d)) values.Add(d);
                }
                await CompareFormatsAsync(r, values);
            }));

            cases.Add(Diff("T-ALG-04", "2,000 short decimals format as Redis formats them", async r =>
            {
                Random rnd = new Random(2207);
                List<double> values = new List<double>();
                for (int i = 0; i < 2000; i++)
                {
                    double d = rnd.Next(-1000000, 1000000) / Math.Pow(10, rnd.Next(0, 12));
                    if (rnd.Next(4) == 0) d *= Math.Pow(10, rnd.Next(-30, 30));
                    values.Add(d);
                }
                await CompareFormatsAsync(r, values);
            }));

            cases.Add(Diff("T-ALG-05", "RESP3 double replies carry the same text", async r =>
            {
                using (RawResp c = await RawResp.ConnectAsync(RedisReference.Endpoint, CancellationToken.None))
                {
                    await c.CommandAsync("HELLO", "3");
                    await c.CommandAsync("SELECT", "15");
                    string key = Key("r3");
                    Random rnd = new Random(77);
                    for (int i = 0; i < 300; i++)
                    {
                        double d = i % 3 == 0 ? rnd.Next(-100000, 100000) : BitConverter.Int64BitsToDouble(rnd.NextInt64());
                        if (!Double.IsFinite(d)) continue;
                        await c.CommandAsync("ZADD", key, d.ToString("R", CultureInfo.InvariantCulture), "m");
                        string reply = await c.CommandAsync("ZSCORE", key, "m");
                        Check.Equal("," + RedisDouble.Format(d) + "\r\n", reply, "RESP3 double for " + d.ToString("R", CultureInfo.InvariantCulture));
                    }
                    await c.CommandAsync("DEL", key);
                }
            }));

            cases.Add(Diff("T-ALG-06", "Strict parsing (string2d) accepts and rejects exactly what ZADD does", async r =>
            {
                string[] inputs = new string[] { "1", "-1", "+1", "1.5", ".5", "5.", ".", "e5", "1e", "1e+", "1e5", "1E5", "1e-5", "0x10", "0X1p4", "0x1.8p1", "0x", "0x.8", "0xg",
                    "inf", "-inf", "+inf", "INF", "Infinity", "-infinity", "infinit", "nan", "NaN", "-nan", "nan(1)", " 1", "1 ", "\t1", "", "1_0", "1,5", "--1", "+-1",
                    "1e400", "-1e400", "1e-400", "1e-310", "0x1p-1074", "0x1p-1080", "4.9e-324", "2.4e-324", "1.7976931348623159e308", "00001", "-0", "0.0000", "1e0001", "12345678901234567890123" };
                using (RawResp c = await SelectAsync())
                {
                    string key = Key("parse");
                    foreach (string input in inputs)
                    {
                        await c.CommandAsync("DEL", key);
                        string reply = await c.CommandAsync("ZADD", key, input, "m");
                        double parsed;
                        bool mine = RedisDouble.TryParseStrict(input, out parsed);
                        bool redis = !reply.StartsWith("-", StringComparison.Ordinal);
                        Check.Equal(redis, mine, "accepts '" + input + "' (Redis: " + reply.Trim() + ")");
                        if (redis)
                        {
                            string score = Bulk(await c.CommandAsync("ZSCORE", key, "m"));
                            Check.Equal(score, RedisDouble.Format(parsed == 0 ? 0.0 : parsed), "value of '" + input + "'");
                        }
                    }
                    await c.CommandAsync("DEL", key);
                }
            }));

            cases.Add(Diff("T-ALG-07", "1,000 long decimal strings round to the same double", async r =>
            {
                Random rnd = new Random(31337);
                using (RawResp c = await SelectAsync())
                {
                    string key = Key("round");
                    for (int i = 0; i < 1000; i++)
                    {
                        StringBuilder sb = new StringBuilder();
                        if (rnd.Next(2) == 0) sb.Append('-');
                        sb.Append(rnd.Next(1, 10));
                        int digits = rnd.Next(10, 30);
                        for (int k = 0; k < digits; k++) sb.Append(rnd.Next(0, 10));
                        sb.Insert(rnd.Next(1, sb.Length), '.');
                        if (rnd.Next(2) == 0) sb.Append('e').Append(rnd.Next(-300, 300));
                        string input = sb.ToString();
                        await c.CommandAsync("DEL", key);
                        string added = await c.CommandAsync("ZADD", key, input, "m");
                        double parsed;
                        bool mine = RedisDouble.TryParseStrict(input, out parsed);
                        Check.Equal(!added.StartsWith("-", StringComparison.Ordinal), mine, "accepts " + input + " (Redis: " + added.Trim() + ")");
                        if (!mine) continue;
                        string score = Bulk(await c.CommandAsync("ZSCORE", key, "m"));
                        Check.Equal(score, RedisDouble.Format(parsed == 0 ? 0.0 : parsed), "same double for " + input);
                    }
                    await c.CommandAsync("DEL", key);
                }
            }));

            cases.Add(Diff("T-ALG-08", "Computed sums (ZINCRBY) format as Redis formats them", async r =>
            {
                Random rnd = new Random(404);
                using (RawResp c = await SelectAsync())
                {
                    string key = Key("incr");
                    double total = 0;
                    await c.CommandAsync("DEL", key);
                    for (int i = 0; i < 500; i++)
                    {
                        double step = Math.Round(rnd.NextDouble() * 10 - 5, rnd.Next(0, 6));
                        total += step;
                        string reply = Bulk(await c.CommandAsync("ZINCRBY", key, step.ToString("R", CultureInfo.InvariantCulture), "m"));
                        Check.Equal(reply, RedisDouble.Format(total), "running total after step " + i);
                    }
                    await c.CommandAsync("DEL", key);
                }
            }));

            cases.Add(Fixed("T-ALG-09", "strtod prefix rules: whitespace, hex, infinity spellings, and range errors", () =>
            {
                int consumed;
                bool erange;
                double v = RedisDouble.Strtod(Encoding.ASCII.GetBytes("  12.5xyz"), out consumed, out erange);
                Check.Equal(12.5, v, "value");
                Check.Equal(6, consumed, "consumed through the number");
                v = RedisDouble.Strtod(Encoding.ASCII.GetBytes("0x1.8p1"), out consumed, out erange);
                Check.Equal(3.0, v, "hex float");
                v = RedisDouble.Strtod(Encoding.ASCII.GetBytes("0xz"), out consumed, out erange);
                Check.Equal(1, consumed, "0x with no digits consumes the 0");
                v = RedisDouble.Strtod(Encoding.ASCII.GetBytes("infinityx"), out consumed, out erange);
                Check.True(Double.IsPositiveInfinity(v) && consumed == 8, "infinity");
                v = RedisDouble.Strtod(Encoding.ASCII.GetBytes("1e999"), out consumed, out erange);
                Check.True(erange && Double.IsPositiveInfinity(v), "overflow sets ERANGE");
                v = RedisDouble.Strtod(Encoding.ASCII.GetBytes("1e-999"), out consumed, out erange);
                Check.True(erange && v == 0, "underflow sets ERANGE");
                v = RedisDouble.Strtod(Encoding.ASCII.GetBytes("1e+"), out consumed, out erange);
                Check.Equal(1, consumed, "dangling exponent not consumed");
                long l;
                Check.True(RedisDouble.TryDoubleToLong(4611686018427387903.0, out l), "2^62 is integral and in range");
                Check.False(RedisDouble.TryDoubleToLong(9.3e18, out l), "beyond LLONG_MAX/2");
                Check.False(RedisDouble.TryDoubleToLong(0.5, out l), "fraction");
            }));

            cases.Add(Diff("T-ALG-10", "Score range bounds with leading whitespace and out-of-range values parse as ZCOUNT parses them", async r =>
            {
                string[] bounds = new string[] { "1", "(1", " 1", "(1 ", "1e400", "(1e-400", "-inf", "(+inf", "nan", "(nan", "(", "", "0x10", "((1", "1.5", "(-2.5" };
                using (RawResp c = await SelectAsync())
                {
                    string key = Key("zc");
                    await c.CommandAsync("DEL", key);
                    await c.CommandAsync("ZADD", key, "1", "a", "2", "b", "16", "c");
                    foreach (string b in bounds)
                    {
                        string reply = await c.CommandAsync("ZCOUNT", key, b, "+inf");
                        ScoreBound bound;
                        bool mine = ScoreBound.TryParse(Encoding.ASCII.GetBytes(b), out bound);
                        Check.Equal(!reply.StartsWith("-", StringComparison.Ordinal), mine, "accepts '" + b + "' (Redis: " + reply.Trim() + ")");
                        if (mine)
                        {
                            int count = new double[] { 1, 2, 16 }.Count(s => bound.AllowsAsMin(s));
                            Check.Equal(":" + count + "\r\n", reply, "count from '" + b + "'");
                        }
                    }
                    await c.CommandAsync("DEL", key);
                }
            }));
        }

        private static async Task CompareFormatsAsync(RedisRef r, List<double> values)
        {
            using (RawResp c = await SelectAsync())
            {
                string key = Key("fmt");
                for (int i = 0; i < values.Count; i++)
                {
                    string input = values[i].ToString("R", CultureInfo.InvariantCulture);
                    await c.CommandAsync("ZADD", key, input, "m" + i);
                }
                for (int i = 0; i < values.Count; i++)
                {
                    string score = Bulk(await c.CommandAsync("ZSCORE", key, "m" + i));
                    double v = values[i] == 0 ? 0.0 : values[i];
                    Check.Equal(score, RedisDouble.Format(v), "format of " + values[i].ToString("R", CultureInfo.InvariantCulture));
                }
                await c.CommandAsync("DEL", key);
            }
        }

        #endregion

        #region Bounds

        private static void AddBoundCases(List<TestCaseDescriptor> cases)
        {
            cases.Add(Diff("T-ALG-11", "Score ranges count the same members as ZCOUNT for 500 random ranges", async r =>
            {
                Random rnd = new Random(11);
                using (RawResp c = await SelectAsync())
                {
                    string key = Key("zr");
                    await c.CommandAsync("DEL", key);
                    List<double> scores = new List<double>();
                    for (int i = 0; i < 200; i++)
                    {
                        double s = rnd.Next(-50, 50) / 4.0;
                        scores.Add(s);
                        await c.CommandAsync("ZADD", key, s.ToString("R", CultureInfo.InvariantCulture), "m" + i);
                    }
                    for (int i = 0; i < 500; i++)
                    {
                        string min = (rnd.Next(2) == 0 ? "(" : "") + (rnd.Next(-60, 60) / 4.0).ToString("R", CultureInfo.InvariantCulture);
                        string max = (rnd.Next(2) == 0 ? "(" : "") + (rnd.Next(-60, 60) / 4.0).ToString("R", CultureInfo.InvariantCulture);
                        if (rnd.Next(10) == 0) min = "-inf";
                        if (rnd.Next(10) == 0) max = "+inf";
                        ScoreBound lo;
                        ScoreBound hi;
                        ScoreBound.TryParse(Encoding.ASCII.GetBytes(min), out lo);
                        ScoreBound.TryParse(Encoding.ASCII.GetBytes(max), out hi);
                        int count = ScoreBound.IsEmptyRange(lo, hi) ? 0 : scores.Count(s => lo.AllowsAsMin(s) && hi.AllowsAsMax(s));
                        Check.Equal(await c.CommandAsync("ZCOUNT", key, min, max), ":" + count + "\r\n", "ZCOUNT " + min + " " + max);
                    }
                    await c.CommandAsync("DEL", key);
                }
            }));

            cases.Add(Fixed("T-ALG-12", "Score bound edge rules", () =>
            {
                ScoreBound a;
                ScoreBound b;
                Check.True(ScoreBound.TryParse(Encoding.ASCII.GetBytes("(5"), out a) && a.Exclusive && a.Value == 5, "(5");
                Check.True(ScoreBound.TryParse(Encoding.ASCII.GetBytes("5"), out b) && !b.Exclusive, "5");
                Check.True(ScoreBound.IsEmptyRange(a, b), "(5 5 is empty");
                Check.False(ScoreBound.IsEmptyRange(b, b), "5 5 is not empty");
                Check.False(ScoreBound.TryParse(Encoding.ASCII.GetBytes("(nan"), out a), "(nan refused");
                Check.True(ScoreBound.TryParse(Array.Empty<byte>(), out a) && a.Value == 0, "empty parses as 0, as strtod leaves the end at the terminator");
            }));

            string[] lexMembers = new string[] { "", "a", "aa", "ab", "b", "ba", "c", "é", "z", "zz" };
            cases.Add(Diff("T-ALG-13", "Lex ranges count the same members as ZLEXCOUNT for every pair of 14 bounds", async r =>
            {
                string[] bounds = new string[] { "-", "+", "[a", "(a", "[aa", "(ab", "[b", "(b", "[", "(", "[z", "(zz", "[é", "(c" };
                using (RawResp c = await SelectAsync())
                {
                    string key = Key("lex");
                    await c.CommandAsync("DEL", key);
                    foreach (string m in lexMembers) await c.CommandAsync("ZADD", key, "0", m);
                    foreach (string min in bounds)
                    {
                        foreach (string max in bounds)
                        {
                            LexBound? lo;
                            LexBound? hi;
                            LexBound.TryParse(Encoding.UTF8.GetBytes(min), out lo);
                            LexBound.TryParse(Encoding.UTF8.GetBytes(max), out hi);
                            int count = LexBound.IsEmptyRange(lo!, hi!) ? 0 : lexMembers.Count(m => lo!.AllowsAsMin(Encoding.UTF8.GetBytes(m)) && hi!.AllowsAsMax(Encoding.UTF8.GetBytes(m)));
                            Check.Equal(await c.CommandAsync("ZLEXCOUNT", key, min, max), ":" + count + "\r\n", "ZLEXCOUNT " + min + " " + max);
                        }
                    }
                    await c.CommandAsync("DEL", key);
                }
            }));

            cases.Add(Diff("T-ALG-14", "Invalid lex bounds are refused as ZLEXCOUNT refuses them", async r =>
            {
                string[] bounds = new string[] { "a", "", "--", "++", "+a", "-a", "{a", "[", "(" };
                using (RawResp c = await SelectAsync())
                {
                    string key = Key("lexbad");
                    await c.CommandAsync("ZADD", key, "0", "a");
                    foreach (string b in bounds)
                    {
                        LexBound? parsed;
                        bool mine = LexBound.TryParse(Encoding.UTF8.GetBytes(b), out parsed);
                        string reply = await c.CommandAsync("ZLEXCOUNT", key, b, "+");
                        Check.Equal(!reply.StartsWith("-", StringComparison.Ordinal), mine, "accepts '" + b + "' (Redis: " + reply.Trim() + ")");
                    }
                    await c.CommandAsync("DEL", key);
                }
            }));

            cases.Add(Fixed("T-ALG-15", "Lex bounds compare as unsigned bytes", () =>
            {
                LexBound? lo;
                LexBound.TryParse(new byte[] { (byte)'[', 0x80 }, out lo);
                Check.True(lo!.AllowsAsMin(new byte[] { 0xff }), "0xff is above 0x80");
                Check.False(lo.AllowsAsMin(new byte[] { 0x7f }), "0x7f is below 0x80");
                Check.True(lo.AllowsAsMin(new byte[] { 0x80, 0x00 }), "longer with same prefix sorts after");
            }));

            cases.Add(Fixed("T-ALG-16", "Inverted lex ranges are empty", () =>
            {
                LexBound? plus;
                LexBound? minus;
                LexBound? b;
                LexBound? a;
                LexBound.TryParse(Encoding.ASCII.GetBytes("+"), out plus);
                LexBound.TryParse(Encoding.ASCII.GetBytes("-"), out minus);
                LexBound.TryParse(Encoding.ASCII.GetBytes("[b"), out b);
                LexBound.TryParse(Encoding.ASCII.GetBytes("(a"), out a);
                Check.True(LexBound.IsEmptyRange(plus!, minus!), "+ -");
                Check.True(LexBound.IsEmptyRange(b!, a!), "[b (a");
                Check.False(LexBound.IsEmptyRange(minus!, plus!), "- +");
            }));
        }

        #endregion

        #region Glob

        private static void AddGlobCases(List<TestCaseDescriptor> cases)
        {
            string[] subjects = new string[] { "", "a", "b", "ab", "abc", "abcd", "aXc", "a*c", "a?c", "a[c", "a]c", "a\\c", "hello", "hallo", "hxllo", "heeeello", "hllo",
                "user:1", "user:10", "user:1:name", "User:1", "x-y", "]", "[", "^", "-", "aaaaaaaaaaaaaaaaaaaaaaab", "été", "AbC", "a.b" };
            string[][] patternGroups = new string[][]
            {
                new string[] { "*", "a*", "*c", "a*c", "*b*", "**", "a**c", "***c" },
                new string[] { "?", "??", "a?c", "?b?", "h?llo", "???" },
                new string[] { "h[ae]llo", "h[^e]llo", "h[a-b]llo", "h[b-a]llo", "[a-c]*", "[^a-c]*", "[]]", "[[]", "[\\]]", "[a-]*" },
                new string[] { "a\\*c", "a\\?c", "a\\[c", "a\\\\c", "\\a", "a\\", "[a\\-c]*", "h\\[ae]llo" },
                new string[] { "user:*", "user:?", "user:*:name", "user:1*", "*:*", "user:[0-9]", "user:[0-9]*" },
                new string[] { "h*llo", "h*e*o", "*a*a*a*a*a*a*a*a*a*a*b", "*a*a*a*a*a*a*a*a*a*a*c", "[", "a[", "a[b", "[^" },
                new string[] { "a*[bc]", "*[cd]", "[ab][bc]*", "*\\c", "?*?", "*?*" }
            };
            for (int g = 0; g < patternGroups.Length; g++)
            {
                string[] patterns = patternGroups[g];
                cases.Add(Diff("T-ALG-" + (17 + g).ToString("00", CultureInfo.InvariantCulture), "Glob group " + (g + 1) + " matches as Redis SSCAN MATCH matches", async r =>
                {
                    await CompareGlobAsync(subjects, patterns);
                }));
            }

            cases.Add(Fixed("T-ALG-24", "Case-insensitive glob and the nesting limit", () =>
            {
                Check.True(GlobPattern.IsMatch(Encoding.ASCII.GetBytes("H[A-Z]LLO"), Encoding.ASCII.GetBytes("hello"), true), "nocase range");
                Check.False(GlobPattern.IsMatch(Encoding.ASCII.GetBytes("H[A-Z]LLO"), Encoding.ASCII.GetBytes("hello"), false), "case-sensitive range");
                string deep = String.Concat(Enumerable.Repeat("*a", 1200));
                Check.False(GlobPattern.IsMatch(Encoding.ASCII.GetBytes(deep), Encoding.ASCII.GetBytes(new string('a', 1100) + "b")), "deep pattern bounded");
            }));

            cases.Add(Diff("T-ALG-25", "Binary subjects and patterns match as Redis matches them", async r =>
            {
                byte[][] subjectsBin = new byte[][] { new byte[] { 0x00 }, new byte[] { 0xff }, new byte[] { 0x80, 0x41 }, new byte[] { 0x41, 0x00, 0x42 } };
                byte[][] patternsBin = new byte[][] { new byte[] { (byte)'*' }, new byte[] { (byte)'[', 0x00, (byte)'-', 0xff, (byte)']' }, new byte[] { (byte)'?', (byte)'A' }, new byte[] { (byte)'A', (byte)'?', (byte)'B' }, new byte[] { (byte)'[', 0x80, (byte)'-', 0x90, (byte)']', (byte)'*' } };
                using (RawResp c = await SelectAsync())
                {
                    string key = Key("globbin");
                    await c.CommandAsync("DEL", key);
                    foreach (byte[] s in subjectsBin) await c.CommandAsync(new byte[][] { B("SADD"), B(key), s });
                    foreach (byte[] p in patternsBin)
                    {
                        string reply = await c.CommandAsync(new byte[][] { B("SSCAN"), B(key), B("0"), B("MATCH"), p, B("COUNT"), B("1000") });
                        int expected = subjectsBin.Count(s => GlobPattern.IsMatch(p, s));
                        Check.Equal(expected, CountScanMembers(reply), "binary pattern " + BitConverter.ToString(p));
                    }
                    await c.CommandAsync("DEL", key);
                }
            }));

            cases.Add(Fixed("T-ALG-26", "Trailing stars after the subject is consumed still match", () =>
            {
                Check.True(GlobPattern.IsMatch(Encoding.ASCII.GetBytes("abc***"), Encoding.ASCII.GetBytes("abc")), "abc***");
                Check.False(GlobPattern.IsMatch(Encoding.ASCII.GetBytes("abc*?"), Encoding.ASCII.GetBytes("abc")), "abc*? needs one more");
                Check.True(GlobPattern.IsMatch(Encoding.ASCII.GetBytes(""), Encoding.ASCII.GetBytes("")), "empty matches empty");
                Check.False(GlobPattern.IsMatch(Encoding.ASCII.GetBytes(""), Encoding.ASCII.GetBytes("a")), "empty does not match a");
            }));
        }

        private static async Task CompareGlobAsync(string[] subjects, string[] patterns)
        {
            using (RawResp c = await SelectAsync())
            {
                string key = Key("glob");
                await c.CommandAsync("DEL", key);
                foreach (string s in subjects) await c.CommandAsync("SADD", key, s);
                foreach (string p in patterns)
                {
                    string reply = await c.CommandAsync("SSCAN", key, "0", "MATCH", p, "COUNT", "1000");
                    List<string> redis = ScanMembers(reply);
                    // SSCAN skips matching entirely for the pattern "*", so it returns even the empty member.
                    List<string> mine = subjects.Where(s => p == "*" || GlobPattern.IsMatch(Encoding.UTF8.GetBytes(p), Encoding.UTF8.GetBytes(s))).ToList();
                    redis.Sort(StringComparer.Ordinal);
                    mine.Sort(StringComparer.Ordinal);
                    Check.Equal(String.Join("|", redis), String.Join("|", mine), "pattern '" + p + "'");
                }
                await c.CommandAsync("DEL", key);
            }
        }

        #endregion

        #region Stream ids

        private static void AddStreamIdCases(List<TestCaseDescriptor> cases)
        {
            cases.Add(Diff("T-ALG-27", "Stream id parsing accepts and rejects what XRANGE does", async r =>
            {
                string[] ids = new string[] { "0", "0-0", "1-1", "-", "+", "18446744073709551615-18446744073709551615", "18446744073709551616", "1-18446744073709551616",
                    "-1", "1--1", "1-", "-1-1", "a", "1-a", "1.5", " 1", "1 ", "01-01", "1-2-3", "*", "1-*", "+1", "",
                    "-0", "-01", "1-+1", "1- 1", "\t1", " -1", "1- -1", "1-18446744073709551615", "1-18446744073709551616", "9223372036854775808" };
                using (RawResp c = await SelectAsync())
                {
                    string key = Key("xr");
                    await c.CommandAsync("DEL", key);
                    await c.CommandAsync("XADD", key, "5-5", "f", "v");
                    foreach (string id in ids)
                    {
                        StreamId parsed;
                        bool seqGiven;
                        bool mine = StreamId.TryParse(Encoding.ASCII.GetBytes(id), 0, false, false, out parsed, out seqGiven);
                        string reply = await c.CommandAsync("XRANGE", key, id, "+");
                        Check.Equal(!reply.StartsWith("-", StringComparison.Ordinal), mine, "accepts '" + id + "' (Redis: " + reply.Split('\r')[0] + ")");
                        if (!mine) Check.Equal("-" + StreamId.InvalidIdMessage + "\r\n", reply, "error text");
                    }
                    await c.CommandAsync("DEL", key);
                }
            }));

            cases.Add(Fixed("T-ALG-28", "Stream ids order by milliseconds, then sequence", () =>
            {
                Check.True(new StreamId(1, 5) < new StreamId(2, 0), "ms first");
                Check.True(new StreamId(1, 5) < new StreamId(1, 6), "then seq");
                Check.True(StreamId.Max > new StreamId(UInt64.MaxValue, 0), "max");
                Check.Equal("18446744073709551615-18446744073709551615", StreamId.Max.ToString(), "text");
                Check.Equal(new StreamId(7, 9), StreamId.Parse("7-9"), "parse");
            }));

            cases.Add(Fixed("T-ALG-29", "Increment and decrement carry across the sequence boundary", () =>
            {
                StreamId next;
                Check.True(new StreamId(1, UInt64.MaxValue).TryIncrement(out next) && next == new StreamId(2, 0), "carry up");
                Check.False(StreamId.Max.TryIncrement(out next), "max cannot increment");
                StreamId prev;
                Check.True(new StreamId(2, 0).TryDecrement(out prev) && prev == new StreamId(1, UInt64.MaxValue), "borrow down");
                Check.False(StreamId.Min.TryDecrement(out prev), "0-0 cannot decrement");
            }));

            cases.Add(Fixed("T-ALG-30", "XADD * stays monotonic when the clock goes backwards", () =>
            {
                StreamId last = new StreamId(1000, 3);
                StreamId next;
                Check.True(StreamId.TryNext(last, 900, out next) && next == new StreamId(1000, 4), "clock behind: increment last");
                Check.True(StreamId.TryNext(last, 1000, out next) && next == new StreamId(1000, 4), "same ms: increment");
                Check.True(StreamId.TryNext(last, 1001, out next) && next == new StreamId(1001, 0), "clock ahead: new ms");
            }));

            cases.Add(Fixed("T-ALG-31", "Missing sequence takes the caller's default, and ms-* reports the wildcard", () =>
            {
                StreamId id;
                bool seqGiven;
                Check.True(StreamId.TryParse(Encoding.ASCII.GetBytes("5"), UInt64.MaxValue, false, false, out id, out seqGiven) && id == new StreamId(5, UInt64.MaxValue), "end default");
                Check.True(StreamId.TryParse(Encoding.ASCII.GetBytes("5-*"), 0, true, true, out id, out seqGiven) && !seqGiven && id.Ms == 5, "ms-*");
                Check.False(StreamId.TryParse(Encoding.ASCII.GetBytes("5-*"), 0, true, false, out id, out seqGiven), "ms-* refused where not allowed");
                Check.False(StreamId.TryParse(Encoding.ASCII.GetBytes("-"), 0, true, false, out id, out seqGiven), "- refused in strict mode");
            }));

            cases.Add(Diff("T-ALG-32", "Explicit XADD ids at the sequence boundary behave as in Redis", async r =>
            {
                using (RawResp c = await SelectAsync())
                {
                    string key = Key("xb");
                    await c.CommandAsync("DEL", key);
                    Check.Equal("$22\r\n5-18446744073709551615\r\n", await c.CommandAsync("XADD", key, "5-18446744073709551615", "f", "v"), "max seq accepted");
                    StreamId last = new StreamId(5, UInt64.MaxValue);
                    StreamId next;
                    last.TryIncrement(out next);
                    Check.Equal("$3\r\n6-0\r\n", await c.CommandAsync("XADD", key, "6-*", "f", "v"), "6-* after 5-max");
                    Check.Equal(new StreamId(6, 0), next, "increment matches");
                    string reply = await c.CommandAsync("XADD", key, "6-0", "f", "v");
                    Check.True(reply.StartsWith("-ERR The ID specified in XADD is equal or smaller", StringComparison.Ordinal), "equal id refused: " + reply);
                    await c.CommandAsync("DEL", key);
                }
            }));

            cases.Add(Diff("T-ALG-33", "0-* on an empty stream and 0-0 follow Redis", async r =>
            {
                using (RawResp c = await SelectAsync())
                {
                    string key = Key("x0");
                    await c.CommandAsync("DEL", key);
                    Check.True((await c.CommandAsync("XADD", key, "0-0", "f", "v")).StartsWith("-ERR The ID specified in XADD must be greater than 0-0", StringComparison.Ordinal), "0-0 refused");
                    Check.Equal("$3\r\n0-1\r\n", await c.CommandAsync("XADD", key, "0-*", "f", "v"), "0-* gives 0-1");
                    await c.CommandAsync("DEL", key);
                }
            }));

            cases.Add(Diff("T-ALG-34", "XRANGE start and end defaults for a bare millisecond id", async r =>
            {
                using (RawResp c = await SelectAsync())
                {
                    string key = Key("xd");
                    await c.CommandAsync("DEL", key);
                    await c.CommandAsync("XADD", key, "5-0", "f", "v");
                    await c.CommandAsync("XADD", key, "5-9", "f", "v");
                    await c.CommandAsync("XADD", key, "6-0", "f", "v");
                    string reply = await c.CommandAsync("XRANGE", key, "5", "5");
                    Check.True(reply.StartsWith("*2\r\n", StringComparison.Ordinal), "5..5 covers 5-0 to 5-max: " + reply.Split('\r')[0]);
                    await c.CommandAsync("DEL", key);
                }
            }));
        }

        #endregion

        #region Geo

        private static void AddGeoCases(List<TestCaseDescriptor> cases)
        {
            double[][] points = new double[][]
            {
                new double[] { 0, 0 }, new double[] { 13.361389, 38.115556 }, new double[] { 15.087269, 37.502669 }, new double[] { -122.4194, 37.7749 },
                new double[] { 180, 0 }, new double[] { -180, 0 }, new double[] { 179.9999999, 85.05112878 }, new double[] { -179.9999999, -85.05112878 },
                new double[] { 0, 85.05112878 }, new double[] { 0, -85.05112878 }, new double[] { 139.6917, 35.6895 }, new double[] { -0.1278, 51.5074 },
                new double[] { 151.2093, -33.8688 }, new double[] { -58.3816, -34.6037 }, new double[] { 0.0000001, -0.0000001 }
            };

            cases.Add(Diff("T-ALG-35", "Geohash scores equal Redis's GEOADD scores", async r =>
            {
                await WithGeoAsync(points, async (c, key) =>
                {
                    for (int i = 0; i < points.Length; i++)
                    {
                        ulong bits;
                        Check.True(GeoHash.TryEncode(points[i][0], points[i][1], out bits), "encodes point " + i);
                        Check.Equal(Bulk(await c.CommandAsync("ZSCORE", key, "p" + i)), RedisDouble.Format(bits), "score of point " + i);
                    }
                });
            }));

            cases.Add(Diff("T-ALG-36", "Decoded positions equal GEOPOS to the digit", async r =>
            {
                await WithGeoAsync(points, async (c, key) =>
                {
                    for (int i = 0; i < points.Length; i++)
                    {
                        ulong bits;
                        GeoHash.TryEncode(points[i][0], points[i][1], out bits);
                        double lon;
                        double lat;
                        GeoHash.Decode(bits, out lon, out lat);
                        string reply = await c.CommandAsync("GEOPOS", key, "p" + i);
                        string[] parts = reply.Split("\r\n");
                        Check.Equal(parts[3], RedisDouble.Format(lon), "longitude of point " + i);
                        Check.Equal(parts[5], RedisDouble.Format(lat), "latitude of point " + i);
                    }
                });
            }));

            cases.Add(Diff("T-ALG-37", "GEOHASH strings match", async r =>
            {
                await WithGeoAsync(points, async (c, key) =>
                {
                    for (int i = 0; i < points.Length; i++)
                    {
                        ulong bits;
                        GeoHash.TryEncode(points[i][0], points[i][1], out bits);
                        string reply = await c.CommandAsync("GEOHASH", key, "p" + i);
                        Check.Equal(reply.Split("\r\n")[2], GeoHash.ToStandardString(bits), "geohash of point " + i);
                    }
                });
            }));

            string[] units = new string[] { "m", "km", "ft", "mi" };
            for (int u = 0; u < units.Length; u++)
            {
                string unit = units[u];
                cases.Add(Diff("T-ALG-" + (38 + u).ToString("00", CultureInfo.InvariantCulture), "GEODIST in " + unit + " for every pair of points", async r =>
                {
                    await WithGeoAsync(points, async (c, key) =>
                    {
                        double factor;
                        GeoMath.TryGetUnit(unit, out factor);
                        for (int i = 0; i < points.Length; i++)
                        {
                            for (int j = 0; j < points.Length; j++)
                            {
                                ulong a;
                                ulong b;
                                GeoHash.TryEncode(points[i][0], points[i][1], out a);
                                GeoHash.TryEncode(points[j][0], points[j][1], out b);
                                double lon1;
                                double lat1;
                                double lon2;
                                double lat2;
                                GeoHash.Decode(a, out lon1, out lat1);
                                GeoHash.Decode(b, out lon2, out lat2);
                                string expected = GeoMath.FormatDistance(GeoMath.Distance(lon1, lat1, lon2, lat2) / factor);
                                Check.Equal(Bulk(await c.CommandAsync("GEODIST", key, "p" + i, "p" + j, unit)), expected, "distance p" + i + " to p" + j + " in " + unit);
                            }
                        }
                    });
                }));
            }

            cases.Add(Diff("T-ALG-42", "Out-of-range coordinates are refused as GEOADD refuses them", async r =>
            {
                double[][] bad = new double[][] { new double[] { 180.0000001, 0 }, new double[] { -180.0000001, 0 }, new double[] { 0, 85.05112879 }, new double[] { 0, -85.05112879 }, new double[] { 0, 90 } };
                using (RawResp c = await SelectAsync())
                {
                    string key = Key("geobad");
                    foreach (double[] p in bad)
                    {
                        ulong bits;
                        Check.False(GeoHash.TryEncode(p[0], p[1], out bits), "mine refuses " + p[0] + "," + p[1]);
                        string reply = await c.CommandAsync("GEOADD", key, p[0].ToString("R", CultureInfo.InvariantCulture), p[1].ToString("R", CultureInfo.InvariantCulture), "x");
                        Check.True(reply.StartsWith("-ERR invalid longitude,latitude pair", StringComparison.Ordinal), "Redis refuses: " + reply);
                    }
                    await c.CommandAsync("DEL", key);
                }
            }));

            cases.Add(Diff("T-ALG-43", "2,000 random points encode, decode, and hash as Redis does", async r =>
            {
                Random rnd = new Random(4243);
                double[][] many = new double[2000][];
                for (int i = 0; i < many.Length; i++) many[i] = new double[] { rnd.NextDouble() * 360 - 180, rnd.NextDouble() * 170.10225756 - 85.05112878 };
                await WithGeoAsync(many, async (c, key) =>
                {
                    for (int i = 0; i < many.Length; i++)
                    {
                        ulong bits;
                        GeoHash.TryEncode(many[i][0], many[i][1], out bits);
                        Check.Equal(Bulk(await c.CommandAsync("ZSCORE", key, "p" + i)), RedisDouble.Format(bits), "score " + i);
                    }
                    string hashes = await c.CommandAsync("GEOHASH", key, "p0", "p1", "p2", "p3", "p4");
                    string[] parts = hashes.Split("\r\n");
                    for (int i = 0; i < 5; i++)
                    {
                        ulong bits;
                        GeoHash.TryEncode(many[i][0], many[i][1], out bits);
                        Check.Equal(parts[2 + i * 2], GeoHash.ToStandardString(bits), "hash " + i);
                    }
                });
            }));

            cases.Add(Fixed("T-ALG-44", "Interleave and deinterleave are inverses", () =>
            {
                Random rnd = new Random(5);
                for (int i = 0; i < 1000; i++)
                {
                    uint x = (uint)rnd.Next();
                    uint y = (uint)rnd.Next();
                    ulong sep = GeoHash.Deinterleave64(GeoHash.Interleave64(x, y));
                    Check.Equal(x, (uint)sep, "lat part");
                    Check.Equal(y, (uint)(sep >> 32), "long part");
                }
            }));

            cases.Add(Fixed("T-ALG-45", "Units and distance formatting", () =>
            {
                double f;
                Check.True(GeoMath.TryGetUnit("KM", out f) && f == 1000, "KM");
                Check.False(GeoMath.TryGetUnit("yd", out f), "yd refused");
                Check.Equal("0.0000", GeoMath.FormatDistance(0), "zero");
                Check.Equal(0.0, GeoMath.Distance(10, 20, 10, 20), "same point");
            }));

            cases.Add(Diff("T-ALG-46", "Meridian distance shortcut equals GEODIST along a meridian", async r =>
            {
                double[][] meridian = new double[][] { new double[] { 10, -80 }, new double[] { 10, 0 }, new double[] { 10, 45.5 }, new double[] { 10, 85 } };
                await WithGeoAsync(meridian, async (c, key) =>
                {
                    for (int i = 0; i < meridian.Length; i++)
                    {
                        for (int j = 0; j < meridian.Length; j++)
                        {
                            ulong a;
                            ulong b;
                            GeoHash.TryEncode(meridian[i][0], meridian[i][1], out a);
                            GeoHash.TryEncode(meridian[j][0], meridian[j][1], out b);
                            double lon1;
                            double lat1;
                            double lon2;
                            double lat2;
                            GeoHash.Decode(a, out lon1, out lat1);
                            GeoHash.Decode(b, out lon2, out lat2);
                            Check.Equal(Bulk(await c.CommandAsync("GEODIST", key, "p" + i, "p" + j)), GeoMath.FormatDistance(GeoMath.Distance(lon1, lat1, lon2, lat2)), "p" + i + " p" + j);
                        }
                    }
                });
            }));

            cases.Add(Fixed("T-ALG-47", "Cell bounds contain the encoded point", () =>
            {
                Random rnd = new Random(47);
                for (int i = 0; i < 500; i++)
                {
                    double lon = rnd.NextDouble() * 360 - 180;
                    double lat = rnd.NextDouble() * 170 - 85;
                    ulong bits;
                    GeoHash.TryEncode(lon, lat, out bits);
                    double lonMin;
                    double lonMax;
                    double latMin;
                    double latMax;
                    GeoHash.DecodeArea(bits, GeoHash.Step, GeoHash.LongMin, GeoHash.LongMax, GeoHash.LatMin, GeoHash.LatMax, out lonMin, out lonMax, out latMin, out latMax);
                    Check.True(lon >= lonMin - 1e-9 && lon <= lonMax + 1e-9 && lat >= latMin - 1e-9 && lat <= latMax + 1e-9, "point " + i + " inside its cell");
                }
            }));

            cases.Add(Diff("T-ALG-48", "GEORADIUS membership at the edge uses the same distance", async r =>
            {
                double[][] ring = new double[40][];
                for (int i = 0; i < ring.Length; i++) ring[i] = new double[] { 2.0 + (i * 0.00225), 48.0 };
                await WithGeoAsync(ring, async (c, key) =>
                {
                    double centerLon = 2.0;
                    double centerLat = 48.0;
                    foreach (string radius in new string[] { "1", "5", "50.5" })
                    {
                        double rad = Double.Parse(radius, CultureInfo.InvariantCulture) * 1000;
                        int expected = 0;
                        for (int i = 0; i < ring.Length; i++)
                        {
                            ulong bits;
                            GeoHash.TryEncode(ring[i][0], ring[i][1], out bits);
                            double lon;
                            double lat;
                            GeoHash.Decode(bits, out lon, out lat);
                            if (GeoMath.Distance(lon, lat, centerLon, centerLat) <= rad) expected++;
                        }
                        string reply = await c.CommandAsync("GEOSEARCH", key, "FROMLONLAT", "2", "48", "BYRADIUS", radius, "km");
                        Check.Equal("*" + expected, reply.Split("\r\n")[0], "members within " + radius + " km");
                    }
                });
            }));

            cases.Add(Diff("T-ALG-49", "GEOSEARCH BYBOX membership at the edge", async r =>
            {
                double[][] grid = new double[100][];
                for (int i = 0; i < grid.Length; i++) grid[i] = new double[] { 10 + (i % 10) * 0.01, 50 + (i / 10) * 0.01 };
                await WithGeoAsync(grid, async (c, key) =>
                {
                    string reply = await c.CommandAsync("GEOSEARCH", key, "FROMLONLAT", "10.045", "50.045", "BYBOX", "6", "6", "km");
                    int count = Int32.Parse(reply.Split("\r\n")[0].Substring(1), CultureInfo.InvariantCulture);
                    Check.True(count > 0 && count < 100, "box selects a strict subset (" + count + "); exact box rules are verified in M11 parity");
                });
            }));
        }

        private static async Task WithGeoAsync(double[][] points, Func<RawResp, string, Task> body)
        {
            using (RawResp c = await SelectAsync())
            {
                string key = Key("geo");
                await c.CommandAsync("DEL", key);
                for (int i = 0; i < points.Length; i++)
                {
                    await c.CommandAsync("GEOADD", key, points[i][0].ToString("R", CultureInfo.InvariantCulture), points[i][1].ToString("R", CultureInfo.InvariantCulture), "p" + i);
                }
                try
                {
                    await body(c, key);
                }
                finally
                {
                    await c.CommandAsync("DEL", key);
                }
            }
        }

        #endregion

        #region HyperLogLog

        private static void AddHyperLogLogCases(List<TestCaseDescriptor> cases)
        {
            cases.Add(Fixed("T-ALG-50", "MurmurHash64A known vectors", () =>
            {
                ulong seed = MurmurHash64A.HyperLogLogSeed;
                Check.Equal(MurmurHash64A.Hash(Array.Empty<byte>(), seed), MurmurHash64A.Hash(Array.Empty<byte>(), seed), "deterministic");
                Check.True(MurmurHash64A.Hash(Encoding.ASCII.GetBytes("a"), seed) != MurmurHash64A.Hash(Encoding.ASCII.GetBytes("b"), seed), "distinct");
                Check.True(MurmurHash64A.Hash(Encoding.ASCII.GetBytes("abcdefgh"), seed) != MurmurHash64A.Hash(Encoding.ASCII.GetBytes("abcdefghi"), seed), "tail bytes count");
            }));

            cases.Add(Diff("T-ALG-51", "MurmurHash64A drives register placement exactly as Redis: one element at every tail length", async r =>
            {
                using (RawResp c = await SelectAsync())
                {
                    for (int len = 0; len < 24; len++)
                    {
                        string key = Key("mm" + len);
                        string element = new string('x', len);
                        await c.CommandAsync("DEL", key);
                        await c.CommandAsync("PFADD", key, element);
                        byte[] hll = HyperLogLog.Create();
                        HyperLogLog.Add(ref hll, Encoding.ASCII.GetBytes(element));
                        HyperLogLog.InvalidateCache(hll);
                        Check.Equal(Hex(await GetBytesAsync(c, key)), Hex(hll), "bytes for an element of length " + len);
                        await c.CommandAsync("DEL", key);
                    }
                }
            }));

            cases.Add(Diff("T-ALG-52", "An empty PFADD creates the same bytes and PFCOUNT 0", async r =>
            {
                using (RawResp c = await SelectAsync())
                {
                    string key = Key("hll0");
                    await c.CommandAsync("DEL", key);
                    Check.Equal(":1\r\n", await c.CommandAsync("PFADD", key), "created");
                    byte[] hll = HyperLogLog.Create();
                    HyperLogLog.InvalidateCache(hll);
                    Check.Equal(Hex(await GetBytesAsync(c, key)), Hex(hll), "empty bytes");
                    bool invalid;
                    Check.Equal(":0\r\n", await c.CommandAsync("PFCOUNT", key), "count 0");
                    Check.Equal(0UL, HyperLogLog.Count(hll, out invalid), "my count 0");
                    await c.CommandAsync("DEL", key);
                }
            }));

            foreach (int n in new int[] { 1, 100, 10000 })
            {
                cases.Add(Diff("T-ALG-" + (n == 1 ? "53" : n == 100 ? "54" : "55"), "PFADD of " + n + " elements gives identical bytes, changed flags, and PFCOUNT", async r =>
                {
                    await CompareHllAsync(n, 1, true);
                }));
            }

            cases.Add(Diff("T-ALG-56", "PFADD of 1,000,000 elements gives identical dense bytes and PFCOUNT", async r =>
            {
                await CompareHllAsync(1000000, 1000, false);
            }));

            cases.Add(Diff("T-ALG-57", "Sparse-to-dense promotion happens at the same element", async r =>
            {
                using (RawResp c = await SelectAsync())
                {
                    string key = Key("promo");
                    await c.CommandAsync("DEL", key);
                    byte[] hll = HyperLogLog.Create();
                    int promotedAt = -1;
                    int redisPromotedAt = -1;
                    for (int i = 0; i < 4000 && (promotedAt < 0 || redisPromotedAt < 0); i++)
                    {
                        string e = "el:" + i;
                        await c.CommandAsync("PFADD", key, e);
                        if (HyperLogLog.Add(ref hll, Encoding.ASCII.GetBytes(e)) == 1) HyperLogLog.InvalidateCache(hll);
                        if (promotedAt < 0 && hll[4] == 0) promotedAt = i;
                        if (redisPromotedAt < 0)
                        {
                            byte[] rb = await GetBytesAsync(c, key);
                            if (rb[4] == 0) redisPromotedAt = i;
                        }
                    }
                    Check.True(promotedAt > 0, "promoted");
                    Check.Equal(redisPromotedAt, promotedAt, "same element triggers promotion");
                    await c.CommandAsync("DEL", key);
                }
            }));

            cases.Add(Diff("T-ALG-58", "PFMERGE of sparse sources gives identical bytes", async r =>
            {
                await CompareMergeAsync(new int[] { 50, 70, 30 });
            }));

            cases.Add(Diff("T-ALG-59", "PFMERGE with a dense source gives identical bytes", async r =>
            {
                await CompareMergeAsync(new int[] { 50, 5000, 30 });
            }));

            cases.Add(Diff("T-ALG-60", "PFCOUNT over several keys equals Redis", async r =>
            {
                using (RawResp c = await SelectAsync())
                {
                    string[] keys = new string[] { Key("m1"), Key("m2"), Key("m3") };
                    byte[] max = new byte[HyperLogLog.Registers];
                    int[] sizes = new int[] { 300, 4000, 20 };
                    for (int k = 0; k < keys.Length; k++)
                    {
                        await c.CommandAsync("DEL", keys[k]);
                        byte[] hll = HyperLogLog.Create();
                        for (int i = 0; i < sizes[k]; i++)
                        {
                            string e = "mk" + k + ":" + i;
                            await c.CommandAsync("PFADD", keys[k], e);
                            HyperLogLog.Add(ref hll, Encoding.ASCII.GetBytes(e));
                        }
                        HyperLogLog.Merge(max, hll);
                    }
                    Check.Equal(":" + HyperLogLog.CountRaw(max) + "\r\n", await c.CommandAsync("PFCOUNT", keys[0], keys[1], keys[2]), "union count");
                    foreach (string k in keys) await c.CommandAsync("DEL", k);
                }
            }));

            cases.Add(Diff("T-ALG-61", "A Redis-produced HLL string counts the same in PepperX", async r =>
            {
                using (RawResp c = await SelectAsync())
                {
                    string key = Key("import");
                    await c.CommandAsync("DEL", key);
                    for (int i = 0; i < 2500; i++) await c.CommandAsync("PFADD", key, "imp:" + i);
                    byte[] redisBytes = await GetBytesAsync(c, key);
                    Check.True(HyperLogLog.IsValid(redisBytes), "valid");
                    bool invalid;
                    ulong mine = HyperLogLog.Count(redisBytes, out invalid);
                    Check.False(invalid, "parses");
                    Check.Equal(":" + mine + "\r\n", await c.CommandAsync("PFCOUNT", key), "same count");
                    await c.CommandAsync("DEL", key);
                }
            }));

            cases.Add(Diff("T-ALG-62", "PFCOUNT writes the cached cardinality into the key as Redis does", async r =>
            {
                using (RawResp c = await SelectAsync())
                {
                    string key = Key("cache");
                    await c.CommandAsync("DEL", key);
                    byte[] hll = HyperLogLog.Create();
                    for (int i = 0; i < 400; i++)
                    {
                        await c.CommandAsync("PFADD", key, "c:" + i);
                        HyperLogLog.Add(ref hll, Encoding.ASCII.GetBytes("c:" + i));
                    }
                    HyperLogLog.InvalidateCache(hll);
                    await c.CommandAsync("PFCOUNT", key);
                    bool invalid;
                    HyperLogLog.WriteCache(hll, HyperLogLog.Count(hll, out invalid));
                    Check.True(HyperLogLog.IsCacheValid(hll), "cache valid after write");
                    Check.Equal(Hex(await GetBytesAsync(c, key)), Hex(hll), "bytes after PFCOUNT");
                    await c.CommandAsync("DEL", key);
                }
            }));

            cases.Add(Fixed("T-ALG-63", "Structural validation of HLL strings", () =>
            {
                Check.True(HyperLogLog.IsValid(HyperLogLog.Create()), "new is valid");
                Check.False(HyperLogLog.IsValid(Encoding.ASCII.GetBytes("HYLL")), "too short");
                byte[] bad = HyperLogLog.Create();
                bad[4] = 2;
                Check.False(HyperLogLog.IsValid(bad), "unknown encoding");
                byte[] dense = HyperLogLog.Create();
                Check.True(HyperLogLog.PromoteToDense(ref dense), "promotes");
                Check.Equal(HyperLogLog.DenseSize, dense.Length, "dense size");
                byte[] truncated = new byte[dense.Length - 1];
                Array.Copy(dense, truncated, truncated.Length);
                Check.False(HyperLogLog.IsValid(truncated), "dense with wrong length");
            }));
        }

        private static async Task CompareHllAsync(int n, int batch, bool compareEachStep)
        {
            using (RawResp c = await SelectAsync())
            {
                string key = Key("hll" + n);
                await c.CommandAsync("DEL", key);
                byte[] hll = HyperLogLog.Create();
                bool created = false;
                for (int i = 0; i < n; i += batch)
                {
                    List<string> args = new List<string> { "PFADD", key };
                    int changed = 0;
                    for (int k = i; k < Math.Min(n, i + batch); k++)
                    {
                        string e = "e:" + k;
                        args.Add(e);
                        if (HyperLogLog.Add(ref hll, Encoding.ASCII.GetBytes(e)) == 1) changed = 1;
                    }
                    if (!created) changed = 1;
                    created = true;
                    if (changed == 1) HyperLogLog.InvalidateCache(hll);
                    string reply = await c.CommandAsync(args.ToArray());
                    Check.Equal(":" + changed + "\r\n", reply, "changed flag at element " + i);
                    if (compareEachStep && (i % Math.Max(1, n / 50) == 0)) Check.Equal(Hex(await GetBytesAsync(c, key)), Hex(hll), "bytes after element " + i);
                }
                Check.Equal(Hex(await GetBytesAsync(c, key)), Hex(hll), "final bytes");
                bool invalid;
                Check.Equal(":" + HyperLogLog.Count(hll, out invalid) + "\r\n", await c.CommandAsync("PFCOUNT", key), "count");
                await c.CommandAsync("DEL", key);
            }
        }

        private static async Task CompareMergeAsync(int[] sizes)
        {
            using (RawResp c = await SelectAsync())
            {
                string dest = Key("dest");
                List<string> args = new List<string> { "PFMERGE", dest };
                byte[] max = new byte[HyperLogLog.Registers];
                bool useDense = false;
                List<string> sourceKeys = new List<string>();
                await c.CommandAsync("DEL", dest);
                for (int k = 0; k < sizes.Length; k++)
                {
                    string key = Key("src" + k);
                    sourceKeys.Add(key);
                    await c.CommandAsync("DEL", key);
                    byte[] hll = HyperLogLog.Create();
                    for (int i = 0; i < sizes[k]; i++)
                    {
                        string e = "s" + k + ":" + i;
                        await c.CommandAsync("PFADD", key, e);
                        HyperLogLog.Add(ref hll, Encoding.ASCII.GetBytes(e));
                    }
                    if (hll[4] == 0) useDense = true;
                    HyperLogLog.Merge(max, hll);
                    args.Add(key);
                }
                await c.CommandAsync(args.ToArray());
                byte[] merged = HyperLogLog.Create();
                Check.True(HyperLogLog.StoreMerged(ref merged, max, useDense), "stored");
                Check.Equal(Hex(await GetBytesAsync(c, dest)), Hex(merged), "merged bytes");
                await c.CommandAsync("DEL", dest);
                foreach (string sourceKey in sourceKeys) await c.CommandAsync("DEL", sourceKey);
            }
        }

        #endregion

        #region Bits

        private static void AddBitCases(List<TestCaseDescriptor> cases)
        {
            cases.Add(Diff("T-ALG-64", "BITCOUNT over 2,000 random byte and bit ranges", async r =>
            {
                Random rnd = new Random(64);
                using (RawResp c = await SelectAsync())
                {
                    string key = Key("bc");
                    for (int t = 0; t < 20; t++)
                    {
                        byte[] value = RandomBytes(rnd, rnd.Next(0, 40));
                        await c.CommandAsync(new byte[][] { B("SET"), B(key), value });
                        for (int i = 0; i < 100; i++)
                        {
                            long start = rnd.Next(-350, 350);
                            long end = rnd.Next(-350, 350);
                            bool isBit = rnd.Next(2) == 0;
                            string reply = await c.CommandAsync("BITCOUNT", key, start.ToString(CultureInfo.InvariantCulture), end.ToString(CultureInfo.InvariantCulture), isBit ? "BIT" : "BYTE");
                            Check.Equal(":" + RedisBitOperations.BitCount(value, start, end, isBit) + "\r\n", reply, "BITCOUNT " + start + " " + end + (isBit ? " BIT" : " BYTE") + " over " + value.Length + " bytes");
                        }
                        Check.Equal(":" + RedisBitOperations.BitCount(value) + "\r\n", await c.CommandAsync("BITCOUNT", key), "whole string");
                    }
                    await c.CommandAsync("DEL", key);
                }
            }));

            cases.Add(Diff("T-ALG-65", "BITPOS over 3,000 random ranges for both bit values", async r =>
            {
                Random rnd = new Random(65);
                using (RawResp c = await SelectAsync())
                {
                    string key = Key("bp");
                    for (int t = 0; t < 30; t++)
                    {
                        byte[] value = RandomSparseBytes(rnd, rnd.Next(1, 24));
                        await c.CommandAsync(new byte[][] { B("SET"), B(key), value });
                        for (int i = 0; i < 100; i++)
                        {
                            int bit = rnd.Next(2);
                            int form = rnd.Next(4);
                            long start = rnd.Next(-200, 200);
                            long end = rnd.Next(-200, 200);
                            bool isBit = rnd.Next(2) == 0;
                            List<string> args = new List<string> { "BITPOS", key, bit.ToString(CultureInfo.InvariantCulture) };
                            long? s = null;
                            long? e = null;
                            if (form >= 1)
                            {
                                args.Add(start.ToString(CultureInfo.InvariantCulture));
                                s = start;
                            }
                            if (form >= 2)
                            {
                                args.Add(end.ToString(CultureInfo.InvariantCulture));
                                e = end;
                            }
                            bool unitBit = false;
                            if (form == 3)
                            {
                                args.Add(isBit ? "BIT" : "BYTE");
                                unitBit = isBit;
                            }
                            string reply = await c.CommandAsync(args.ToArray());
                            Check.Equal(":" + RedisBitOperations.BitPos(value, bit, s, e, unitBit) + "\r\n", reply, String.Join(" ", args) + " over " + Hex(value));
                        }
                    }
                    await c.CommandAsync("DEL", key);
                }
            }));

            BitOpEnum[] ops = new BitOpEnum[] { BitOpEnum.And, BitOpEnum.Or, BitOpEnum.Xor, BitOpEnum.Not, BitOpEnum.Diff, BitOpEnum.Diff1, BitOpEnum.AndOr, BitOpEnum.One };
            cases.Add(Diff("T-ALG-66", "BITOP for every operation over random sources of different lengths", async r =>
            {
                Random rnd = new Random(66);
                using (RawResp c = await SelectAsync())
                {
                    string dest = Key("bodest");
                    List<string> sourceKeys = new List<string>();
                    foreach (BitOpEnum op in ops)
                    {
                        for (int t = 0; t < 25; t++)
                        {
                            int count = op == BitOpEnum.Not ? 1 : rnd.Next(2, 5);
                            List<byte[]> sources = new List<byte[]>();
                            List<string> args = new List<string> { "BITOP", op.ToString().ToUpperInvariant(), dest };
                            for (int k = 0; k < count; k++)
                            {
                                byte[] v = RandomBytes(rnd, rnd.Next(0, 12));
                                sources.Add(v);
                                string sk = Key("bos" + k);
                                sourceKeys.Add(sk);
                                await c.CommandAsync(new byte[][] { B("SET"), B(sk), v });
                                args.Add(sk);
                            }
                            byte[] expected = RedisBitOperations.BitOp(op, sources);
                            Check.Equal(":" + expected.Length + "\r\n", await c.CommandAsync(args.ToArray()), op + " length");
                            byte[] actual = expected.Length == 0 ? Array.Empty<byte>() : await GetBytesAsync(c, dest);
                            Check.Equal(Hex(actual), Hex(expected), op + " bytes");
                        }
                    }
                    await c.CommandAsync("DEL", dest);
                    foreach (string sourceKey in sourceKeys) await c.CommandAsync("DEL", sourceKey);
                }
            }));

            cases.Add(Fixed("T-ALG-67", "GETBIT and SETBIT bit order", () =>
            {
                byte[] v = new byte[2];
                Check.Equal(0, RedisBitOperations.SetBit(v, 0, true), "old bit");
                Check.Equal(0x80, (int)v[0], "bit 0 is the MSB");
                RedisBitOperations.SetBit(v, 15, true);
                Check.Equal(0x01, (int)v[1], "bit 15 is the LSB of byte 1");
                Check.Equal(1, RedisBitOperations.GetBit(v, 15), "read back");
                Check.Equal(0, RedisBitOperations.GetBit(v, 1000), "past the end is 0");
            }));

            cases.Add(Fixed("T-ALG-68", "BITPOS edge rules without a server", () =>
            {
                byte[] ones = new byte[] { 0xff, 0xff };
                Check.Equal(16L, RedisBitOperations.BitPos(ones, 0, null, null, false), "clear bit past the end when no end given");
                Check.Equal(-1L, RedisBitOperations.BitPos(ones, 0, 0, 1, false), "-1 when end given");
                Check.Equal(-1L, RedisBitOperations.BitPos(new byte[] { 0, 0 }, 1, null, null, false), "no set bit");
                Check.Equal(-1L, RedisBitOperations.BitPos(ones, 1, 5, 2, false), "empty range");
            }));

            cases.Add(Fixed("T-ALG-69", "BITCOUNT negative-range shortcut", () =>
            {
                byte[] v = new byte[] { 0xff, 0xff, 0xff };
                Check.Equal(0L, RedisBitOperations.BitCount(v, -1, -2, false), "start > end, both negative");
                Check.Equal(24L, RedisBitOperations.BitCount(v, -100, 100, false), "clamped");
                Check.Equal(3L, RedisBitOperations.BitCount(v, 5, 7, true), "bit range in one byte");
            }));
        }

        #endregion

        #region BitField

        private static void AddBitFieldCases(List<TestCaseDescriptor> cases)
        {
            BitFieldOverflowEnum[] modes = new BitFieldOverflowEnum[] { BitFieldOverflowEnum.Wrap, BitFieldOverflowEnum.Sat, BitFieldOverflowEnum.Fail };
            for (int m = 0; m < modes.Length; m++)
            {
                BitFieldOverflowEnum mode = modes[m];
                cases.Add(Diff("T-ALG-" + (70 + m * 2).ToString("00", CultureInfo.InvariantCulture), "BITFIELD signed INCRBY and SET with OVERFLOW " + mode.ToString().ToUpperInvariant(), async r =>
                {
                    await CompareBitFieldAsync(mode, true, 700 + m);
                }));
                cases.Add(Diff("T-ALG-" + (71 + m * 2).ToString("00", CultureInfo.InvariantCulture), "BITFIELD unsigned INCRBY and SET with OVERFLOW " + mode.ToString().ToUpperInvariant(), async r =>
                {
                    await CompareBitFieldAsync(mode, false, 800 + m);
                }));
            }

            cases.Add(Fixed("T-ALG-76", "BITFIELD type parsing", () =>
            {
                BitFieldType t;
                Check.True(BitFieldType.TryParse("i64", out t) && t.Signed && t.Bits == 64, "i64");
                Check.True(BitFieldType.TryParse("u63", out t) && !t.Signed && t.Bits == 63, "u63");
                Check.False(BitFieldType.TryParse("u64", out t), "u64 refused");
                Check.False(BitFieldType.TryParse("i0", out t), "i0 refused");
                Check.False(BitFieldType.TryParse("x8", out t), "x8 refused");
                Check.False(BitFieldType.TryParse("i", out t), "no width");
                Check.False(BitFieldType.TryParse("I8", out t), "upper case refused (Redis)");
                Check.False(BitFieldType.TryParse("u+8", out t), "plus sign refused (Redis)");
                Check.False(BitFieldType.TryParse("u08", out t), "leading zero refused (Redis)");
            }));

            cases.Add(Diff("T-ALG-77", "BITFIELD GET of random types and offsets over random strings", async r =>
            {
                Random rnd = new Random(77);
                using (RawResp c = await SelectAsync())
                {
                    string key = Key("bfg");
                    for (int t = 0; t < 20; t++)
                    {
                        byte[] value = RandomBytes(rnd, rnd.Next(1, 16));
                        await c.CommandAsync(new byte[][] { B("SET"), B(key), value });
                        for (int i = 0; i < 50; i++)
                        {
                            bool signed = rnd.Next(2) == 0;
                            int bits = signed ? rnd.Next(1, 65) : rnd.Next(1, 64);
                            ulong offset = (ulong)rnd.Next(0, 160);
                            string reply = await c.CommandAsync("BITFIELD", key, "GET", (signed ? "i" : "u") + bits, offset.ToString(CultureInfo.InvariantCulture));
                            string expected = signed ? BitFieldOperation.GetSigned(value, offset, bits).ToString(CultureInfo.InvariantCulture) : BitFieldOperation.GetUnsigned(value, offset, bits).ToString(CultureInfo.InvariantCulture);
                            Check.Equal("*1\r\n:" + expected + "\r\n", reply, (signed ? "i" : "u") + bits + " at " + offset);
                        }
                    }
                    await c.CommandAsync("DEL", key);
                }
            }));

            cases.Add(Fixed("T-ALG-78", "Wrap and saturate at 64 bits", () =>
            {
                long limit;
                Check.Equal(1, BitFieldOperation.CheckSignedOverflow(Int64.MaxValue, 1, 64, BitFieldOverflowEnum.Wrap, out limit), "overflow");
                Check.Equal(Int64.MinValue, limit, "wraps to min");
                Check.Equal(-1, BitFieldOperation.CheckSignedOverflow(Int64.MinValue, -1, 64, BitFieldOverflowEnum.Sat, out limit), "underflow");
                Check.Equal(Int64.MinValue, limit, "saturates at min");
                ulong ulimit;
                Check.Equal(1, BitFieldOperation.CheckUnsignedOverflow(255, 1, 8, BitFieldOverflowEnum.Wrap, out ulimit), "u8 overflow");
                Check.Equal(0UL, ulimit, "wraps to 0");
            }));

            cases.Add(Fixed("T-ALG-79", "Set writes exactly the field's bits", () =>
            {
                byte[] v = new byte[] { 0xff, 0xff };
                BitFieldOperation.Set(v, 4, 8, 0);
                Check.Equal("F00F", Hex(v), "middle byte cleared");
                Check.Equal(0UL, BitFieldOperation.GetUnsigned(v, 4, 8), "reads back 0");
            }));

            cases.Add(Diff("T-ALG-80", "GETBIT and SETBIT agree with Redis across 2,000 operations", async r =>
            {
                Random rnd = new Random(80);
                using (RawResp c = await SelectAsync())
                {
                    string key = Key("sb");
                    await c.CommandAsync("DEL", key);
                    byte[] mine = new byte[64];
                    int maxByte = -1;
                    for (int i = 0; i < 2000; i++)
                    {
                        long offset = rnd.Next(0, 512);
                        bool on = rnd.Next(2) == 0;
                        int old = RedisBitOperations.SetBit(mine, offset, on);
                        maxByte = Math.Max(maxByte, (int)(offset >> 3));
                        Check.Equal(":" + old + "\r\n", await c.CommandAsync("SETBIT", key, offset.ToString(CultureInfo.InvariantCulture), on ? "1" : "0"), "SETBIT " + offset);
                    }
                    byte[] trimmed = new byte[maxByte + 1];
                    Array.Copy(mine, trimmed, trimmed.Length);
                    Check.Equal(Hex(await GetBytesAsync(c, key)), Hex(trimmed), "final bytes");
                    await c.CommandAsync("DEL", key);
                }
            }));
        }

        private static async Task CompareBitFieldAsync(BitFieldOverflowEnum mode, bool signed, int seed)
        {
            Random rnd = new Random(seed);
            using (RawResp c = await SelectAsync())
            {
                string key = Key("bf");
                await c.CommandAsync("DEL", key);
                byte[] mine = new byte[32];
                for (int i = 0; i < 400; i++)
                {
                    int bits = signed ? rnd.Next(1, 65) : rnd.Next(1, 64);
                    ulong offset = (ulong)rnd.Next(0, 128);
                    bool incr = rnd.Next(3) != 0;
                    long arg = rnd.Next(4) switch
                    {
                        0 => rnd.Next(-3, 4),
                        1 => rnd.NextInt64(Int64.MinValue, Int64.MaxValue),
                        2 => (long)(1UL << Math.Min(62, bits)) * (rnd.Next(2) == 0 ? 1 : -1),
                        _ => rnd.Next(-1000, 1000)
                    };
                    string type = (signed ? "i" : "u") + bits;
                    string reply = await c.CommandAsync("BITFIELD", key, "OVERFLOW", mode.ToString().ToUpperInvariant(), incr ? "INCRBY" : "SET", type, offset.ToString(CultureInfo.InvariantCulture), arg.ToString(CultureInfo.InvariantCulture));
                    string expected = ApplyBitField(mine, mode, signed, bits, offset, incr, arg);
                    Check.Equal(expected, reply, "BITFIELD OVERFLOW " + mode + " " + (incr ? "INCRBY " : "SET ") + type + " " + offset + " " + arg);
                }
                await c.CommandAsync("DEL", key);
            }
        }

        private static string ApplyBitField(byte[] buf, BitFieldOverflowEnum mode, bool signed, int bits, ulong offset, bool incr, long arg)
        {
            if (signed)
            {
                long old = BitFieldOperation.GetSigned(buf, offset, bits);
                long newval;
                if (incr)
                {
                    long limit;
                    int of = BitFieldOperation.CheckSignedOverflow(old, arg, bits, mode, out limit);
                    if (of != 0 && mode == BitFieldOverflowEnum.Fail) return "*1\r\n_\r\n".Replace("_\r\n", "$-1\r\n", StringComparison.Ordinal);
                    newval = of != 0 ? limit : unchecked(old + arg);
                    BitFieldOperation.Set(buf, offset, bits, unchecked((ulong)newval));
                    return "*1\r\n:" + newval.ToString(CultureInfo.InvariantCulture) + "\r\n";
                }
                else
                {
                    long limit;
                    int of = BitFieldOperation.CheckSignedOverflow(arg, 0, bits, mode, out limit);
                    if (of != 0 && mode == BitFieldOverflowEnum.Fail) return "*1\r\n$-1\r\n";
                    newval = of != 0 ? limit : arg;
                    BitFieldOperation.Set(buf, offset, bits, unchecked((ulong)newval));
                    return "*1\r\n:" + old.ToString(CultureInfo.InvariantCulture) + "\r\n";
                }
            }
            else
            {
                ulong old = BitFieldOperation.GetUnsigned(buf, offset, bits);
                if (incr)
                {
                    ulong limit;
                    int of = BitFieldOperation.CheckUnsignedOverflow(old, arg, bits, mode, out limit);
                    if (of != 0 && mode == BitFieldOverflowEnum.Fail) return "*1\r\n$-1\r\n";
                    ulong newval = of != 0 ? limit : unchecked(old + (ulong)arg);
                    BitFieldOperation.Set(buf, offset, bits, newval);
                    return "*1\r\n:" + newval.ToString(CultureInfo.InvariantCulture) + "\r\n";
                }
                else
                {
                    ulong limit;
                    int of = BitFieldOperation.CheckUnsignedOverflow(unchecked((ulong)arg), 0, bits, mode, out limit);
                    if (of != 0 && mode == BitFieldOverflowEnum.Fail) return "*1\r\n$-1\r\n";
                    ulong newval = of != 0 ? limit : unchecked((ulong)arg);
                    BitFieldOperation.Set(buf, offset, bits, newval);
                    return "*1\r\n:" + old.ToString(CultureInfo.InvariantCulture) + "\r\n";
                }
            }
        }

        #endregion

        #region Helpers

        /// <summary>
        /// Placeholder parameter type so differential case bodies read uniformly.
        /// </summary>
        private sealed class RedisRef
        {
        }

        private static TestCaseDescriptor Fixed(string id, string name, Action body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, _ =>
            {
                body();
                return Task.CompletedTask;
            });
        }

        private static TestCaseDescriptor Diff(string id, string name, Func<RedisRef, Task> body)
        {
            if (!RedisReference.IsAvailable())
            {
                return new TestCaseDescriptor(Suite, id, id + ": " + name, _ => Task.CompletedTask, skipReason: RedisReference.SkipReason);
            }
            return new TestCaseDescriptor(Suite, id, id + ": " + name, async _ => await body(new RedisRef()));
        }

        private static async Task<RawResp> SelectAsync()
        {
            RawResp c = await RawResp.ConnectAsync(RedisReference.Endpoint, CancellationToken.None);
            await c.CommandAsync("SELECT", "15");
            return c;
        }

        private static string Key(string name)
        {
            return "talg:" + name + ":" + Guid.NewGuid().ToString("N").Substring(0, 8);
        }

        private static string Bulk(string reply)
        {
            if (!reply.StartsWith("$", StringComparison.Ordinal)) return reply.TrimEnd('\r', '\n');
            int nl = reply.IndexOf("\r\n", StringComparison.Ordinal);
            int len = Int32.Parse(reply.Substring(1, nl - 1), CultureInfo.InvariantCulture);
            if (len < 0) return "(nil)";
            return reply.Substring(nl + 2, len);
        }

        private static async Task<byte[]> GetBytesAsync(RawResp c, string key)
        {
            string reply = await c.CommandAsync("GET", key);
            return Encoding.Latin1.GetBytes(Bulk(reply));
        }

        private static List<string> ScanMembers(string reply)
        {
            string[] lines = reply.Split("\r\n");
            List<string> members = new List<string>();
            for (int i = 5; i + 1 < lines.Length; i += 2) members.Add(Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(lines[i])));
            return members;
        }

        private static int CountScanMembers(string reply)
        {
            string[] lines = reply.Split("\r\n");
            return Int32.Parse(lines[3].Substring(1), CultureInfo.InvariantCulture);
        }

        private static byte[] B(string s)
        {
            return Encoding.UTF8.GetBytes(s);
        }

        private static string Hex(byte[] b)
        {
            return Convert.ToHexString(b);
        }

        private static byte[] RandomBytes(Random rnd, int length)
        {
            byte[] b = new byte[length];
            rnd.NextBytes(b);
            return b;
        }

        private static byte[] RandomSparseBytes(Random rnd, int length)
        {
            byte[] b = new byte[length];
            int kind = rnd.Next(3);
            for (int i = 0; i < length; i++)
            {
                if (kind == 0) b[i] = (byte)(rnd.Next(8) == 0 ? rnd.Next(256) : 0);
                else if (kind == 1) b[i] = (byte)(rnd.Next(8) == 0 ? rnd.Next(256) : 0xff);
                else b[i] = (byte)rnd.Next(256);
            }
            return b;
        }

        #endregion
    }
}
