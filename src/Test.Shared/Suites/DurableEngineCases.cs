namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Linq;
    using System.Text;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using Test.Shared.Suites.EngineContract;
    using Touchstone.Core;

    /// <summary>
    /// T-DEN cases that run the Durable engine: two-node atomicity by family, list and key-space budgets, stream
    /// ids and pending lists across nodes, SCAN across nodes, string and structured replacement, the INCR family,
    /// connection drops, deadlock freedom, and injected failures. Two nodes are two service stacks (each with its
    /// own engine and cache) over one database and storage root.
    /// </summary>
    internal static class DurableEngineCases
    {
        #region Private-Members

        private const string SuiteId = "DurableEngine";
        private const int Workers = 64;
        private static readonly Regex _BulkPattern = new Regex("\\$\\d+\\r\\n([^\\r]*)\\r\\n", RegexOptions.Compiled);
        private static readonly Regex _IdPattern = new Regex("\\$\\d+\\r\\n(\\d+-\\d+)\\r\\n", RegexOptions.Compiled);

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Add every engine-backed T-DEN case.
        /// </summary>
        /// <param name="cases">Case list.</param>
        internal static void Add(List<TestCaseDescriptor> cases)
        {
            AddAtomicity(cases);
            AddStreams(cases);
            AddScan(cases);
            AddReplace(cases);
            AddIncr(cases);
            AddFailures(cases);
            AddBudgets(cases);
        }

        #endregion

        #region Private-Methods-Atomicity

        private static void AddAtomicity(List<TestCaseDescriptor> cases)
        {
            cases.Add(TwoNode("T-DEN-ATM-Strings", "2N atomicity: INCR, INCRBYFLOAT, SET NX, APPEND, MSETNX", async (n, ct) =>
            {
                await Parallel(Workers, async i =>
                {
                    for (int j = 0; j < 10; j++) Ok(await n.Run(i, ct, "INCR", "i"));
                    for (int j = 0; j < 4; j++) Ok(await n.Run(i, ct, "INCRBYFLOAT", "f", "0.5"));
                    for (int j = 0; j < 4; j++) Ok(await n.Run(i, ct, "APPEND", "a", "x"));
                });
                Check.Equal("640", Bulk(await n.Run(0, ct, "GET", "i")), "INCR total");
                Check.Equal("128", Bulk(await n.Run(1, ct, "GET", "f")), "INCRBYFLOAT total");
                Check.Equal(256L, Int(await n.Run(0, ct, "STRLEN", "a")), "APPEND total");

                ConcurrentBag<string> setnx = new ConcurrentBag<string>();
                ConcurrentBag<string> msetnx = new ConcurrentBag<string>();
                await Parallel(Workers, async i =>
                {
                    setnx.Add(await n.Run(i, ct, "SET", "nx", i.ToString(CultureInfo.InvariantCulture), "NX"));
                    msetnx.Add(await n.Run(i, ct, "MSETNX", "m1", i.ToString(CultureInfo.InvariantCulture), "m2", i.ToString(CultureInfo.InvariantCulture)));
                });
                Check.Equal(1, Count(setnx, "+OK\r\n"), "exactly one SET NX wins");
                Check.Equal(1, Count(msetnx, ":1\r\n"), "exactly one MSETNX wins");
                Check.Equal(Bulk(await n.Run(0, ct, "GET", "m1")), Bulk(await n.Run(1, ct, "GET", "m2")), "MSETNX wrote both keys together");
            }));

            cases.Add(TwoNode("T-DEN-ATM-Bits", "2N atomicity: SETBIT, BITFIELD INCRBY, PFADD", async (n, ct) =>
            {
                await Parallel(Workers, async i =>
                {
                    for (int j = 0; j < 8; j++) Ok(await n.Run(i, ct, "SETBIT", "b", (i * 8 + j).ToString(CultureInfo.InvariantCulture), "1"));
                    for (int j = 0; j < 5; j++) Ok(await n.Run(i, ct, "BITFIELD", "bf", "INCRBY", "u32", "0", "1"));
                    for (int j = 0; j < 5; j++) Ok(await n.Run(i, ct, "PFADD", "h", "e" + (i * 5 + j).ToString(CultureInfo.InvariantCulture)));
                });
                Check.Equal(512L, Int(await n.Run(0, ct, "BITCOUNT", "b")), "every bit set");
                Check.Equal("*1\r\n:320\r\n", await n.Run(1, ct, "BITFIELD", "bf", "GET", "u32", "0"), "BITFIELD total");
                for (int i = 0; i < Workers * 5; i++) Ok(await n.Run(0, ct, "PFADD", "h2", "e" + i.ToString(CultureInfo.InvariantCulture)));
                Check.Equal(await n.Run(0, ct, "PFCOUNT", "h2"), await n.Run(1, ct, "PFCOUNT", "h"), "concurrent PFADD equals sequential PFADD");
            }));

            cases.Add(TwoNode("T-DEN-ATM-Keys", "2N atomicity: EXPIRE GT, DEL racing SET, RENAME ping-pong, COPY racing INCR", async (n, ct) =>
            {
                Ok(await n.Run(0, ct, "SET", "e", "v"));
                Ok(await n.Run(0, ct, "SET", "p0", "v"));
                Ok(await n.Run(0, ct, "SET", "src", "0"));
                long baseMs = 4102444800000;
                await Parallel(Workers, async i =>
                {
                    Ok(await n.Run(i, ct, "PEXPIREAT", "e", (baseMs + i).ToString(CultureInfo.InvariantCulture), "GT"));
                    for (int j = 0; j < 5; j++)
                    {
                        Ok(await n.Run(i, ct, (i + j) % 2 == 0 ? "SET" : "DEL", "d", "v"));
                        string r = await n.Run(i, ct, "RENAME", (i + j) % 2 == 0 ? "p0" : "p1", (i + j) % 2 == 0 ? "p1" : "p0");
                        Check.True(r == "+OK\r\n" || r == "-ERR no such key\r\n", "RENAME reply " + r);
                        Ok(await n.Run(i, ct, "INCR", "src"));
                        Ok(await n.Run(i, ct, "COPY", "src", "dst", "REPLACE"));
                    }
                });
                // The first PEXPIREAT sets an expiry on a key without one only through GT's "no expiry is infinite" rule.
                long exp = Int(await n.Run(0, ct, "PEXPIRETIME", "e"));
                Check.True(exp == -1 || exp == baseMs + Workers - 1, "GT keeps the largest expiry or none: " + exp);
                long d = Int(await n.Run(1, ct, "EXISTS", "d"));
                if (d == 1) Check.Equal("v", Bulk(await n.Run(1, ct, "GET", "d")), "DEL racing SET leaves a whole value");
                Check.Equal(1L, Int(await n.Run(0, ct, "EXISTS", "p0", "p1")), "RENAME ping-pong keeps exactly one key");
                Check.Equal("320", Bulk(await n.Run(0, ct, "GET", "src")), "INCR total next to COPY");
                long copied = Int(":" + Bulk(await n.Run(1, ct, "GET", "dst")) + "\r\n");
                Check.True(copied > 0 && copied <= 320, "COPY copied a whole integer");
            }));

            cases.Add(TwoNode("T-DEN-ATM-Hashes", "2N atomicity: HINCRBY, HSETNX, HEXPIRE GT", async (n, ct) =>
            {
                Ok(await n.Run(0, ct, "HSET", "e", "f", "v"));
                Ok(await n.Run(0, ct, "HPEXPIREAT", "e", "4102444700000", "FIELDS", "1", "f"));
                ConcurrentBag<string> setnx = new ConcurrentBag<string>();
                await Parallel(Workers, async i =>
                {
                    for (int j = 0; j < 10; j++) Ok(await n.Run(i, ct, "HINCRBY", "h", "f", "1"));
                    setnx.Add(await n.Run(i, ct, "HSETNX", "h", "once", i.ToString(CultureInfo.InvariantCulture)));
                    Ok(await n.Run(i, ct, "HPEXPIREAT", "e", (4102444800000 + i).ToString(CultureInfo.InvariantCulture), "GT", "FIELDS", "1", "f"));
                });
                Check.Equal("640", Bulk(await n.Run(1, ct, "HGET", "h", "f")), "HINCRBY total");
                Check.Equal(1, Count(setnx, ":1\r\n"), "exactly one HSETNX wins");
                Check.Equal("*1\r\n:4102444800063\r\n", await n.Run(0, ct, "HPEXPIRETIME", "e", "FIELDS", "1", "f"), "GT keeps the largest field expiry");
            }));

            cases.Add(TwoNode("T-DEN-ATM-Lists", "2N atomicity: LPUSH and RPOP queue, LMOVE rotation", async (n, ct) =>
            {
                await Parallel(Workers, async i =>
                {
                    for (int j = 0; j < 10; j++) Ok(await n.Run(i, ct, "LPUSH", "q", "v" + (i * 10 + j).ToString(CultureInfo.InvariantCulture)));
                });
                Check.Equal(640L, Int(await n.Run(0, ct, "LLEN", "q")), "every push landed");
                ConcurrentBag<string> popped = new ConcurrentBag<string>();
                await Parallel(Workers, async i =>
                {
                    for (int j = 0; j < 10; j++)
                    {
                        string? v = Bulk(await n.Run(i, ct, "RPOP", "q"));
                        if (v != null) popped.Add(v);
                    }
                });
                Check.Equal(640, Distinct(popped), "every element popped exactly once");
                Check.Equal(0L, Int(await n.Run(1, ct, "EXISTS", "q")), "the emptied list is gone");

                for (int i = 0; i < 10; i++) Ok(await n.Run(0, ct, "RPUSH", "r", "e" + i.ToString(CultureInfo.InvariantCulture)));
                await Parallel(Workers, async i =>
                {
                    for (int j = 0; j < 5; j++) Ok(await n.Run(i, ct, "LMOVE", "r", "r", "LEFT", "RIGHT"));
                });
                string all = await n.Run(1, ct, "LRANGE", "r", "0", "-1");
                Check.Equal(10, _BulkPattern.Matches(all).Count, "rotation keeps every element");
                Check.Equal(10, Distinct(Bulks(all)), "rotation keeps elements distinct");
            }));

            cases.Add(TwoNode("T-DEN-ATM-Sets", "2N atomicity: SADD and SPOP churn, SMOVE", async (n, ct) =>
            {
                await Parallel(Workers, async i =>
                {
                    for (int j = 0; j < 10; j++) Ok(await n.Run(i, ct, "SADD", "s", "m" + (i * 10 + j).ToString(CultureInfo.InvariantCulture)));
                });
                Check.Equal(640L, Int(await n.Run(0, ct, "SCARD", "s")), "every add landed");
                ConcurrentBag<string> popped = new ConcurrentBag<string>();
                await Parallel(Workers, async i =>
                {
                    for (int j = 0; j < 10; j++)
                    {
                        string? v = Bulk(await n.Run(i, ct, "SPOP", "s"));
                        if (v != null) popped.Add(v);
                    }
                });
                Check.Equal(640, Distinct(popped), "every member popped exactly once");

                Ok(await n.Run(0, ct, "SADD", "a", "m"));
                await Parallel(Workers, async i =>
                {
                    for (int j = 0; j < 5; j++) Ok(await n.Run(i, ct, "SMOVE", (i + j) % 2 == 0 ? "a" : "b", (i + j) % 2 == 0 ? "b" : "a", "m"));
                });
                long inA = Int(await n.Run(0, ct, "SISMEMBER", "a", "m"));
                long inB = Int(await n.Run(1, ct, "SISMEMBER", "b", "m"));
                Check.Equal(1L, inA + inB, "the member is in exactly one set");
            }));

            cases.Add(TwoNode("T-DEN-ATM-SortedSets", "2N atomicity: ZINCRBY, ZADD GT, ZPOPMIN", async (n, ct) =>
            {
                await Parallel(Workers, async i =>
                {
                    for (int j = 0; j < 10; j++) Ok(await n.Run(i, ct, "ZINCRBY", "z", "1", "m"));
                    Ok(await n.Run(i, ct, "ZADD", "g", "GT", i.ToString(CultureInfo.InvariantCulture), "m"));
                    for (int j = 0; j < 10; j++) Ok(await n.Run(i, ct, "ZADD", "p", (i * 10 + j).ToString(CultureInfo.InvariantCulture), "m" + (i * 10 + j).ToString(CultureInfo.InvariantCulture)));
                });
                Check.Equal(",640\r\n", await n.Run(0, ct, "ZSCORE", "z", "m"), "ZINCRBY total");
                Check.Equal(",63\r\n", await n.Run(1, ct, "ZSCORE", "g", "m"), "ZADD GT keeps the maximum");
                ConcurrentBag<string> popped = new ConcurrentBag<string>();
                await Parallel(Workers, async i =>
                {
                    for (int j = 0; j < 10; j++)
                    {
                        string r = await n.Run(i, ct, "ZPOPMIN", "p");
                        Ok(r);
                        foreach (string m in Bulks(r)) popped.Add(m);
                    }
                });
                Check.Equal(640, Distinct(popped), "every member popped exactly once");
            }));

            cases.Add(TwoNode("T-DEN-ATM-Geo", "2N atomicity: GEOADD racing GEOSEARCH", async (n, ct) =>
            {
                await Parallel(Workers, async i =>
                {
                    for (int j = 0; j < 4; j++)
                    {
                        string lon = (13.0 + (i * 4 + j) * 0.001).ToString(CultureInfo.InvariantCulture);
                        Ok(await n.Run(i, ct, "GEOADD", "g", lon, "52.5", "p" + (i * 4 + j).ToString(CultureInfo.InvariantCulture)));
                        Ok(await n.Run(i + 1, ct, "GEOSEARCH", "g", "FROMLONLAT", "13.1", "52.5", "BYRADIUS", "100", "km", "COUNT", "5"));
                    }
                });
                Check.Equal(256L, Int(await n.Run(0, ct, "ZCARD", "g")), "every point added");
            }));

            cases.Add(TwoNode("T-DEN-ATM-Streams", "2N atomicity: XADD id ordering, XREADGROUP exactly once", async (n, ct) =>
            {
                await Parallel(Workers, async i =>
                {
                    for (int j = 0; j < 10; j++) Ok(await n.Run(i, ct, "XADD", "x", "*", "f", "v"));
                });
                string range = await n.Run(0, ct, "XRANGE", "x", "-", "+");
                List<string> ids = Ids(range);
                Check.Equal(640, ids.Count, "every entry added");
                Check.True(StrictlyIncreasing(ids), "ids strictly increasing");
                Ok(await n.Run(0, ct, "XGROUP", "CREATE", "x", "g", "0"));
                ConcurrentBag<string> delivered = new ConcurrentBag<string>();
                await Parallel(Workers, async i =>
                {
                    while (true)
                    {
                        string r = await n.Run(i, ct, "XREADGROUP", "GROUP", "g", "c" + i.ToString(CultureInfo.InvariantCulture), "COUNT", "3", "STREAMS", "x", ">");
                        Ok(r);
                        List<string> got = Ids(r);
                        if (got.Count == 0) break;
                        foreach (string id in got) delivered.Add(id);
                    }
                });
                Check.Equal(640, delivered.Count, "every entry delivered");
                Check.Equal(640, Distinct(delivered), "no entry delivered twice");
            }));

            cases.Add(TwoNode("T-DEN-ATM-Transactions", "2N atomicity: EXEC batches and WATCH-guarded increments", async (n, ct) =>
            {
                await Parallel(Workers, async i =>
                {
                    for (int j = 0; j < 5; j++)
                    {
                        DataTypeTransactionRequest request = new DataTypeTransactionRequest();
                        request.Entries.Add(new DataTypeTransactionEntry(n.Context, DataTypeCommandParser.Parse("INCR", "a")));
                        request.Entries.Add(new DataTypeTransactionEntry(n.Context, DataTypeCommandParser.Parse("INCR", "b")));
                        DataTypeTransactionResult result = await n.Engine(i).TransactionExecuteAsync(n.Context, request, ct);
                        Check.True(result.Executed, "batch executed");
                    }
                });
                Check.Equal("320", Bulk(await n.Run(0, ct, "GET", "a")), "first counter");
                Check.Equal("320", Bulk(await n.Run(1, ct, "GET", "b")), "second counter moved with it");

                // Optimistic increments: WATCH, read, write in EXEC, retry when the watch fails.
                Ok(await n.Run(0, ct, "SET", "w", "0"));
                await Parallel(16, async i =>
                {
                    for (int j = 0; j < 5; j++)
                    {
                        while (true)
                        {
                            IDataTypeEngine e = n.Engine(i);
                            KeyVersionResult seen = await e.ValueVersionAsync(n.Context, new KeyRequest { Key = "w" }, ct);
                            long value = Int(":" + Bulk(await EngineScript.ExecuteAsync(e, n.Context, new[] { "GET", "w" }, ct)) + "\r\n");
                            DataTypeTransactionRequest request = new DataTypeTransactionRequest();
                            request.Watches.Add(new DataTypeWatch(n.Context.Container, "w", seen));
                            request.Entries.Add(new DataTypeTransactionEntry(n.Context, DataTypeCommandParser.Parse("SET", "w", (value + 1).ToString(CultureInfo.InvariantCulture))));
                            DataTypeTransactionResult result = await e.TransactionExecuteAsync(n.Context, request, ct);
                            if (result.Executed) break;
                        }
                    }
                });
                Check.Equal("80", Bulk(await n.Run(0, ct, "GET", "w")), "no lost update through WATCH");
            }));
        }

        #endregion

        #region Private-Methods-Streams

        private static void AddStreams(List<TestCaseDescriptor> cases)
        {
            cases.Add(TwoNode("T-DEN-StreamIds2N", "Stream ids strictly increasing under concurrency across two nodes", async (n, ct) =>
            {
                ConcurrentBag<string> returned = new ConcurrentBag<string>();
                await Parallel(Workers, async i =>
                {
                    for (int j = 0; j < 20; j++) returned.Add(Bulk(await n.Run(i, ct, "XADD", "x", "*", "n", i.ToString(CultureInfo.InvariantCulture)))!);
                });
                List<string> ids = Ids(await n.Run(1, ct, "XRANGE", "x", "-", "+"));
                Check.Equal(Workers * 20, ids.Count, "every entry stored");
                Check.True(StrictlyIncreasing(ids), "ids strictly increasing in the stream");
                Check.Equal(Workers * 20, Distinct(returned), "every XADD returned a distinct id");
            }));

            cases.Add(TwoNode("T-DEN-Pending2N-Deliver", "Pending list matches deliveries across two nodes", async (n, ct) =>
            {
                for (int i = 0; i < 200; i++) Ok(await n.Run(0, ct, "XADD", "x", "*", "f", "v"));
                Ok(await n.Run(0, ct, "XGROUP", "CREATE", "x", "g", "0"));
                ConcurrentBag<string> delivered = new ConcurrentBag<string>();
                await Parallel(16, async i =>
                {
                    while (true)
                    {
                        List<string> got = Ids(await n.Run(i, ct, "XREADGROUP", "GROUP", "g", "c" + (i % 4).ToString(CultureInfo.InvariantCulture), "COUNT", "2", "STREAMS", "x", ">"));
                        if (got.Count == 0) break;
                        foreach (string id in got) delivered.Add(id);
                    }
                });
                Check.Equal(200, Distinct(delivered), "each entry delivered once");
                string summary = await n.Run(1, ct, "XPENDING", "x", "g");
                Check.True(summary.StartsWith("*4\r\n:200\r\n", StringComparison.Ordinal), "pending summary counts every delivery: " + summary);
                string detail = await n.Run(0, ct, "XPENDING", "x", "g", "-", "+", "1000");
                Check.Equal(200, Distinct(Ids(detail)), "pending detail lists each entry once");
            }));

            cases.Add(TwoNode("T-DEN-Pending2N-AckClaim", "XACK and XCLAIM racing across two nodes keep the pending list consistent", async (n, ct) =>
            {
                for (int i = 0; i < 200; i++) Ok(await n.Run(0, ct, "XADD", "x", "*", "f", "v"));
                Ok(await n.Run(0, ct, "XGROUP", "CREATE", "x", "g", "0"));
                List<string> ids = Ids(await n.Run(0, ct, "XREADGROUP", "GROUP", "g", "c0", "COUNT", "200", "STREAMS", "x", ">"));
                Check.Equal(200, ids.Count, "all delivered to c0");
                ConcurrentBag<string> claimed = new ConcurrentBag<string>();
                await Parallel(ids.Count, async i =>
                {
                    if (i % 2 == 0)
                    {
                        Check.Equal(":1\r\n", await n.Run(1, ct, "XACK", "x", "g", ids[i]), "ack");
                    }
                    else
                    {
                        foreach (string id in Ids(await n.Run(0, ct, "XCLAIM", "x", "g", "c" + (i % 3 + 1).ToString(CultureInfo.InvariantCulture), "0", ids[i]))) claimed.Add(id);
                        // A racing ack of an already claimed entry.
                        Ok(await n.Run(1, ct, "XACK", "x", "g", ids[i - 1]));
                    }
                });
                Check.Equal(100, Distinct(claimed), "every odd entry claimed once");
                string detail = await n.Run(1, ct, "XPENDING", "x", "g", "-", "+", "1000");
                List<string> pending = Ids(detail);
                Check.Equal(100, pending.Count, "only the claimed entries remain pending");
                Check.Equal(100, Distinct(pending), "no duplicate pending entry");
                Check.False(detail.Contains("$2\r\nc0\r\n", StringComparison.Ordinal), "nothing still owned by c0");
            }));
        }

        #endregion

        #region Private-Methods-Scan

        private static void AddScan(List<TestCaseDescriptor> cases)
        {
            cases.Add(TwoNode("T-DEN-Scan-CrossNode", "A SCAN started on one node continues on the other", async (n, ct) =>
            {
                for (int i = 0; i < 300; i++) Ok(await n.Run(0, ct, "SET", "k" + i.ToString(CultureInfo.InvariantCulture), "v"));
                HashSet<string> seen = await ScanAllAsync(n, ct, true, "k*");
                Check.Equal(300, seen.Count, "every key returned across alternating nodes");
            }));

            cases.Add(TwoNode("T-DEN-Scan-Stable", "Keys present for a whole SCAN are returned despite concurrent writes", async (n, ct) =>
            {
                for (int i = 0; i < 300; i++) Ok(await n.Run(0, ct, "SET", "k" + i.ToString(CultureInfo.InvariantCulture), "v"));
                using (CancellationTokenSource stop = new CancellationTokenSource())
                {
                    Task churn = Task.Run(async () =>
                    {
                        int i = 0;
                        while (!stop.IsCancellationRequested)
                        {
                            await n.Run(i, ct, i % 2 == 0 ? "SET" : "DEL", "t" + (i % 50).ToString(CultureInfo.InvariantCulture), "v");
                            i++;
                        }
                    });
                    HashSet<string> seen = await ScanAllAsync(n, ct, true, "k*");
                    stop.Cancel();
                    await churn;
                    Check.Equal(300, seen.Count, "every stable key returned");
                }
            }));

            cases.Add(TwoNode("T-DEN-Scan-Cursor", "A cursor names the same page on either node and bad cursors are rejected", async (n, ct) =>
            {
                for (int i = 0; i < 300; i++) Ok(await n.Run(0, ct, "SET", "k" + i.ToString(CultureInfo.InvariantCulture), "v"));
                string first = await n.Run(0, ct, "SCAN", "0", "COUNT", "50");
                string cursor = Bulks(first)[0];
                Check.True(cursor != "0", "a first page of 300 keys continues");
                string a = await n.Run(0, ct, "SCAN", cursor, "COUNT", "50");
                string b = await n.Run(1, ct, "SCAN", cursor, "COUNT", "50");
                Check.Equal(SortedJoin(Bulks(a)), SortedJoin(Bulks(b)), "same page on both nodes");
                Check.Equal("-ERR invalid cursor\r\n", await n.Run(1, ct, "SCAN", "-1"), "negative cursor");
            }));
        }

        private static async Task<HashSet<string>> ScanAllAsync(Nodes n, CancellationToken ct, bool alternate, string pattern)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            string cursor = "0";
            int page = 0;
            do
            {
                List<string> parts = Bulks(await n.Run(alternate ? page : 0, ct, "SCAN", cursor, "MATCH", pattern, "COUNT", "37"));
                cursor = parts[0];
                for (int i = 1; i < parts.Count; i++) seen.Add(parts[i]);
                page++;
                Check.True(page < 10000, "scan terminates");
            }
            while (cursor != "0");
            return seen;
        }

        #endregion

        #region Private-Methods-Replace

        private static void AddReplace(List<TestCaseDescriptor> cases)
        {
            string[] types = new[] { "hash", "list", "set", "zset", "stream" };
            foreach (string type in types)
            {
                string t = type;
                cases.Add(TwoNode("T-DEN-Replace-StringTo-" + t, "Replace a string with a " + t + " through the replace path", async (n, ct) =>
                {
                    Ok(await n.Run(0, ct, "SET", "k", "old"));
                    Extent before = (await n.Stack1.Db.Extents.ReadActiveAsync(n.Container.Id, "k", ct))!;
                    ValueReplaceResult r = await n.Engine(1).ValueReplaceAsync(n.Context, new ValueReplaceRequest { Key = "k", Envelope = Envelope(t) }, ct);
                    Check.False(r.Deleted, "written");
                    Check.Equal(t, Simple(await n.Run(0, ct, "TYPE", "k")), "type changed");
                    Check.Equal("-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", await n.Run(0, ct, "GET", "k"), "no string any more");
                    await WaitGoneAsync(n.Stack1, before.StorageLocation, ct);
                    Ok(await n.Run(1, ct, "SET", "k", "back"));
                    Check.Equal("back", Bulk(await n.Run(0, ct, "GET", "k")), "and back to a string");
                }));

                cases.Add(TwoNode("T-DEN-Replace-" + t + "-ToString", "Replace a " + t + " with a string and purge its member rows", async (n, ct) =>
                {
                    await n.Engine(0).ValueReplaceAsync(n.Context, new ValueReplaceRequest { Key = "k", Envelope = Envelope(t) }, ct);
                    Extent before = (await n.Stack1.Db.Extents.ReadActiveAsync(n.Container.Id, "k", ct))!;
                    Check.Equal(t, Simple(await n.Run(1, ct, "TYPE", "k")), "structured first");
                    Ok(await n.Run(1, ct, "SET", "k", "s"));
                    Check.Equal("s", Bulk(await n.Run(0, ct, "GET", "k")), "string now");
                    Check.Equal(0L, Convert.ToInt64(await DurableTestHelper.ScalarAsync(n.Stack1.Db, "SELECT count(*) FROM extents WHERE id = @p0;", ct, before.Id), CultureInfo.InvariantCulture), "old row and member rows purged");
                    Ok(await n.Run(0, ct, "DEL", "k"));
                    await n.Engine(1).ValueReplaceAsync(n.Context, new ValueReplaceRequest { Key = "k", Envelope = Envelope(t) }, ct);
                    Check.Equal(t, Simple(await n.Run(0, ct, "TYPE", "k")), "and back to structured");
                }));
            }
        }

        private static ValueEnvelope Envelope(string type)
        {
            switch (type)
            {
                case "hash": return DurableTestHelper.Hash("a", "1", "b", "2");
                case "list": return DurableTestHelper.List("a", "b");
                case "set": return DurableTestHelper.Set("a", "b");
                case "zset": return DurableTestHelper.SortedSet(new[] { "a", "b" }, new[] { 1.0, 2.0 });
                default:
                    StreamEnvelope s = new StreamEnvelope();
                    s.Entries.Add(new StreamEntry(new StreamId(1, 1), new List<byte[]> { DurableTestHelper.B("f"), DurableTestHelper.B("v") }));
                    s.LastId = new StreamId(1, 1);
                    s.EntriesAdded = 1;
                    return s;
            }
        }

        private static async Task WaitGoneAsync(ServiceStack stack, string location, CancellationToken ct)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (await stack.Storage.ExistsAsync(location, ct))
            {
                Check.True(sw.Elapsed < TimeSpan.FromSeconds(30), "replaced extent file removed");
                await Task.Delay(50, ct);
            }
        }

        #endregion

        #region Private-Methods-Incr

        private static void AddIncr(List<TestCaseDescriptor> cases)
        {
            cases.Add(TwoNode("T-DEN-Incr-Atomic", "INCR, INCRBY, DECR, DECRBY atomic across two nodes with no retries", async (n, ct) =>
            {
                await Parallel(128, async i =>
                {
                    for (int j = 0; j < 5; j++)
                    {
                        Ok(await n.Run(i, ct, "INCRBY", "k", "3"));
                        Ok(await n.Run(i, ct, "DECR", "k"));
                        Ok(await n.Run(i, ct, "INCR", "k"));
                        Ok(await n.Run(i, ct, "DECRBY", "k", "2"));
                    }
                });
                Check.Equal("640", Bulk(await n.Run(0, ct, "GET", "k")), "exact total");
            }));

            cases.Add(TwoNode("T-DEN-Incr-CasIgnored", "INCRBYFLOAT and INCREX exact under contention; CasRetryCount is never consulted", async (n, ct) =>
            {
                n.Stack1.Settings.Resp.CasRetryCount = 1;
                n.Stack2.Settings.Resp.CasRetryCount = 1;
                await Parallel(128, async i =>
                {
                    for (int j = 0; j < 4; j++)
                    {
                        Ok(await n.Run(i, ct, "INCRBYFLOAT", "f", "0.25"));
                        Ok(await n.Run(i, ct, "INCREX", "x", "BYINT", "2"));
                    }
                });
                Check.Equal("128", Bulk(await n.Run(0, ct, "GET", "f")), "float total");
                Check.Equal("1024", Bulk(await n.Run(1, ct, "GET", "x")), "INCREX total");
            }));

            cases.Add(TwoNode("T-DEN-Combined", "Commands that share a transaction keep their own replies: places in a list, errors, and cancellations, from two nodes", async (n, ct) =>
            {
                const int commands = 400;
                string[] replies = new string[commands];
                bool[] cancelled = new bool[commands];
                Ok(await n.Run(0, ct, "RPUSH", "q", "first").ConfigureAwait(false));
                await Parallel(commands, async i =>
                {
                    using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        // Every fifth command is refused, and every seventh gives up while it waits.
                        if (i % 7 == 0) cts.CancelAfter(1 + i % 20);
                        try
                        {
                            replies[i] = i % 5 == 0
                                ? await n.Run(i, cts.Token, "INCR", "q").ConfigureAwait(false)
                                : await n.Run(i, cts.Token, "RPUSH", "q", "v" + i).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                        {
                            cancelled[i] = true;
                        }
                    }
                }).ConfigureAwait(false);

                List<string> values = Bulks(await n.Run(1, ct, "LRANGE", "q", "0", "-1").ConfigureAwait(false));
                Check.Equal(values.Count, Distinct(values), "no command was applied twice");
                int pushed = 0;
                for (int i = 0; i < commands; i++)
                {
                    if (cancelled[i])
                    {
                        // Cancelled before it ran or while it committed: it may be there, at most once.
                        Check.Equal(0, i % 7, "only a command that was cancelled gave up");
                        if (values.Contains("v" + i)) pushed++;
                    }
                    else if (i % 5 == 0)
                    {
                        Check.True(replies[i].StartsWith("-WRONGTYPE", StringComparison.Ordinal), "INCR of a list is refused: " + replies[i]);
                    }
                    else
                    {
                        Check.Equal("v" + i, values[(int)Int(replies[i]) - 1], "the reply is the place of the value it pushed");
                        pushed++;
                    }
                }
                Check.Equal(pushed + 1, values.Count, "nothing else was pushed");
                Check.Equal((long)values.Count, Int(await n.Run(0, ct, "LLEN", "q").ConfigureAwait(false)), "LLEN agrees");
            }));
        }

        #endregion

        #region Private-Methods-Failures

        private static void AddFailures(List<TestCaseDescriptor> cases)
        {
            cases.Add(TwoNode("T-DEN-ConnDrop", "A PostgreSQL connection drop mid-command rolls back cleanly", async (n, ct) =>
            {
                Ok(await n.Run(0, ct, "RPUSH", "l", "x"));
                Ok(await n.Run(0, ct, "SET", "s", "old"));
                PostgresqlDataTypeEngine engine = (PostgresqlDataTypeEngine)n.Engine(0);
                engine.BeforeCommitHook = async (conn, token) =>
                {
                    int pid = conn.ProcessID;
                    await DurableTestHelper.ScalarAsync(n.Stack1.Db, "SELECT pg_terminate_backend(@p0);", token, pid);
                };
                try
                {
                    await ExpectFailureAsync(engine, n.Context, ct, "RPUSH", "l", "a", "b");
                    await ExpectFailureAsync(engine, n.Context, ct, "SET", "s", "new");
                    await ExpectFailureAsync(engine, n.Context, ct, "HSET", "h", "f", "v");
                }
                finally
                {
                    engine.BeforeCommitHook = null;
                }
                Check.Equal("*1\r\n$1\r\nx\r\n", await n.Run(1, ct, "LRANGE", "l", "0", "-1"), "list unchanged");
                Check.Equal("old", Bulk(await n.Run(1, ct, "GET", "s")), "string unchanged");
                Check.Equal(0L, Int(await n.Run(1, ct, "EXISTS", "h")), "nothing created");
                Ok(await n.Run(0, ct, "RPUSH", "l", "y"));
                Check.Equal(2L, Int(await n.Run(0, ct, "LLEN", "l")), "the engine works after the drop");
            }));

            cases.Add(TwoNode("T-DEN-CommitInDoubt", "A write that committed as its connection dropped keeps its file", async (n, ct) =>
            {
                Ok(await n.Run(0, ct, "SET", "s", "old"));
                PostgresqlDataTypeEngine engine = (PostgresqlDataTypeEngine)n.Engine(0);
                engine.BeforeCommitHook = async (conn, token) =>
                {
                    // PostgreSQL commits, and the acknowledgement never reaches the node.
                    int pid = conn.ProcessID;
                    await using (NpgsqlCommand commit = new NpgsqlCommand("COMMIT;", conn)) await commit.ExecuteNonQueryAsync(token);
                    await DurableTestHelper.ScalarAsync(n.Stack1.Db, "SELECT pg_terminate_backend(@p0);", token, pid);
                    await using (NpgsqlCommand broken = new NpgsqlCommand("SELECT 1;", conn)) await broken.ExecuteNonQueryAsync(token);
                };
                try
                {
                    await ExpectFailureAsync(engine, n.Context, ct, "SET", "s", "new");
                }
                finally
                {
                    engine.BeforeCommitHook = null;
                }
                Extent live = (await n.Stack1.Db.Extents.ReadActiveAsync(n.Container.Id, "s", ct))!;
                Check.True(await n.Stack1.Storage.ExistsAsync(live.StorageLocation!, ct), "the live row's file exists");
                Check.Equal("new", Bulk(await n.Run(1, ct, "GET", "s")), "the committed value is readable");
            }));

            cases.Add(TwoNode("T-DEN-AbandonPending", "Abandoning a write removes its file only when the write did not commit", async (n, ct) =>
            {
                Ok(await n.Run(0, ct, "SET", "s", "v"));
                Extent live = (await n.Stack1.Db.Extents.ReadActiveAsync(n.Container.Id, "s", ct))!;
                int destroyed = 0;
                Func<CancellationToken, Task> destroy = _ => { destroyed++; return Task.CompletedTask; };
                Check.False(await n.Stack1.Db.Extents.AbandonPendingAsync(live.Id, destroy, ct), "a committed write is not abandoned");
                Check.Equal(0, destroyed, "its file is kept");
                Check.True(await n.Stack1.Db.Extents.AbandonPendingAsync("ext_lostintent", destroy, ct), "a write whose intent was lost is abandoned");
                Check.Equal(1, destroyed, "and its file removed");
            }));

            cases.Add(TwoNode("T-DEN-AbandonLater", "A failed write whose intent a crash of PostgreSQL lost has its file removed once PostgreSQL answers", async (n, ct) =>
            {
                PostgresqlDataTypeEngine engine = (PostgresqlDataTypeEngine)n.Engine(0);
                string database = (string)(await DurableTestHelper.ScalarAsync(n.Stack1.Db, "SELECT current_database()::text;", ct))!;
                Check.True(database.StartsWith("pepperx_test_", StringComparison.Ordinal), "a database of this test");
                string? file = null;
                await using (NpgsqlConnection admin = new NpgsqlConnection(TestEnvironment.AdminConnectionString()))
                {
                    await admin.OpenAsync(ct);
                    engine.BeforeCommitHook = async (conn, token) =>
                    {
                        // As a crash in the middle of the write: the transaction and its intent are lost, and PostgreSQL takes no connections for a while.
                        await RunAsync(admin, "SELECT pg_terminate_backend(" + conn.ProcessID.ToString(CultureInfo.InvariantCulture) + ", 10000);", token);
                        file = (string?)await DurableTestHelper.ScalarAsync(n.Stack1.Db, "DELETE FROM extents WHERE container_id = @p0 AND state = 'Pending' RETURNING storage_location;", token, n.Container.Id);
                        await RunAsync(admin, "ALTER DATABASE " + database + " WITH ALLOW_CONNECTIONS false;", token);
                        await RunAsync(admin, "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '" + database + "';", token);
                    };
                    try
                    {
                        await ExpectFailureAsync(engine, n.Context, ct, "SET", "s", "never committed");
                        Check.True(file != null && System.IO.Directory.GetFiles(n.Stack1.Settings.Storage.Disk.RootDirectory, n.Stack1.Storage.ExtentIdOf(file) + ".*", System.IO.SearchOption.AllDirectories).Length == 1, "the file is there while PostgreSQL is down");
                    }
                    finally
                    {
                        engine.BeforeCommitHook = null;
                        await RunAsync(admin, "ALTER DATABASE " + database + " WITH ALLOW_CONNECTIONS true;", CancellationToken.None);
                    }
                }
                string root = n.Stack1.Settings.Storage.Disk.RootDirectory;
                Check.True(await TestWait.UntilAsync(() => Task.FromResult(System.IO.Directory.GetFiles(root, n.Stack1.Storage.ExtentIdOf(file!) + ".*", System.IO.SearchOption.AllDirectories).Length == 0), ct), "the file goes");
                Ok(await n.Run(0, ct, "SET", "s", "v"));
                Check.Equal("v", Bulk(await n.Run(1, ct, "GET", "s")), "writes go on");
            }, true));

            cases.Add(TwoNode("T-DEN-LateChange", "A change that began before the last snapshot was recorded still reaches a file", async (n, ct) =>
            {
                string[][] changes = new string[][]
                {
                    new string[] { "RPUSH", "l", "b" }, new string[] { "EXPIRE", "e", "1000" }, new string[] { "RENAME", "r", "r2" }
                };
                using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(n.Stack1, 0))
                {
                    foreach (string[] change in changes)
                    {
                        string key = change[1];
                        Ok(await n.Run(0, ct, "RPUSH", key, "a"));
                        Extent live = (await n.Stack1.Db.Extents.ReadActiveAsync(n.Container.Id, key, ct))!;
                        await using (NpgsqlConnection holder = await DurableTestHelper.Pg(n.Stack1.Db).DataSource.OpenConnectionAsync(ct))
                        {
                            string id = KeyLockOrder.LockId(n.Container.Id, key).ToString(CultureInfo.InvariantCulture);
                            await RunAsync(holder, "SELECT pg_advisory_lock(" + id + ");", ct);
                            Task<string> command = n.Run(0, ct, change);
                            Check.True(await TestWait.UntilAsync(async () => Convert.ToInt64(await DurableTestHelper.ScalarAsync(n.Stack1.Db, "SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND NOT granted AND ((classid::bigint << 32) | objid::bigint) = @p0;", ct, KeyLockOrder.LockId(n.Container.Id, key)), CultureInfo.InvariantCulture) > 0, ct), change[0] + " waits");
                            await DurableTestHelper.ExecAsync(n.Stack1.Db, "UPDATE extents SET snapshot_utc = NULL WHERE id = @p0;", ct, live.Id);
                            Check.True(await writer.WriteSnapshotAsync(live.Id, ct), "a snapshot while " + change[0] + " waits");
                            await RunAsync(holder, "SELECT pg_advisory_unlock(" + id + ");", ct);
                            Ok(await command);
                        }

                        Extent changed = (await n.Stack1.Db.Extents.ReadByIdAsync(live.Id, ct))!;
                        Check.True(changed.Version > live.Version && changed.SnapshotUtc < changed.LastUpdateUtc, change[0] + " leaves the snapshot stale: " + changed.SnapshotUtc?.ToString("O") + " and " + changed.LastUpdateUtc.ToString("O"));
                        Check.True(await writer.WriteSnapshotAsync(live.Id, ct), change[0] + " is written");
                        changed = (await n.Stack1.Db.Extents.ReadByIdAsync(live.Id, ct))!;
                        Check.Equal(changed.Version, (await n.Stack1.Storage.ReadHeaderAsync(changed.StorageLocation!, ct)).Version, change[0] + " is in the file");
                    }
                }

                // Values that missed their snapshot before this was fixed are found once, by a migration.
                Extent missed = (await n.Stack1.Db.Extents.ReadActiveAsync(n.Container.Id, "l", ct))!;
                Extent whole = (await n.Stack1.Db.Extents.ReadActiveAsync(n.Container.Id, "e", ct))!;
                await DurableTestHelper.ExecAsync(n.Stack1.Db, "UPDATE extents SET version = version + 1, last_update_utc = snapshot_utc - interval '1 second' WHERE id = @p0;", ct, missed.Id);
                foreach (string statement in PostgresqlMigrations.All().First(m => m.Version == 17).Statements) await DurableTestHelper.ExecAsync(n.Stack1.Db, statement, ct);
                Check.True((await n.Stack1.Db.Extents.ReadByIdAsync(missed.Id, ct))!.SnapshotUtc == null, "the one that missed it is stale");
                Check.Equal(whole.SnapshotUtc, (await n.Stack1.Db.Extents.ReadByIdAsync(whole.Id, ct))!.SnapshotUtc, "the others are not written again");
            }, true));

            cases.Add(TwoNode("T-DEN-SharedKeyLock", "A whole-value write waits for a command that holds the key", async (n, ct) =>
            {
                Ok(await n.Run(0, ct, "SET", "k", "a"));
                PostgresqlDataTypeEngine engine = (PostgresqlDataTypeEngine)n.Engine(0);
                TaskCompletionSource holding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                TaskCompletionSource release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                engine.BeforeCommitHook = async (conn, token) =>
                {
                    holding.TrySetResult();
                    await release.Task.WaitAsync(TimeSpan.FromSeconds(30), token);
                };
                try
                {
                    // The key does not exist yet, so there is no row to wait on: only the advisory lock holds the write back.
                    Task<string> command = n.Run(0, ct, "INCR", "fresh");
                    await holding.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
                    Task write = Task.Run(async () =>
                    {
                        using (System.IO.MemoryStream body = new System.IO.MemoryStream(Encoding.UTF8.GetBytes("40")))
                        {
                            await n.Stack2.Writes.WriteAsync(n.Container.Name, "fresh", body, "text/plain", null, null, null, false, ct);
                        }
                    }, ct);
                    Stopwatch sw = Stopwatch.StartNew();
                    long waiting = 0;
                    while (waiting == 0 && !write.IsCompleted && sw.Elapsed < TimeSpan.FromSeconds(20))
                    {
                        waiting = Convert.ToInt64(await DurableTestHelper.ScalarAsync(n.Stack1.Db, "SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND NOT granted AND ((classid::bigint << 32) | objid::bigint) = @p0;", ct, KeyLockOrder.LockId(n.Container.Id, "fresh")), CultureInfo.InvariantCulture);
                        await Task.Delay(20, ct);
                    }
                    release.TrySetResult();
                    Ok(await command);
                    await write;
                    Check.Equal(1L, waiting, "the write waited on the command's key lock");
                }
                finally
                {
                    release.TrySetResult();
                    engine.BeforeCommitHook = null;
                }
                Check.Equal(41L, Int(await n.Run(0, ct, "INCR", "fresh")), "the write landed after the command");
                await AccountingAsync(n, ct);
            }));

            cases.Add(TwoNode("T-DEN-FlushRacesCommands", "FLUSHDB racing writers fails no command and keeps the container's counters exact", async (n, ct) =>
            {
                await Parallel(24, async i =>
                {
                    for (int j = 0; j < 15; j++)
                    {
                        if (i == 0) Ok(await n.Run(j, ct, "FLUSHDB"));
                        else if (i % 3 == 0) Ok(await n.Run(i, ct, "HSET", "h" + (i % 2), "f" + j, "value"));
                        else if (i % 3 == 1) Ok(await n.Run(i, ct, "SADD", "s" + (i % 2), "m" + i + "-" + j));
                        else Ok(await n.Run(i, ct, "INCR", "c" + (i % 2)));
                    }
                });
                await AccountingAsync(n, ct);
            }));

            cases.Add(DeadlockCase());

            string[][] writes = new[]
            {
                new[] { "hash", "HSET", "k", "f1", "x", "f2", "y", "f3", "z" },
                new[] { "list", "RPUSH", "k", "x", "y", "z" },
                new[] { "set", "SADD", "k", "x", "y", "z" },
                new[] { "zset", "ZADD", "k", "1", "x", "2", "y", "3", "z" },
                new[] { "stream", "XADD", "k", "*", "f", "x" }
            };
            foreach (string[] w in writes)
            {
                string[] write = w;
                cases.Add(TwoNode("T-DEN-Injected-" + write[0], "An injected failure mid-command leaves no partial " + write[0] + " changes", async (n, ct) =>
                {
                    await n.Engine(0).ValueReplaceAsync(n.Context, new ValueReplaceRequest { Key = "k", Envelope = Envelope(write[0]) }, ct);
                    ValueReadResult before = await n.Engine(0).ValueReadAsync(n.Context, new ValueReadRequest { Key = "k" }, ct);
                    PostgresqlDataTypeEngine engine = (PostgresqlDataTypeEngine)n.Engine(0);
                    engine.BeforeCommitHook = (conn, token) => throw new InvalidOperationException("injected");
                    try
                    {
                        string[] args = new string[write.Length - 1];
                        Array.Copy(write, 1, args, 0, args.Length);
                        await ExpectFailureAsync(engine, n.Context, ct, args);
                    }
                    finally
                    {
                        engine.BeforeCommitHook = null;
                    }
                    ValueReadResult after = await n.Engine(1).ValueReadAsync(n.Context, new ValueReadRequest { Key = "k" }, ct);
                    Check.Equal(before.Version, after.Version, "version unchanged");
                    Check.Equal(before.Envelope!.Count, after.Envelope!.Count, "member count unchanged");
                    Check.Equal(Convert.ToBase64String(ValueEnvelopeWriter.Write(before.Envelope)), Convert.ToBase64String(ValueEnvelopeWriter.Write(after.Envelope)), "members unchanged");
                }));
            }
        }

        private static TestCaseDescriptor DeadlockCase()
        {
            return TwoNode("T-DEN-Deadlock60s", "A deadlock-prone pair of multi-key commands never deadlocks over 60 seconds", async (n, ct) =>
            {
                Ok(await n.Run(0, ct, "SADD", "a", "m1", "m2", "m3"));
                Ok(await n.Run(0, ct, "SADD", "b", "n1", "n2", "n3"));
                Ok(await n.Run(0, ct, "RPUSH", "la", "1", "2", "3"));
                Ok(await n.Run(0, ct, "RPUSH", "lb", "4", "5", "6"));
                DateTime until = DateTime.UtcNow.AddSeconds(60);
                long ops = 0;
                await Parallel(8, async i =>
                {
                    while (DateTime.UtcNow < until)
                    {
                        bool forward = i % 2 == 0;
                        Ok(await n.Run(i, ct, "SMOVE", forward ? "a" : "b", forward ? "b" : "a", forward ? "m1" : "m1"));
                        Ok(await n.Run(i, ct, "SUNIONSTORE", forward ? "u" : "v", forward ? "a" : "b", forward ? "b" : "a"));
                        Ok(await n.Run(i, ct, "LMOVE", forward ? "la" : "lb", forward ? "lb" : "la", "LEFT", "RIGHT"));
                        Ok(await n.Run(i, ct, "SINTERCARD", "2", forward ? "a" : "b", forward ? "b" : "a"));
                        Interlocked.Add(ref ops, 4);
                    }
                });
                Check.True(ops > 100, "work was done: " + ops);
                Check.Equal(6L, Int(await n.Run(0, ct, "LLEN", "la")) + Int(await n.Run(1, ct, "LLEN", "lb")), "list elements conserved");
            });
        }

        private static async Task AccountingAsync(Nodes n, CancellationToken ct)
        {
            string actual = Convert.ToString(await DurableTestHelper.ScalarAsync(n.Stack1.Db, "SELECT count(*) || '/' || COALESCE(sum(size_bytes), 0) FROM extents WHERE container_id = @p0 AND state = 'Active';", ct, n.Container.Id), CultureInfo.InvariantCulture)!;
            string counted = Convert.ToString(await DurableTestHelper.ScalarAsync(n.Stack1.Db, "SELECT sum(object_count) || '/' || sum(total_bytes) FROM container_counters WHERE container_id = @p0;", ct, n.Container.Id), CultureInfo.InvariantCulture)!;
            Check.Equal(actual, counted, "container counters match the live rows");
        }

        private static async Task ExpectFailureAsync(IDataTypeEngine engine, DataTypeContext context, CancellationToken ct, params string[] args)
        {
            bool failed = false;
            try
            {
                await EngineScript.ExecuteAsync(engine, context, args, ct);
            }
            catch (Exception e) when (!(e is OperationCanceledException) || !ct.IsCancellationRequested)
            {
                failed = true;
            }
            Check.True(failed, args[0] + " failed");
        }

        #endregion

        #region Private-Methods-Budgets

        private static void AddBudgets(List<TestCaseDescriptor> cases)
        {
            cases.Add(TwoNode("T-DEN-ListBudget", "LINDEX and LRANGE on a 1,000,000-element list within budget", async (n, ct) =>
            {
                ListEnvelope list = new ListEnvelope();
                for (int i = 0; i < 1000000; i++) list.Elements.Add(Encoding.ASCII.GetBytes(i.ToString(CultureInfo.InvariantCulture)));
                await n.Engine(0).ValueReplaceAsync(n.Context, new ValueReplaceRequest { Key = "big", Envelope = list }, ct);
                try
                {
                    Stopwatch sw = Stopwatch.StartNew();
                    Check.Equal("500000", Bulk(await n.Run(1, ct, "LINDEX", "big", "500000")), "middle element");
                    Check.Equal("999999", Bulk(await n.Run(1, ct, "LINDEX", "big", "-1")), "last element");
                    Check.True(sw.Elapsed < TimeSpan.FromSeconds(5), "LINDEX within 5 s: " + sw.Elapsed);
                    sw.Restart();
                    List<string> page = Bulks(await n.Run(0, ct, "LRANGE", "big", "999900", "999999"));
                    Check.Equal(100, page.Count, "page of 100");
                    Check.Equal("999900", page[0], "page start");
                    Check.True(sw.Elapsed < TimeSpan.FromSeconds(5), "LRANGE within 5 s: " + sw.Elapsed);
                }
                finally
                {
                    await n.Run(0, ct, "DEL", "big");
                }
            }));

            const int keyCount = 1000000;
            cases.Add(KeyspaceCase("DBSIZE", "DBSIZE over 1,000,000 keys within budget", keyCount, async (engine, context, ct) =>
            {
                Stopwatch sw = Stopwatch.StartNew();
                Check.Equal((long)keyCount, Int(await EngineScript.ExecuteAsync(engine, context, new[] { "DBSIZE" }, ct)), "live keys only");
                Check.True(sw.Elapsed < TimeSpan.FromSeconds(5), "DBSIZE within 5 s: " + sw.Elapsed);
            }));
            cases.Add(KeyspaceCase("KEYS", "KEYS with a narrow pattern over 1,000,000 keys within budget", keyCount, async (engine, context, ct) =>
            {
                Stopwatch sw = Stopwatch.StartNew();
                List<string> keys = Bulks(await EngineScript.ExecuteAsync(engine, context, new[] { "KEYS", "key:12345?" }, ct));
                Check.Equal(10, keys.Count, "ten matches");
                Check.True(sw.Elapsed < TimeSpan.FromSeconds(30), "KEYS within 30 s: " + sw.Elapsed);
            }));
            cases.Add(KeyspaceCase("KEYSAll", "KEYS * returns every live key and no expired one", keyCount, async (engine, context, ct) =>
            {
                string reply = await EngineScript.ExecuteAsync(engine, context, new[] { "KEYS", "*" }, ct);
                Check.True(reply.StartsWith("*" + keyCount.ToString(CultureInfo.InvariantCulture) + "\r\n", StringComparison.Ordinal), "count of live keys");
                Check.False(reply.Contains("expired:", StringComparison.Ordinal), "no expired key");
            }));
            cases.Add(KeyspaceCase("ScanAll", "A full SCAN over 1,000,000 keys returns each key within budget", keyCount, async (engine, context, ct) =>
            {
                Stopwatch sw = Stopwatch.StartNew();
                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                string cursor = "0";
                do
                {
                    List<string> parts = Bulks(await EngineScript.ExecuteAsync(engine, context, new[] { "SCAN", cursor, "COUNT", "10000" }, ct));
                    cursor = parts[0];
                    for (int i = 1; i < parts.Count; i++) seen.Add(parts[i]);
                }
                while (cursor != "0");
                Check.Equal(keyCount, seen.Count, "every key once");
                Check.True(sw.Elapsed < TimeSpan.FromSeconds(120), "full SCAN within 120 s: " + sw.Elapsed);
            }));
            cases.Add(KeyspaceCase("ScanMatch", "SCAN MATCH pages over 1,000,000 keys within budget", keyCount, async (engine, context, ct) =>
            {
                Stopwatch sw = Stopwatch.StartNew();
                List<string> parts = Bulks(await EngineScript.ExecuteAsync(engine, context, new[] { "SCAN", "0", "MATCH", "key:1*", "COUNT", "1000" }, ct));
                for (int i = 1; i < parts.Count; i++) Check.True(parts[i].StartsWith("key:1", StringComparison.Ordinal), "match filter");
                Check.True(sw.Elapsed < TimeSpan.FromSeconds(5), "one SCAN page within 5 s: " + sw.Elapsed);
            }));
            cases.Add(KeyspaceCase("ScanType", "SCAN TYPE filters by type over 1,000,000 keys", keyCount, async (engine, context, ct) =>
            {
                List<string> parts = Bulks(await EngineScript.ExecuteAsync(engine, context, new[] { "SCAN", "0", "TYPE", "hash", "COUNT", "10000" }, ct));
                Check.True(parts.Count > 1, "some hashes on the first page");
                foreach (string k in parts.GetRange(1, parts.Count - 1))
                {
                    long id = Int64.Parse(k.Substring(4), CultureInfo.InvariantCulture);
                    Check.Equal(0L, id % 10, "only the hash keys");
                }
            }));
            cases.Add(KeyspaceCase("RandomKey", "RANDOMKEY never returns an expired key and stays within budget", keyCount, async (engine, context, ct) =>
            {
                Stopwatch sw = Stopwatch.StartNew();
                for (int i = 0; i < 200; i++)
                {
                    string? key = Bulk(await EngineScript.ExecuteAsync(engine, context, new[] { "RANDOMKEY" }, ct));
                    Check.True(key != null && key.StartsWith("key:", StringComparison.Ordinal), "a live key: " + key);
                }
                Check.True(sw.Elapsed < TimeSpan.FromSeconds(10), "200 RANDOMKEY within 10 s: " + sw.Elapsed);
            }));
        }

        /// <summary>
        /// A key-space budget case over a fresh database holding <paramref name="keyCount"/> live keys (every tenth a
        /// hash) plus 10,000 expired ones, inserted directly as rows.
        /// </summary>
        private static TestCaseDescriptor KeyspaceCase(string name, string displayName, int keyCount, Func<IDataTypeEngine, DataTypeContext, CancellationToken, Task> body)
        {
            string caseId = "T-DEN-Keyspace-" + name;
            if (!PostgresTestFixture.IsAvailable())
            {
                return new TestCaseDescriptor(SuiteId, caseId, displayName, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            }
            return new TestCaseDescriptor(SuiteId, caseId, displayName, async ct =>
            {
                await DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
                {
                    ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct);
                    await DurableTestHelper.ExecAsync(stack.Db,
                        "INSERT INTO extents (id, container_id, object_key, state, size_bytes, sha256, storage_driver, storage_location, value_type) " +
                        "SELECT 'ks' || g, @p0, convert_to('key:' || g, 'UTF8'), 'Active', 0, '', 'Distributed', '', CASE WHEN g % 10 = 0 THEN 1 ELSE 0 END FROM generate_series(1, @p1) g; " +
                        "INSERT INTO extents (id, container_id, object_key, state, size_bytes, sha256, storage_driver, storage_location, expires_utc) " +
                        "SELECT 'kx' || g, @p0, convert_to('expired:' || g, 'UTF8'), 'Active', 0, '', 'Distributed', '', now() - interval '1 hour' FROM generate_series(1, 10000) g; ANALYZE extents;",
                        ct, c.Id, keyCount);
                    DataTypeContext context = new DataTypeContext(new DataTypeContainer(c.Id, c.Name, 0));
                    await body(stack.CreateEngine(), context, ct);
                }, ct);
            });
        }

        #endregion

        #region Private-Methods-Harness

        private static async Task RunAsync(NpgsqlConnection connection, string sql, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(sql, connection)) await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }

        private static TestCaseDescriptor TwoNode(string caseId, string displayName, Func<Nodes, CancellationToken, Task> body, bool ownDatabase = false)
        {
            if (!PostgresTestFixture.IsAvailable())
            {
                return new TestCaseDescriptor(SuiteId, caseId, displayName, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            }
            if (ownDatabase) return new TestCaseDescriptor(SuiteId, caseId, displayName, ct => DurableTestHelper.WithFreshDriverAsync(driver => OnNodesAsync(driver, body, ct), ct));
            return new TestCaseDescriptor(SuiteId, caseId, displayName, async ct => await OnNodesAsync(await PostgresTestFixture.GetSharedAsync(ct).ConfigureAwait(false), body, ct).ConfigureAwait(false));
        }

        private static async Task OnNodesAsync(IMetadataDatabaseDriver driver, Func<Nodes, CancellationToken, Task> body, CancellationToken ct)
        {
            string root = StorageTestHelper.NewRoot();
            try
            {
                using (ServiceStack node1 = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, "node1", ct).ConfigureAwait(false))
                using (ServiceStack node2 = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, "node2", ct).ConfigureAwait(false))
                {
                    ContainerResponse c = await DurableTestHelper.NewContainerAsync(node1, ct).ConfigureAwait(false);
                    Nodes nodes = new Nodes(node1, node2, c);
                    await body(nodes, ct).ConfigureAwait(false);
                }
            }
            finally
            {
                StorageTestHelper.Cleanup(root);
            }
        }

        private static async Task Parallel(int count, Func<int, Task> body)
        {
            List<Task> tasks = new List<Task>(count);
            for (int i = 0; i < count; i++)
            {
                int index = i;
                tasks.Add(Task.Run(() => body(index)));
            }
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }

        private static void Ok(string wire)
        {
            Check.False(wire.StartsWith("-", StringComparison.Ordinal), "unexpected error reply: " + wire.TrimEnd());
        }

        private static long Int(string wire)
        {
            Check.True(wire.StartsWith(":", StringComparison.Ordinal), "integer reply expected: " + wire.TrimEnd());
            return Int64.Parse(wire.Substring(1, wire.Length - 3), CultureInfo.InvariantCulture);
        }

        private static string? Bulk(string wire)
        {
            if (wire == "_\r\n") return null;
            Match m = _BulkPattern.Match(wire);
            Check.True(m.Success && m.Index == 0, "bulk reply expected: " + wire.TrimEnd());
            return m.Groups[1].Value;
        }

        private static string Simple(string wire)
        {
            Check.True(wire.StartsWith("+", StringComparison.Ordinal), "simple reply expected: " + wire.TrimEnd());
            return wire.Substring(1, wire.Length - 3);
        }

        private static List<string> Bulks(string wire)
        {
            List<string> values = new List<string>();
            foreach (Match m in _BulkPattern.Matches(wire)) values.Add(m.Groups[1].Value);
            return values;
        }

        private static List<string> Ids(string wire)
        {
            List<string> ids = new List<string>();
            foreach (Match m in _IdPattern.Matches(wire)) ids.Add(m.Groups[1].Value);
            return ids;
        }

        private static int Count(IEnumerable<string> replies, string expected)
        {
            int count = 0;
            foreach (string r in replies)
            {
                if (r == expected) count++;
            }
            return count;
        }

        private static int Distinct(IEnumerable<string> values)
        {
            return new HashSet<string>(values, StringComparer.Ordinal).Count;
        }

        private static string SortedJoin(List<string> values)
        {
            List<string> copy = new List<string>(values);
            copy.Sort(StringComparer.Ordinal);
            return String.Join(",", copy);
        }

        private static bool StrictlyIncreasing(List<string> ids)
        {
            for (int i = 1; i < ids.Count; i++)
            {
                if (Compare(ids[i - 1], ids[i]) >= 0) return false;
            }
            return true;
        }

        private static int Compare(string a, string b)
        {
            string[] pa = a.Split('-');
            string[] pb = b.Split('-');
            int c = UInt64.Parse(pa[0], CultureInfo.InvariantCulture).CompareTo(UInt64.Parse(pb[0], CultureInfo.InvariantCulture));
            if (c != 0) return c;
            return UInt64.Parse(pa[1], CultureInfo.InvariantCulture).CompareTo(UInt64.Parse(pb[1], CultureInfo.InvariantCulture));
        }

        #endregion

        #region Private-Classes

        /// <summary>
        /// Two nodes over one database: a stack and an engine each, and one container.
        /// </summary>
        private sealed class Nodes
        {
            internal ServiceStack Stack1 { get; }

            internal ServiceStack Stack2 { get; }

            internal ContainerResponse Container { get; }

            internal DataTypeContext Context { get; }

            private readonly IDataTypeEngine _Engine1;
            private readonly IDataTypeEngine _Engine2;

            internal Nodes(ServiceStack stack1, ServiceStack stack2, ContainerResponse container)
            {
                Stack1 = stack1;
                Stack2 = stack2;
                Container = container;
                Context = new DataTypeContext(new DataTypeContainer(container.Id, container.Name, 0));
                _Engine1 = stack1.CreateEngine();
                _Engine2 = stack2.CreateEngine();
            }

            /// <summary>
            /// The engine of node <c>i % 2</c>.
            /// </summary>
            internal IDataTypeEngine Engine(int i)
            {
                return i % 2 == 0 ? _Engine1 : _Engine2;
            }

            /// <summary>
            /// Run a command on node <c>i % 2</c> and return its RESP3 reply.
            /// </summary>
            internal Task<string> Run(int i, CancellationToken ct, params string[] args)
            {
                return EngineScript.ExecuteAsync(Engine(i), Context, args, ct);
            }
        }

        #endregion
    }
}
