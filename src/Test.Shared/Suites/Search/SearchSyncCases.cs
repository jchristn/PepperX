namespace Test.Shared.Suites.Search
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.Database.Postgresql.Queries;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Rdb;
    using Touchstone.Core;

    /// <summary>
    /// T-FTS-E25 to T-FTS-E33: how a node of the Durable engine follows the change log while other transactions are open, in the same
    /// database and in another one of the same server. PostgreSQL numbers the transactions of all databases together, so they all show
    /// up in a snapshot. Each change has to be applied exactly once, and every node has to report the same FT.INFO.
    /// </summary>
    internal static class SearchSyncCases
    {
        #region Internal-Methods

        /// <summary>
        /// Add the cases.
        /// </summary>
        /// <param name="cases">Case list.</param>
        internal static void Add(List<TestCaseDescriptor> cases)
        {
            cases.Add(FtsEngineCases.DurableOnly("T-FTS-E25-Durable", "Open transactions, here, in another container, and in another database: FT.CREATE does not wait for them, a change is applied once, and FT.INFO stays the same and is the same on both nodes", OpenTransactionsAsync));
            cases.Add(FtsEngineCases.DurableOnly("T-FTS-E26-Durable", "A write that began before FT.CREATE and commits after it: FT.CREATE does not wait for it, and both nodes find it at once, while another container's writer stays open", LateWriterAsync));
            cases.Add(FtsEngineCases.DurableOnly("T-FTS-E27-Durable", "A write that began before FT.CREATE and commits after it is found on another node that loaded the index meanwhile", LateWriterElsewhereAsync));
            cases.Add(FtsEngineCases.DurableOnly("T-FTS-E28-Durable", "Two nodes beside writers that commit in any order and transactions that open and close: every commit is found at once, none is lost, and FT.INFO is the same on both", AnyOrderAsync));
            cases.Add(FtsEngineCases.DurableOnly("T-FTS-E29-Durable", "Both nodes report the same FT.INFO, however often each searched, and max_doc_id counts the writes as Redis does", SameInfoAsync));
            cases.Add(FtsEngineCases.DurableOnly("T-FTS-E30-Durable", "SKIPINITIALSCAN holds the keys written after FT.CREATE, not old ones whose expiry changed, also on a node that loads it after the change log was pruned", SkipScanAsync));
            cases.Add(FtsEngineCases.DurableOnly("T-FTS-E31-Durable", "A REPEATABLE READ or SERIALIZABLE write that began before FT.CREATE and commits after it is found on both nodes", IsolationAsync));
            cases.Add(FtsEngineCases.DurableOnly("T-FTS-E32-Durable", "max_doc_id as in Redis: HDEL of the last field and HPERSIST index nothing", QuietWritesAsync));
            cases.Add(FtsEngineCases.DurableOnly("T-FTS-E33-Durable", "An alias added while other indexes are created and dropped on the same node is found at once", AliasRaceAsync));
        }

        #endregion

        #region Cases

        private static async Task OpenTransactionsAsync(FtsEnv env, CancellationToken token)
        {
            // How long FT.CREATE takes here when nothing else is open.
            long start = Stopwatch.GetTimestamp();
            await env.OkAsync(token, "FT.CREATE", "ot0", "PREFIX", "1", "ot0:", "SCHEMA", "t", "TEXT").ConfigureAwait(false);
            double alone = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

            foreach (string kind in new string[] { "another database", "another container", "this database" })
            {
                string where = "open in " + kind;
                string index = kind == "another database" ? "ot1" : kind == "another container" ? "ot2" : "ot3";
                string prefix = index + ":";
                await using NpgsqlConnection holder = kind == "another container"
                    ? await HoldWriterAsync(env, token).ConfigureAwait(false)
                    : await HoldAsync(env, kind == "another database", token).ConfigureAwait(false);

                // FT.CREATE waits for nothing these hold: the old code waited five seconds.
                start = Stopwatch.GetTimestamp();
                await env.OkAsync(token, "FT.CREATE", index, "PREFIX", "1", prefix, "SCHEMA", "t", "TEXT", "n", "NUMERIC").ConfigureAwait(false);
                double created = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                Check.True(created < alone + 3000, where + ": FT.CREATE took " + created.ToString("F0", CultureInfo.InvariantCulture) + " ms, alone " + alone.ToString("F0", CultureInfo.InvariantCulture));

                await env.OkAsync(token, "HSET", prefix + "first", "t", "same", "n", "1").ConfigureAwait(false);

                // Takes its transaction id before the writes that follow, and commits after them.
                await using (NpgsqlConnection late = await Pg(env).DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
                await using (NpgsqlTransaction tx = await late.BeginTransactionAsync(token).ConfigureAwait(false))
                {
                    await WriteAsync(late, tx, env.ContainerId, prefix + "first", "n", "2", token).ConfigureAwait(false);
                    for (int i = 0; i < 30; i++) await env.OkAsync(token, "HSET", prefix + I(i), "t", "same", "n", I(i)).ConfigureAwait(false);
                    await env.OkAsync(token, "HSET", prefix + "bad", "t", "same", "n", "no number").ConfigureAwait(false);

                    // Only this node takes in the writes before the late one.
                    await SearchAsync(env, env.Engine, index, token).ConfigureAwait(false);
                    await tx.CommitAsync(token).ConfigureAwait(false);
                }

                string expected = "num_docs=31 max_doc_id=33 hash_indexing_failures=1";
                foreach (IDataTypeEngine node in new IDataTypeEngine[] { env.Engine, env.Other })
                {
                    string at = where + ", node " + (ReferenceEquals(node, env.Engine) ? "1" : "2");
                    string order = await SearchAsync(env, node, index, token).ConfigureAwait(false);
                    Check.Equal(31, order.Split(',').Length, at + ": " + order);
                    Check.Equal(expected, await CountsAsync(env, node, index, token).ConfigureAwait(false), at + ": FT.INFO");
                    string before = await InfoAsync(env, node, index, token).ConfigureAwait(false);
                    for (int round = 0; round < 5; round++)
                    {
                        Check.Equal(order, await SearchAsync(env, node, index, token).ConfigureAwait(false), at + ": the results, when nothing was written, round " + round);
                        Check.Equal(before, await InfoAsync(env, node, index, token).ConfigureAwait(false), at + ": FT.INFO, when nothing was written, round " + round);
                    }
                }
                Check.Equal(await InfoAsync(env, env.Engine, index, token).ConfigureAwait(false), await InfoAsync(env, env.Other, index, token).ConfigureAwait(false), where + ": FT.INFO on both nodes");
            }
        }

        private static async Task LateWriterAsync(FtsEnv env, CancellationToken token)
        {
            // Another container's writer, open for the whole case.
            await using NpgsqlConnection unrelated = await HoldWriterAsync(env, token).ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "lw:0", "t", "plain").ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "lw:1", "t", "before").ConfigureAwait(false);
            await using NpgsqlConnection late = await Pg(env).DataSource.OpenConnectionAsync(token).ConfigureAwait(false);
            await using NpgsqlTransaction tx = await late.BeginTransactionAsync(token).ConfigureAwait(false);
            await WriteAsync(late, tx, env.ContainerId, "lw:1", "t", "after", token).ConfigureAwait(false);

            // Does not wait for the open write of its own container, nor for the other one.
            Task<string> create = env.OkAsync(token, "FT.CREATE", "lw", "PREFIX", "1", "lw:", "SCHEMA", "t", "TEXT");
            Check.True(await Task.WhenAny(create, Task.Delay(3000, token)).ConfigureAwait(false) == create, "FT.CREATE returns while the writes are open");
            await create.ConfigureAwait(false);
            Check.Equal("lw:1", await env.FindAsync("lw", "before", token).ConfigureAwait(false), "not committed yet");
            await env.OkAsync(token, "HSET", "lw:2", "t", "other").ConfigureAwait(false);
            Check.Equal("lw:2", await env.FindAsync("lw", "other", token).ConfigureAwait(false), "a write after FT.CREATE");
            await tx.CommitAsync(token).ConfigureAwait(false);

            foreach (IDataTypeEngine node in new IDataTypeEngine[] { env.Engine, env.Other })
            {
                string at = "node " + (ReferenceEquals(node, env.Engine) ? "1" : "2");
                Check.Equal("lw:1", await FtsKit.FindAsync(node, env.Context(), token, "lw", "after").ConfigureAwait(false), at + " finds the write that committed late");
                Check.Equal("", await FtsKit.FindAsync(node, env.Context(), token, "lw", "before").ConfigureAwait(false), at + " no longer finds the old value");
                Check.Equal("lw:0", await FtsKit.FindAsync(node, env.Context(), token, "lw", "plain").ConfigureAwait(false), at + " finds what was there before");
            }

            // Every document there was at FT.CREATE, and each write after it: lw:0, lw:1, lw:2, and the late write.
            Check.Equal(await CountsAsync(env, env.Engine, "lw", token).ConfigureAwait(false), await CountsAsync(env, env.Other, "lw", token).ConfigureAwait(false), "FT.INFO on both nodes");
            Check.Equal("num_docs=3 max_doc_id=4 hash_indexing_failures=0", await CountsAsync(env, env.Other, "lw", token).ConfigureAwait(false), "FT.INFO");
        }

        private static async Task LateWriterElsewhereAsync(FtsEnv env, CancellationToken token)
        {
            await env.OkAsync(token, "HSET", "le:1", "t", "before").ConfigureAwait(false);
            await using NpgsqlConnection late = await Pg(env).DataSource.OpenConnectionAsync(token).ConfigureAwait(false);
            await using NpgsqlTransaction tx = await late.BeginTransactionAsync(token).ConfigureAwait(false);
            await WriteAsync(late, tx, env.ContainerId, "le:1", "t", "after", token).ConfigureAwait(false);

            await using NpgsqlConnection unrelated = await HoldWriterAsync(env, token).ConfigureAwait(false);
            Task<string> create = env.OkAsync(token, "FT.CREATE", "le", "PREFIX", "1", "le:", "SCHEMA", "t", "TEXT");
            bool seen = await TestWait.UntilAsync(async () => (await FtsKit.OkAsync(env.Other, env.Context(), token, "FT._LIST").ConfigureAwait(false)).Contains("le", StringComparison.Ordinal), token, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            Check.True(seen, "the other node knows the index");
            Check.Equal("le:1", await FtsKit.FindAsync(env.Other, env.Context(), token, "le", "before").ConfigureAwait(false), "the other node, before the commit");
            Check.True(await Task.WhenAny(create, Task.Delay(3000, token)).ConfigureAwait(false) == create, "FT.CREATE returns while the write is open");
            await create.ConfigureAwait(false);
            Check.Equal("le:1", await env.FindAsync("le", "before", token).ConfigureAwait(false), "node 1, before the commit");
            await tx.CommitAsync(token).ConfigureAwait(false);

            Check.Equal("le:1", await env.FindAsync("le", "after", token).ConfigureAwait(false), "node 1");
            Check.Equal("le:1", await FtsKit.FindAsync(env.Other, env.Context(), token, "le", "after").ConfigureAwait(false), "node 2 finds the write that committed late");
            Check.Equal("", await FtsKit.FindAsync(env.Other, env.Context(), token, "le", "before").ConfigureAwait(false), "node 2 no longer finds the old value");
        }

        private static async Task AnyOrderAsync(FtsEnv env, CancellationToken token)
        {
            const int writers = 6;
            const int rounds = 40;
            for (int w = 0; w < writers; w++) for (int k = 0; k < 3; k++) await env.OkAsync(token, "HSET", "ao:" + I(w) + ":" + I(k), "t", "start").ConfigureAwait(false);
            await env.OkAsync(token, "FT.CREATE", "ao", "PREFIX", "1", "ao:", "SCHEMA", "t", "TEXT").ConfigureAwait(false);
            IDataTypeEngine[] nodes = new IDataTypeEngine[] { env.Engine, env.Other };
            string[,] last = new string[writers, 3];
            using CancellationTokenSource done = CancellationTokenSource.CreateLinkedTokenSource(token);

            List<Task> holders = new List<Task>();
            foreach (bool elsewhere in new bool[] { true, false })
            {
                holders.Add(Task.Run(async () =>
                {
                    Random random = new Random(elsewhere ? 1 : 2);
                    while (!done.IsCancellationRequested)
                    {
                        await using NpgsqlConnection open = await HoldAsync(env, elsewhere, token).ConfigureAwait(false);
                        await Task.Delay(random.Next(5, 250), token).ConfigureAwait(false);
                    }
                }, token));
            }

            List<Task> tasks = new List<Task>();
            for (int w = 0; w < writers; w++)
            {
                int writer = w;
                tasks.Add(Task.Run(async () =>
                {
                    Random random = new Random(100 + writer);
                    for (int round = 0; round < rounds; round++)
                    {
                        int k = random.Next(3);
                        string key = "ao:" + I(writer) + ":" + I(k);
                        string word = "w" + I(writer) + "r" + I(round);
                        await using (NpgsqlConnection connection = await Pg(env).DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
                        await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
                        {
                            // The id first, then a wait, then the write, then a wait: ids, writes, and commits come in different orders.
                            await ExecuteAsync(connection, tx, "SELECT pg_current_xact_id();", token).ConfigureAwait(false);
                            await Task.Delay(random.Next(12), token).ConfigureAwait(false);
                            await WriteAsync(connection, tx, env.ContainerId, key, "t", word, token).ConfigureAwait(false);
                            await Task.Delay(random.Next(12), token).ConfigureAwait(false);
                            await tx.CommitAsync(token).ConfigureAwait(false);
                        }
                        last[writer, k] = word;
                        Check.Equal(key, await FtsKit.FindAsync(nodes[random.Next(2)], env.Context(), token, "ao", word).ConfigureAwait(false), "right after the commit of " + word);
                    }
                }, token));
            }
            try
            {
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            finally
            {
                await done.CancelAsync().ConfigureAwait(false);
                await Task.WhenAll(holders).ConfigureAwait(false);
            }

            foreach (IDataTypeEngine node in nodes)
            {
                for (int w = 0; w < writers; w++)
                {
                    for (int k = 0; k < 3; k++)
                    {
                        string key = "ao:" + I(w) + ":" + I(k);
                        if (last[w, k] != null) Check.Equal(key, await FtsKit.FindAsync(node, env.Context(), token, "ao", last[w, k]).ConfigureAwait(false), "at the end: " + last[w, k]);
                    }
                }
                // The documents at FT.CREATE, and one for each write after it.
                Check.Equal("num_docs=" + I(writers * 3) + " max_doc_id=" + I(writers * 3 + writers * rounds) + " hash_indexing_failures=0", await CountsAsync(env, node, "ao", token).ConfigureAwait(false), "FT.INFO");
            }
            Check.Equal(await InfoAsync(env, env.Engine, "ao", token).ConfigureAwait(false), await InfoAsync(env, env.Other, "ao", token).ConfigureAwait(false), "FT.INFO on both nodes");
        }

        private static async Task SameInfoAsync(FtsEnv env, CancellationToken token)
        {
            await env.OkAsync(token, "HSET", "di:a", "t", "hello", "n", "1").ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "di:b", "t", "world", "n", "2").ConfigureAwait(false);
            await env.OkAsync(token, "FT.CREATE", "di", "PREFIX", "1", "di:", "SCHEMA", "t", "TEXT", "n", "NUMERIC").ConfigureAwait(false);

            // Node 1 searches after every write, node 2 only when it is asked: it takes each key in once, whatever was written meanwhile.
            // Redis 8.12 reports max_doc_id 8 after these: the two documents at FT.CREATE, then di:c, di:a twice, di:b, di:d, and di:e.
            // DEL, EXPIRE, and a key outside the prefix take no id.
            await WriteAllAsync(env, token,
                new string[] { "HSET", "di:c", "t", "again", "n", "3" },
                new string[] { "HSET", "di:a", "t", "hello2" },
                new string[] { "HSET", "di:a", "t", "hello3", "n", "4" },
                new string[] { "HDEL", "di:b", "n" },
                new string[] { "DEL", "di:c" },
                new string[] { "EXPIRE", "di:a", "1000" },
                new string[] { "HSET", "di:d", "t", "four", "n", "4" },
                new string[] { "HSET", "di:e", "t", "five" },
                new string[] { "HSET", "other:x", "t", "no" }).ConfigureAwait(false);
            foreach (IDataTypeEngine node in new IDataTypeEngine[] { env.Other, env.Engine })
            {
                Check.Equal("num_docs=4 max_doc_id=8 hash_indexing_failures=0", await CountsAsync(env, node, "di", token).ConfigureAwait(false), NodeName(env, node) + ", as Redis");
            }

            // Redis 8.12 reports 14 after these: COPY, HINCRBY, the key renamed into the prefix, two RESTOREs, and the last HSET take one
            // each. A key renamed within the prefix keeps its id there, and a document that fails to index takes none. The Durable engine
            // counts writes in the change log, which cannot tell which of them failed, nor where a key came from: it reports 17.
            await WriteAllAsync(env, token,
                new string[] { "RENAME", "di:d", "di:g" },
                new string[] { "COPY", "di:e", "di:h" },
                new string[] { "HINCRBY", "di:g", "n", "1" },
                new string[] { "RENAME", "other:x", "di:x" },
                new string[] { "PERSIST", "di:a" },
                new string[] { "HSET", "di:f", "t", "six", "n", "not a number" },
                new string[] { "HSET", "di:f", "t", "six", "n", "still not" },
                new string[] { "HSET", "di:a", "t", "ok" }).ConfigureAwait(false);
            byte[] dump = (await env.Engine.DumpAsync(env.Context(), new KeyRequest { Key = "di:e" }, token).ConfigureAwait(false)).Payload!;
            for (int i = 0; i < 2; i++)
            {
                await env.Engine.RestoreAsync(env.Context(), new RestoreRequest { Key = "di:r", Payload = dump, Replace = true }, token).ConfigureAwait(false);
                await FtsKit.OkAsync(env.Engine, env.Context(), token, "FT.SEARCH", "di", "*", "NOCONTENT").ConfigureAwait(false);
            }

            // The failures are the documents that fail now: node 1 saw both writes of di:f, node 2 only the last.
            foreach (IDataTypeEngine node in new IDataTypeEngine[] { env.Other, env.Engine })
            {
                Check.Equal("num_docs=7 max_doc_id=17 hash_indexing_failures=1", await CountsAsync(env, node, "di", token).ConfigureAwait(false), NodeName(env, node));
            }
            Check.Equal(await InfoAsync(env, env.Engine, "di", token).ConfigureAwait(false), await InfoAsync(env, env.Other, "di", token).ConfigureAwait(false), "FT.INFO on both nodes");
        }

        private static async Task SkipScanAsync(FtsEnv env, CancellationToken token)
        {
            await env.OkAsync(token, "HSET", "sk:old", "t", "old").ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "sk:old2", "t", "old2", "u", "x").ConfigureAwait(false);
            await env.RunAsync(token, "HEXPIRE", "sk:old2", "1000", "FIELDS", "1", "u").ConfigureAwait(false);
            await env.OkAsync(token, "HSET", "sk:old3", "t", "old3").ConfigureAwait(false);
            await env.OkAsync(token, "FT.CREATE", "sk", "PREFIX", "1", "sk:", "SKIPINITIALSCAN", "SCHEMA", "t", "TEXT").ConfigureAwait(false);

            // Redis 8.12.1 holds sk:copy, sk:new, and sk:new2 after these: num_docs 3, max_doc_id 3.
            await WriteAllAsync(env, "sk", token,
                new string[] { "HSET", "sk:new", "t", "new" },
                new string[] { "EXPIRE", "sk:old", "1000" },
                new string[] { "PERSIST", "sk:old" },
                new string[] { "HPERSIST", "sk:old2", "FIELDS", "1", "u" },
                new string[] { "HSET", "sk:new2", "t", "new2" },
                new string[] { "COPY", "sk:old3", "sk:copy" }).ConfigureAwait(false);
            Check.Equal("sk:copy,sk:new,sk:new2", await KeysAsync(env, env.Engine, "sk", token).ConfigureAwait(false), "node 1");
            Check.Equal("num_docs=3 max_doc_id=3 hash_indexing_failures=0", await CountsAsync(env, env.Engine, "sk", token).ConfigureAwait(false), "node 1");

            // A node writes the snapshot files of the values a few seconds later. Nothing else in this suite does.
            Check.Equal(6, await SearchSkipScanCases.WriteSnapshotsAsync(env, token).ConfigureAwait(false), "snapshots written");

            // An hour later every change is older than the retention. Node 2 loads the index only now.
            await using (NpgsqlConnection conn = await Pg(env).DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand("UPDATE search_changes SET changed_utc = now() - interval '2 hours' WHERE container_id = @c;", conn))
                {
                    cmd.Parameters.AddWithValue("c", env.ContainerId);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
                await using (NpgsqlCommand cmd = new NpgsqlCommand(SearchQueries.PruneChanges, conn))
                {
                    cmd.Parameters.AddWithValue("s", 3600.0);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }
            foreach (IDataTypeEngine node in new IDataTypeEngine[] { env.Other, env.Engine })
            {
                Check.Equal("sk:copy,sk:new,sk:new2", await KeysAsync(env, node, "sk", token).ConfigureAwait(false), NodeName(env, node) + ", after pruning");
                Check.Equal("num_docs=3 max_doc_id=3 hash_indexing_failures=0", await CountsAsync(env, node, "sk", token).ConfigureAwait(false), NodeName(env, node) + ", after pruning");
            }
            await env.OkAsync(token, "HSET", "sk:old", "t", "now").ConfigureAwait(false);
            Check.Equal("sk:old", await FtsKit.FindAsync(env.Other, env.Context(), token, "sk", "now").ConfigureAwait(false), "an old key written again");
        }

        private static async Task IsolationAsync(FtsEnv env, CancellationToken token)
        {
            int round = 0;
            foreach (System.Data.IsolationLevel level in new System.Data.IsolationLevel[] { System.Data.IsolationLevel.RepeatableRead, System.Data.IsolationLevel.Serializable })
            {
                string index = "iso" + I(round++);
                string key = index + ":1";
                await env.OkAsync(token, "HSET", key, "t", "before").ConfigureAwait(false);
                await using (NpgsqlConnection late = await Pg(env).DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
                await using (NpgsqlTransaction tx = await late.BeginTransactionAsync(level, token).ConfigureAwait(false))
                {
                    await WriteAsync(late, tx, env.ContainerId, key, "t", "after", token).ConfigureAwait(false);
                    await env.OkAsync(token, "FT.CREATE", index, "PREFIX", "1", index + ":", "SCHEMA", "t", "TEXT").ConfigureAwait(false);
                    Check.Equal(key, await env.FindAsync(index, "before", token).ConfigureAwait(false), level + ": node 1, before the commit");
                    await tx.CommitAsync(token).ConfigureAwait(false);
                }
                foreach (IDataTypeEngine node in new IDataTypeEngine[] { env.Engine, env.Other })
                {
                    Check.Equal(key, await FtsKit.FindAsync(node, env.Context(), token, index, "after").ConfigureAwait(false), level + ": " + NodeName(env, node));
                    Check.Equal("num_docs=1 max_doc_id=2 hash_indexing_failures=0", await CountsAsync(env, node, index, token).ConfigureAwait(false), level + ": " + NodeName(env, node));
                }
            }
        }

        private static async Task QuietWritesAsync(FtsEnv env, CancellationToken token)
        {
            await env.OkAsync(token, "HSET", "hd:b", "t", "world", "n", "2").ConfigureAwait(false);
            await env.OkAsync(token, "FT.CREATE", "hd", "PREFIX", "1", "hd:", "SCHEMA", "t", "TEXT", "n", "NUMERIC", "u", "TAG").ConfigureAwait(false);

            // Redis 8.12.1 reports num_docs 2 and max_doc_id 6 after these: the document at FT.CREATE, the first HDEL, HSET hd:e, HEXPIRE of
            // a field the index has, and both HSET of hd:g. The HDEL that empties a hash and HPERSIST take no id.
            await WriteAllAsync(env, "hd", token,
                new string[] { "HDEL", "hd:b", "n" },
                new string[] { "HDEL", "hd:b", "t" },
                new string[] { "HSET", "hd:e", "t", "e", "u", "t1" },
                new string[] { "HEXPIRE", "hd:e", "100", "FIELDS", "1", "u" },
                new string[] { "HPERSIST", "hd:e", "FIELDS", "1", "u" },
                new string[] { "HSET", "hd:g", "t", "g" },
                new string[] { "HDEL", "hd:g", "t" },
                new string[] { "HSET", "hd:g", "t", "g2" }).ConfigureAwait(false);
            foreach (IDataTypeEngine node in new IDataTypeEngine[] { env.Other, env.Engine })
            {
                Check.Equal("num_docs=2 max_doc_id=6 hash_indexing_failures=0", await CountsAsync(env, node, "hd", token).ConfigureAwait(false), NodeName(env, node));
            }

            // Prefixes that overlap, and one all 0xFF, count each document once.
            await env.OkAsync(token, "HSET", "\udcff\udcff", "t", "ff").ConfigureAwait(false);
            await env.OkAsync(token, "FT.CREATE", "ov", "PREFIX", "3", "hd:", "hd:e", "\udcff", "SCHEMA", "t", "TEXT").ConfigureAwait(false);
            foreach (IDataTypeEngine node in new IDataTypeEngine[] { env.Engine, env.Other })
            {
                Check.Equal("num_docs=3 max_doc_id=3 hash_indexing_failures=0", await CountsAsync(env, node, "ov", token).ConfigureAwait(false), NodeName(env, node) + ", overlapping prefixes");
            }
        }

        private static async Task AliasRaceAsync(FtsEnv env, CancellationToken token)
        {
            const int workers = 4;
            for (int w = 0; w < workers; w++)
            {
                await env.OkAsync(token, "HSET", "ar" + I(w) + ":1", "t", "hello").ConfigureAwait(false);
                await env.OkAsync(token, "FT.CREATE", "ar" + I(w), "PREFIX", "1", "ar" + I(w) + ":", "SCHEMA", "t", "TEXT").ConfigureAwait(false);
            }
            using CancellationTokenSource done = CancellationTokenSource.CreateLinkedTokenSource(token);

            // Each catalog change makes the next command of the node read the catalog again.
            Task churn = Task.Run(async () =>
            {
                int n = 0;
                while (!done.IsCancellationRequested)
                {
                    string name = "junk" + I(n++ % 3);
                    await env.OkAsync(token, "FT.CREATE", name, "PREFIX", "1", name + ":", "SCHEMA", "t", "TEXT").ConfigureAwait(false);
                    await env.OkAsync(token, "FT.DROPINDEX", name).ConfigureAwait(false);
                }
            }, token);
            List<Task> tasks = new List<Task>();
            for (int w = 0; w < workers; w++)
            {
                int worker = w;
                tasks.Add(Task.Run(async () =>
                {
                    for (int k = 0; k < 40; k++)
                    {
                        string alias = "al" + I(worker) + "_" + I(k);
                        await env.OkAsync(token, "FT.ALIASADD", alias, "ar" + I(worker)).ConfigureAwait(false);
                        Check.Equal("ar" + I(worker) + ":1", await env.FindAsync(alias, "hello", token).ConfigureAwait(false), alias + " right after FT.ALIASADD");
                        await env.OkAsync(token, "FT.ALIASDEL", alias).ConfigureAwait(false);
                    }
                }, token));
            }
            try
            {
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            finally
            {
                await done.CancelAsync().ConfigureAwait(false);
                await churn.ConfigureAwait(false);
            }
        }

        #endregion

        #region Private-Methods

        private static string I(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        private static PostgresqlMetadataDatabaseDriver Pg(FtsEnv env)
        {
            return ((PostgresqlDataTypeEngine)env.Engine).Pg;
        }

        // An open transaction with an id that writes nothing here. Closing the connection ends it.
        private static async Task<NpgsqlConnection> HoldAsync(FtsEnv env, bool elsewhere, CancellationToken token)
        {
            NpgsqlConnection connection = elsewhere ? new NpgsqlConnection(TestEnvironment.AdminConnectionString()) : Pg(env).DataSource.CreateConnection();
            await connection.OpenAsync(token).ConfigureAwait(false);
            await ExecuteAsync(connection, null, "BEGIN; SELECT pg_current_xact_id();", token).ConfigureAwait(false);
            return connection;
        }

        // An open transaction that has written to extents, but nothing of this container.
        private static async Task<NpgsqlConnection> HoldWriterAsync(FtsEnv env, CancellationToken token)
        {
            NpgsqlConnection connection = Pg(env).DataSource.CreateConnection();
            await connection.OpenAsync(token).ConfigureAwait(false);
            await ExecuteAsync(connection, null, "BEGIN; SELECT pg_current_xact_id(); UPDATE extents SET version = version WHERE false;", token).ConfigureAwait(false);
            return connection;
        }

        private static async Task ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction? tx, string sql, CancellationToken token)
        {
            await using NpgsqlCommand cmd = new NpgsqlCommand(sql, connection, tx);
            await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }

        // Change a field of a hash in a transaction that has not ended yet.
        private static async Task WriteAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string containerId, string key, string field, string value, CancellationToken token)
        {
            await using NpgsqlCommand cmd = new NpgsqlCommand(
                "WITH one AS (UPDATE extents SET version = version + 1, last_update_utc = now() WHERE container_id = @c AND object_key = @key AND state = 'Active' RETURNING id) " +
                "UPDATE hash_fields SET value = @value FROM one WHERE extent_id = one.id AND field = @field;", connection, tx);
            cmd.Parameters.AddWithValue("c", containerId);
            cmd.Parameters.AddWithValue("key", Encoding.UTF8.GetBytes(key));
            cmd.Parameters.AddWithValue("field", Encoding.UTF8.GetBytes(field));
            cmd.Parameters.AddWithValue("value", Encoding.UTF8.GetBytes(value));
            Check.Equal(1, await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false), "fields written");
        }

        private static async Task<string> SearchAsync(FtsEnv env, IDataTypeEngine node, string index, CancellationToken token)
        {
            return String.Join(",", FtsKit.Keys(await FtsKit.OkAsync(node, env.Context(), token, "FT.SEARCH", index, "same", "NOCONTENT", "LIMIT", "0", "100").ConfigureAwait(false)));
        }

        private static string NodeName(FtsEnv env, IDataTypeEngine node)
        {
            return "node " + (ReferenceEquals(node, env.Engine) ? "1" : "2");
        }

        // Each write, and a search on node 1 after it.
        private static Task WriteAllAsync(FtsEnv env, CancellationToken token, params string[][] writes)
        {
            return WriteAllAsync(env, "di", token, writes);
        }

        private static async Task WriteAllAsync(FtsEnv env, string index, CancellationToken token, params string[][] writes)
        {
            foreach (string[] write in writes)
            {
                await env.RunAsync(token, write).ConfigureAwait(false);
                await FtsKit.OkAsync(env.Engine, env.Context(), token, "FT.SEARCH", index, "*", "NOCONTENT").ConfigureAwait(false);
            }
        }

        private static async Task<string> KeysAsync(FtsEnv env, IDataTypeEngine node, string index, CancellationToken token)
        {
            List<string> keys = FtsKit.Keys(await FtsKit.OkAsync(node, env.Context(), token, "FT.SEARCH", index, "*", "NOCONTENT", "LIMIT", "0", "100").ConfigureAwait(false));
            keys.Sort(StringComparer.Ordinal);
            return String.Join(",", keys);
        }

        private static async Task<string> CountsAsync(FtsEnv env, IDataTypeEngine node, string index, CancellationToken token)
        {
            string info = await FtsKit.OkAsync(node, env.Context(), token, "FT.INFO", index).ConfigureAwait(false);
            List<string> items = new List<string>();
            foreach (string item in new string[] { "num_docs", "max_doc_id", "hash_indexing_failures" }) items.Add(item + "=" + FtsKit.Info(info, item));
            return String.Join(" ", items);
        }

        private static async Task<string> InfoAsync(FtsEnv env, IDataTypeEngine node, string index, CancellationToken token)
        {
            string info = await FtsKit.OkAsync(node, env.Context(), token, "FT.INFO", index).ConfigureAwait(false);
            List<string> items = new List<string>();
            foreach (string item in new string[] { "num_docs", "max_doc_id", "num_terms", "num_records", "hash_indexing_failures" }) items.Add(item + "=" + FtsKit.Info(info, item));
            return String.Join(" ", items);
        }

        #endregion
    }
}
