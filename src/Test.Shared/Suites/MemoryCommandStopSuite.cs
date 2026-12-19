namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Scripting;
    using Touchstone.Core;

    /// <summary>
    /// A write command that is stopped in Memory mode, where nothing is undone, has either changed nothing or is finished. Each
    /// case stops its command at every place where it may be stopped, and compares the data and the memory that it takes.
    /// </summary>
    public static class MemoryCommandStopSuite
    {
        #region Private-Members

        private const string SuiteId = "MemoryCommandStop";
        private static readonly DateTime _Now = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly string _Long = new string('x', 5000);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            string[] members = Many(3000, i => "m" + i);
            string[] scored = Many(3000, i => i + " m" + i);

            Add(cases, "T-MCS-01", "Lists and SORT", new string[][] { Args("RPUSH", "l", members), Args("RPUSH", "o", "1", "2"), Args("SET", "wm1", "5") },
                Args("SORT", "l", "BY", "w*", "GET", "#", "GET", "w*", "STORE", "o"), Args("SORT", "l", "ALPHA", "STORE", "l"), Args("LMPOP", "1", "l", "LEFT", "COUNT", "2500"), Args("LPOP", "l", "3000"),
                Args("LREM", "l", "0", "m7"), Args("LTRIM", "l", "10", "20"), Args("RPUSH", "l", members), Args("LMOVE", "l", "o", "LEFT", "RIGHT"));
            Add(cases, "T-MCS-02", "Sets", new string[][] { Args("SADD", "a", members), Args("SADD", "b", members.Skip(1000), "z"), Args("SADD", "o", "1") },
                Args("SUNIONSTORE", "o", "a", "b"), Args("SINTERSTORE", "o", "a", "b"), Args("SDIFFSTORE", "o", "a", "b"), Args("SUNIONSTORE", "a", "a", "b"), Args("SPOP", "a", "3000"), Args("SREM", "a", members), Args("SMOVE", "a", "b", "m1"), Args("SADD", "o", members));
            Add(cases, "T-MCS-03", "Sorted sets", new string[][] { Args("ZADD", "a", scored), Args("ZADD", "b", scored.Skip(1000)), Args("ZADD", "o", "1", "x") },
                Args("ZUNIONSTORE", "o", "2", "a", "b"), Args("ZINTERSTORE", "o", "2", "a", "b"), Args("ZDIFFSTORE", "o", "2", "a", "b"), Args("ZRANGESTORE", "o", "a", "0", "-1"), Args("ZPOPMIN", "a", "2500"), Args("ZMPOP", "1", "a", "MAX", "COUNT", "3000"), Args("ZREMRANGEBYRANK", "a", "5", "2900"), Args("ZADD", "o", scored));
            Add(cases, "T-MCS-04", "Geo", new string[][] { Args("GEOADD", "g", Many(1500, i => (i / 100.0).ToString(CultureInfo.InvariantCulture) + " 1 p" + i)) }, Args("GEOSEARCHSTORE", "o", "g", "FROMLONLAT", "1", "1", "BYRADIUS", "5000", "km", "ASC"));
            Add(cases, "T-MCS-05", "Hashes", new string[][] { Args("HSET", "h", Many(3000, i => "f" + i + " v" + i)) },
                Args("HGETDEL", "h", "FIELDS", "2500", Many(2500, i => "f" + i)), Args("HGETEX", "h", "EX", "100", "FIELDS", "2500", Many(2500, i => "f" + i)), Args("HDEL", "h", Many(3000, i => "f" + i)), Args("HEXPIRE", "h", "100", "FIELDS", "2500", Many(2500, i => "f" + i)), Args("HSET", "h", Many(3000, i => "f" + i + " w")));
            Add(cases, "T-MCS-06", "Strings", new string[][] { Args("SET", "a", _Long + _Long), Args("SETRANGE", "b", "90000", "abc"), Args("SET", "o", "old") },
                Args("BITOP", "OR", "o", "a", "b"), Args("BITOP", "AND", "a", "a", "b"), Args("APPEND", "a", _Long), Args("SETRANGE", "b", "20000", _Long), Args("MSET", Many(100, i => "k" + i + " " + i)), Args("BITFIELD", "a", "SET", "u8", "#9", "7", "INCRBY", "u8", "#80000", "3"));
            Add(cases, "T-MCS-07", "Keys", new string[][] { Args("SET", "s", _Long), Args("RPUSH", "l", members), Args("HSET", "h", "f", _Long) },
                Args("DEL", "s", "l", "h"), Args("COPY", "l", "c"), Args("COPY", "l", "h", "REPLACE"), Args("RENAME", "l", "h"), Args("FLUSHDB"), Args("EXPIRE", "l", "100"));
            string[] fields = Many(40, i => "field" + i + " " + _Long.Substring(0, 100));
            List<string[]> streams = new List<string[]>();
            foreach (string key in new string[] { "x", "y" })
            {
                for (int i = 1; i <= 200; i++) streams.Add(Args("XADD", key, i + "-1", fields));
                streams.Add(Args("XGROUP", "CREATE", key, "g", "0"));
                streams.Add(Args("XREADGROUP", "GROUP", "g", "c", "COUNT", "50", "STREAMS", key, ">"));
            }
            Add(cases, "T-MCS-08", "Streams", streams.ToArray(),
                Args("XREADGROUP", "GROUP", "g", "c", "STREAMS", "x", "y", ">", ">"), Args("XREADGROUP", "GROUP", "g", "d", "CLAIM", "0", "STREAMS", "x", "y", "x", ">", ">", ">"), Args("XREADGROUP", "GROUP", "g", "c", "STREAMS", "x", "y", "y", "0", ">", "0"), Args("XREADGROUP", "GROUP", "g", "c", "COUNT", "20", "NOACK", "STREAMS", "x", "y", "x", ">", ">", ">"),
                Args("XCLAIM", "x", "g", "d", "0", Many(50, i => (i + 1) + "-1")), Args("XAUTOCLAIM", "x", "g", "d", "0", "0"), Args("XADD", "x", "MAXLEN", "10", "999-1", fields), Args("XTRIM", "x", "MAXLEN", "3"), Args("XDEL", "x", "1-1", "2-1"), Args("XACK", "x", "g", "1-1", "2-1"), Args("XGROUP", "DESTROY", "x", "g"));
            string list = "[" + String.Join(",", Enumerable.Range(0, 60).Select(i => "{\"n\":" + i + ",\"s\":\"" + _Long.Substring(0, 60) + "\",\"a\":[1,2,3],\"b\":true}")) + "]";
            Add(cases, "T-MCS-09", "JSON", new string[][] { Args("JSON.SET", "j", "$", list), Args("JSON.SET", "k", "$", "{\"a\":1}") },
                Args("JSON.SET", "j", "$[*].s", list), Args("JSON.SET", "j", "$", "{}"), Args("JSON.SET", "n", "$", list), Args("JSON.MSET", "k", "$", list, "j", "$", list, "n", "$", "1"), Args("JSON.ARRAPPEND", "j", "$..a", list, "5"), Args("JSON.ARRINSERT", "j", "$..a", "1", list), Args("JSON.MERGE", "j", "$[*]", list),
                Args("JSON.DEL", "j", "$..a"), Args("JSON.NUMINCRBY", "j", "$..n", "2"), Args("JSON.STRAPPEND", "j", "$..s", "\"" + _Long + "\""), Args("JSON.ARRPOP", "j", "$..a"), Args("JSON.ARRTRIM", "j", "$..a", "0", "1"), Args("JSON.CLEAR", "j", "$..a"), Args("JSON.TOGGLE", "j", "$..b"));
            List<string[]> series = new List<string[]> { Args("TS.CREATE", "t", "DUPLICATE_POLICY", "LAST"), Args("TS.CREATE", "u"), Args("TS.CREATE", "r"), Args("TS.CREATERULE", "t", "r", "AGGREGATION", "avg", "10") };
            series.Add(Args("TS.MADD", Many(2000, i => "t " + i + " " + i)));
            Add(cases, "T-MCS-10", "Time series", series.ToArray(),
                Args("TS.MADD", Many(200, i => (i % 2 == 0 ? "t " : "u ") + (3000 + i) + " 1")), Args("TS.ADD", "t", "5", "9"), Args("TS.DEL", "t", "5", "1500"), Args("TS.DELETERULE", "t", "r"), Args("TS.CREATERULE", "t", "u", "AGGREGATION", "sum", "100"), Args("TS.INCRBY", "t", "5"), Args("COPY", "t", "c"));
            List<string[]> sketches = new List<string[]>();
            foreach (string key in new string[] { "a", "b" })
            {
                sketches.Add(Args("CMS.INITBYDIM", "cms" + key, "2000", "5"));
                sketches.Add(Args("CMS.INCRBY", "cms" + key, "x", "5", "y" + key, "7"));
                sketches.Add(Args("TDIGEST.CREATE", "td" + key));
                sketches.Add(Args("TDIGEST.ADD", "td" + key, Many(900, i => (i * 7 % 500).ToString(CultureInfo.InvariantCulture))));
                sketches.Add(Args("PFADD", "pf" + key, members.Take(500), key));
            }
            Add(cases, "T-MCS-11", "Sketches", sketches.ToArray(),
                Args("CMS.MERGE", "cmsa", "2", "cmsa", "cmsb", "WEIGHTS", "2", "3"), Args("CMS.INITBYDIM", "n", "20000", "5"), Args("TDIGEST.MERGE", "tda", "2", "tda", "tdb"), Args("TDIGEST.MERGE", "tda", "1", "tdb", "OVERRIDE"), Args("TDIGEST.MERGE", "n", "2", "tda", "tdb"), Args("PFMERGE", "pfa", "pfb"), Args("PFADD", "pfa", members),
                Args("BF.MADD", "bf", members), Args("CF.INSERT", "cf", "CAPACITY", "5000", "ITEMS", members), Args("TOPK.RESERVE", "tk", "500", "500", "5", "0.9"));
            Add(cases, "T-MCS-12", "Vector sets", new string[][] { Args("VADD", "v", "REDUCE", "20", "VALUES", "300", Many(300, i => "0.5"), "one") },
                Args("VADD", "v", "REDUCE", "20", "VALUES", "300", Many(300, i => "0." + (i + 1)), "two"), Args("VADD", "n", "REDUCE", "20", "VALUES", "300", Many(300, i => "1"), "two"), Args("VREM", "v", "one"), Args("VSETATTR", "v", "one", "{\"a\":1}"));
            List<string[]> docs = new List<string[]> { Args("FT.CREATE", "ix", "PREFIX", "1", "d", "FILTER", "strlen(format('%s%s%s%s', upper(@t), @t, @t, @t)) > 0", "SCHEMA", "t", "TEXT", "SORTABLE") };
            for (int i = 0; i < 60; i++) docs.Add(Args("HSET", "d" + i, "t", "word" + i + " " + _Long, "n", i.ToString(CultureInfo.InvariantCulture)));
            Add(cases, "T-MCS-13", "Search indexes", docs.ToArray(),
                Args("HSET", "d1", "t", "changed"), Args("HSET", "d1", "t", "filtered " + _Long), Args("HDEL", "d1", "t"), Args("DEL", "d1", "d2"), Args("RENAME", "d1", "e1"), Args("COPY", "d1", "d100"), Args("FT.ALTER", "ix", "SCHEMA", "ADD", "n", "NUMERIC"), Args("FT.SYNUPDATE", "ix", "g", "word1", "word2"), Args("FT.DROPINDEX", "ix"), Args("FT.DROPINDEX", "ix", "DD"),
                Args("FT.CREATE", "iy", "PREFIX", "1", "d", "FILTER", "strlen(format('%s%s', @t, @t)) > 0", "SCHEMA", "t", "TEXT", "n", "NUMERIC"));
            cases.Add(new TestCaseDescriptor(SuiteId, "T-MCS-14", "T-MCS-14: RESTORE", RestoreAsync));
            cases.Add(new TestCaseDescriptor(SuiteId, "T-MCS-15", "T-MCS-15: FT.CREATE that is cancelled while it reads documents gives back its memory", CancelledBuildAsync));
            cases.Add(new TestCaseDescriptor(SuiteId, "T-MCS-16", "T-MCS-16: An index that a script creates first follows later writes", IndexOfScriptAsync));
            return new TestSuiteDescriptor(SuiteId, "Memory mode: stopped write commands change nothing or finish", cases);
        }

        #endregion

        #region Private-Methods

        private static void Add(List<TestCaseDescriptor> cases, string id, string name, string[][] setup, params string[][] commands)
        {
            cases.Add(new TestCaseDescriptor(SuiteId, id, id + ": " + name, async token =>
            {
                byte[][][] prepared = setup.Select(Bytes).ToArray();
                List<string> wrong = new List<string>();
                foreach (string[] command in commands) await StopEverywhereAsync(prepared, Bytes(command), wrong, token).ConfigureAwait(false);
                Check.True(wrong.Count == 0, String.Join("; ", wrong));
            }));
        }

        private static async Task RestoreAsync(CancellationToken token)
        {
            List<string> wrong = new List<string>();
            byte[][][] setup = new byte[][][]
            {
                Bytes(Args("RPUSH", "list", Many(3000, i => "m" + i))), Bytes(Args("SADD", "set", Many(700, i => i.ToString(CultureInfo.InvariantCulture)))),
                Bytes(Args("TS.CREATE", "series")), Bytes(Args("TS.MADD", Many(2000, i => "series " + i + " " + i))), Bytes(Args("SET", "o", "old"))
            };
            foreach (string key in new string[] { "list", "set", "series" })
            {
                byte[] payload;
                using (EngineHarness harness = await StartAsync(setup).ConfigureAwait(false)) payload = (await RunAsync(harness, Bytes(Args("DUMP", key)), null, token).ConfigureAwait(false)).Bytes!;
                await StopEverywhereAsync(setup, new byte[][] { Utf8("RESTORE"), Utf8("o"), Utf8("0"), payload, Utf8("REPLACE") }, wrong, token).ConfigureAwait(false);
            }
            Check.True(wrong.Count == 0, String.Join("; ", wrong));
        }

        private static async Task IndexOfScriptAsync(CancellationToken token)
        {
            using EngineHarness harness = await StartAsync(new byte[][][] { Bytes(Args("FT.CREATE", "ix", "PREFIX", "1", "d", "SCHEMA", "t", "TEXT")) }).ConfigureAwait(false);
            await harness.OkAsync("HSET", "d1", "t", "word").ConfigureAwait(false);
            string found = Render(await harness.OkAsync("FT.SEARCH", "ix", "word", "NOCONTENT").ConfigureAwait(false));
            Check.True(found.Contains("id:d1", StringComparison.Ordinal), found);
        }

        private static async Task CancelledBuildAsync(CancellationToken token)
        {
            List<byte[][]> setup = new List<byte[][]>();
            for (int i = 0; i < 900; i++) setup.Add(Bytes(Args("HSET", "d" + i, "t", "word" + i + " " + String.Join(" ", Many(50, j => "w" + (i * j))))));
            using EngineHarness harness = await StartAsync(setup.ToArray()).ConfigureAwait(false);
            long before = harness.Store.Accountant.UsedBytes;
            for (int i = 0; i < 5; i++)
            {
                using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
                Task<CommandReply> build = Task.Run(() => RunAsync(harness, Bytes(Args("FT.CREATE", "ix", "PREFIX", "1", "d", "SCHEMA", "t", "TEXT")), null, cancel.Token), token);
                Check.True(await TestWait.UntilAsync(() => Task.FromResult(harness.Store.Accountant.UsedBytes > before + 1000 || build.IsCompleted), token).ConfigureAwait(false), "started");
                await cancel.CancelAsync().ConfigureAwait(false);
                try
                {
                    await build.ConfigureAwait(false);
                    Check.Equal("OK", EngineHarness.Text(await RunAsync(harness, Bytes(Args("FT.DROPINDEX", "ix")), null, token).ConfigureAwait(false)), "it was faster");
                }
                catch (OperationCanceledException)
                {
                    // As meant.
                }
                Check.Equal(before, harness.Store.Accountant.UsedBytes, "used memory after attempt " + i.ToString(CultureInfo.InvariantCulture));
            }
        }

        private static async Task StopEverywhereAsync(byte[][][] setup, byte[][] command, List<string> wrong, CancellationToken token)
        {
            string name = Encoding.UTF8.GetString(command[0]) + " " + String.Join(" ", command.Skip(1).Take(4).Select(a => Encoding.UTF8.GetString(a, 0, Math.Min(a.Length, 12))));
            string before;
            string after;
            int places;
            using (EngineHarness harness = await StartAsync(setup).ConfigureAwait(false))
            {
                before = await StateAsync(harness, token).ConfigureAwait(false);
                StoppingBudget all = new StoppingBudget(0, null);
                CommandReply reply = await RunAsync(harness, command, all, token).ConfigureAwait(false);
                if (reply.IsError) wrong.Add(name + " answers " + EngineHarness.Text(reply));
                after = await StateAsync(harness, token).ConfigureAwait(false);
                places = all.Places;
            }
            // The first ones, the last ones, and some in between.
            for (int place = 1; place <= places; place += place < 8 || place >= places - 3 ? 1 : Math.Clamp(place / 2, 1, places - 3 - place))
            {
                foreach (bool cancels in new bool[] { false, true })
                {
                    using EngineHarness harness = await StartAsync(setup).ConfigureAwait(false);
                    using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
                    bool isStopped = false;
                    try
                    {
                        await RunAsync(harness, command, new StoppingBudget(place, cancels ? cancel : null), cancel.Token).ConfigureAwait(false);
                    }
                    catch (Exception e) when (e is OperationCanceledException || e.InnerException is OperationCanceledException)
                    {
                        isStopped = true;
                    }
                    string state = await StateAsync(harness, token).ConfigureAwait(false);
                    if (state == after || (isStopped && state == before)) continue;
                    wrong.Add(name + " is half done when " + (cancels ? "cancelled" : "stopped") + " at place " + place + " of " + places + ": " + Difference(state, before));
                    return;
                }
            }
        }

        private static string Difference(string state, string before)
        {
            string[] old = before.Split('\n');
            return String.Join(" | ", state.Split('\n').Where(line => !old.Contains(line)).Take(4).Select(line => line.Substring(0, Math.Min(line.Length, 100))));
        }

        private static async Task<EngineHarness> StartAsync(byte[][][] setup)
        {
            EngineHarness harness = new EngineHarness(MemoryTestHelper.NewStore(256L * 1024 * 1024, "noeviction"));
            harness.Context.NowUtc = _Now;
            harness.Context.ReplyProtocol = ReplyProtocolEnum.Resp3;
            foreach (byte[][] args in setup)
            {
                CommandReply reply = await RunAsync(harness, args, null, CancellationToken.None).ConfigureAwait(false);
                if (reply.IsError) throw new InvalidOperationException(Encoding.UTF8.GetString(args[0]) + ": " + EngineHarness.Text(reply));
            }
            return harness;
        }

        // As a script does it, with a lock on the whole database.
        private static async Task<CommandReply> RunAsync(EngineHarness harness, byte[][] args, StoppingBudget? budget, CancellationToken token)
        {
            ScriptExecutionRequest request = new ScriptExecutionRequest(async (session, _) =>
            {
                DataTypeCommand command;
                budget?.Enter();
                try
                {
                    command = DataTypeCommandParser.Parse(args.Select(a => new ReadOnlyMemory<byte>(a)).ToArray(), true);
                    return await session.ExecuteAsync(command, token).ConfigureAwait(false);
                }
                catch (PepperX.Core.Exceptions.CommandException e)
                {
                    return CommandReply.Error(e.Message);
                }
                finally
                {
                    budget?.Leave();
                }
            });
            ScriptExecutionResult result = await harness.Engine.ScriptExecuteAsync(harness.Context, request, CancellationToken.None).ConfigureAwait(false);
            return result.Reply;
        }

        // Every key with its value and expiry, what the indexes find, and the memory that the store counts.
        private static async Task<string> StateAsync(EngineHarness harness, CancellationToken token)
        {
            StringBuilder state = new StringBuilder();
            bool isRandom = false;
            List<string> keys = Items(await RunAsync(harness, Bytes(Args("KEYS", "*")), null, token).ConfigureAwait(false)).Select(EngineHarness.Text).OrderBy(k => k, StringComparer.Ordinal).ToList();
            foreach (string key in keys)
            {
                if (EngineHarness.Text(await RunAsync(harness, Bytes(Args("TYPE", key)), null, token).ConfigureAwait(false)) == "vectorset")
                {
                    // The levels of the graph are drawn at random.
                    isRandom = true;
                    state.Append(key).Append(" elements ").Append(EngineHarness.Text(await RunAsync(harness, Bytes(Args("VCARD", key)), null, token).ConfigureAwait(false))).Append('\n');
                    continue;
                }
                CommandReply dump = await RunAsync(harness, Bytes(Args("DUMP", key)), null, token).ConfigureAwait(false);
                string content = dump.IsError ? EngineHarness.Text(dump) : Convert.ToHexString(SHA256.HashData(dump.Bytes!)).Substring(0, 16);
                state.Append(key).Append(' ').Append(content).Append(' ').Append(EngineHarness.Text(await RunAsync(harness, Bytes(Args("PEXPIRETIME", key)), null, token).ConfigureAwait(false))).Append('\n');
            }
            foreach (CommandReply index in Items(await RunAsync(harness, Bytes(Args("FT._LIST")), null, token).ConfigureAwait(false)))
            {
                string name = EngineHarness.Text(index);
                foreach (string query in new string[] { "*", "word1", "changed", "filtered" })
                    state.Append(name).Append(' ').Append(query).Append(' ').Append(Render(await RunAsync(harness, Bytes(Args("FT.SEARCH", name, query, "NOCONTENT", "LIMIT", "0", "1000")), null, token).ConfigureAwait(false))).Append('\n');
            }
            return isRandom ? state.ToString() : state.Append("bytes ").Append(harness.Store.Accountant.UsedBytes).ToString();
        }

        private static IEnumerable<CommandReply> Items(CommandReply reply)
        {
            return reply.Items ?? (IEnumerable<CommandReply>)Array.Empty<CommandReply>();
        }

        private static string Render(CommandReply reply)
        {
            if (reply.Entries != null) return "{" + String.Join(",", reply.Entries.Select(e => Render(e.Key) + ":" + Render(e.Value))) + "}";
            return reply.Items == null ? EngineHarness.Text(reply) : "[" + String.Join(",", reply.Items.Select(Render)) + "]";
        }

        private static string[] Many(int count, Func<int, string> item)
        {
            return Enumerable.Range(0, count).Select(item).ToArray();
        }

        private static byte[][] Bytes(string[] args)
        {
            return args.Select(Utf8).ToArray();
        }

        private static byte[] Utf8(string text)
        {
            return Encoding.UTF8.GetBytes(text);
        }

        // An item of a list can hold several arguments with a space between them.
        private static string[] Args(params object[] parts)
        {
            List<string> args = new List<string>();
            foreach (object part in parts)
            {
                if (part is string text) args.Add(text);
                else foreach (string item in (IEnumerable<string>)part) args.AddRange(item.Split(' '));
            }
            return args.ToArray();
        }

        #endregion
    }
}
