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
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using Touchstone.Core;

    /// <summary>
    /// T-FTS-E25 to T-FTS-E28: how a node of the Durable engine follows the change log while other transactions are open, in the same
    /// database and in another one of the same server. PostgreSQL numbers the transactions of all databases together, so they all show
    /// up in a snapshot. Each change has to be applied exactly once.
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
            cases.Add(FtsEngineCases.DurableOnly("T-FTS-E25-Durable", "Open transactions, here and in another database: FT.CREATE does not wait, a change is applied once, and FT.INFO and the order of the results stay the same", OpenTransactionsAsync));
            cases.Add(FtsEngineCases.DurableOnly("T-FTS-E26-Durable", "A write that began before FT.CREATE and commits after it is found on the node that created the index, however long it takes", LateWriterAsync));
            cases.Add(FtsEngineCases.DurableOnly("T-FTS-E27-Durable", "A write that began before FT.CREATE and commits after it is found on another node that loaded the index meanwhile", LateWriterElsewhereAsync));
            cases.Add(FtsEngineCases.DurableOnly("T-FTS-E28-Durable", "Two nodes beside writers that commit in any order and transactions that open and close: every commit is found at once, none is lost", AnyOrderAsync));
        }

        #endregion

        #region Cases

        private static async Task OpenTransactionsAsync(FtsEnv env, CancellationToken token)
        {
            foreach (bool elsewhere in new bool[] { true, false })
            {
                string where = elsewhere ? "open in another database" : "open in this database";
                string index = elsewhere ? "ot1" : "ot2";
                string prefix = index + ":";
                await using NpgsqlConnection holder = await HoldAsync(env, elsewhere, token).ConfigureAwait(false);

                long start = Stopwatch.GetTimestamp();
                await env.OkAsync(token, "FT.CREATE", index, "PREFIX", "1", prefix, "SCHEMA", "t", "TEXT", "n", "NUMERIC").ConfigureAwait(false);
                double created = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                Check.True(created < 2500, where + ": FT.CREATE took " + created.ToString("F0", CultureInfo.InvariantCulture) + " ms");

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

                string other = await SearchAsync(env, env.Other, index, token).ConfigureAwait(false);
                Check.Equal(other, await SearchAsync(env, env.Engine, index, token).ConfigureAwait(false), where + ": the order of equal scores is the same on both nodes");
                foreach (IDataTypeEngine node in new IDataTypeEngine[] { env.Engine, env.Other })
                {
                    string at = where + ", node " + (ReferenceEquals(node, env.Engine) ? "1" : "2");
                    string order = await SearchAsync(env, node, index, token).ConfigureAwait(false);
                    Check.Equal(31, order.Split(',').Length, at + ": " + order);
                    string before = await InfoAsync(env, node, index, token).ConfigureAwait(false);
                    for (int round = 0; round < 5; round++)
                    {
                        Check.Equal(order, await SearchAsync(env, node, index, token).ConfigureAwait(false), at + ": the order of equal scores, when nothing was written, round " + round);
                        Check.Equal(before, await InfoAsync(env, node, index, token).ConfigureAwait(false), at + ": FT.INFO, when nothing was written, round " + round);
                    }
                }
            }
        }

        private static async Task LateWriterAsync(FtsEnv env, CancellationToken token)
        {
            ((PostgresqlDataTypeEngine)env.Engine).SearchOps.CreateSettleMs = 200;
            await env.OkAsync(token, "HSET", "lw:1", "t", "before").ConfigureAwait(false);
            await using NpgsqlConnection late = await Pg(env).DataSource.OpenConnectionAsync(token).ConfigureAwait(false);
            await using NpgsqlTransaction tx = await late.BeginTransactionAsync(token).ConfigureAwait(false);
            await WriteAsync(late, tx, env.ContainerId, "lw:1", "t", "after", token).ConfigureAwait(false);

            await env.OkAsync(token, "FT.CREATE", "lw", "PREFIX", "1", "lw:", "SCHEMA", "t", "TEXT").ConfigureAwait(false);
            Check.Equal("lw:1", await env.FindAsync("lw", "before", token).ConfigureAwait(false), "not committed yet");
            await env.OkAsync(token, "HSET", "lw:2", "t", "other").ConfigureAwait(false);
            Check.Equal("lw:2", await env.FindAsync("lw", "other", token).ConfigureAwait(false), "a write after FT.CREATE");
            await tx.CommitAsync(token).ConfigureAwait(false);

            foreach (IDataTypeEngine node in new IDataTypeEngine[] { env.Engine, env.Other })
            {
                string at = "node " + (ReferenceEquals(node, env.Engine) ? "1" : "2");
                Check.Equal("lw:1", await FtsKit.FindAsync(node, env.Context(), token, "lw", "after").ConfigureAwait(false), at + " finds the write that committed late");
                Check.Equal("", await FtsKit.FindAsync(node, env.Context(), token, "lw", "before").ConfigureAwait(false), at + " no longer finds the old value");
            }
        }

        private static async Task LateWriterElsewhereAsync(FtsEnv env, CancellationToken token)
        {
            await env.OkAsync(token, "HSET", "le:1", "t", "before").ConfigureAwait(false);
            await using NpgsqlConnection late = await Pg(env).DataSource.OpenConnectionAsync(token).ConfigureAwait(false);
            await using NpgsqlTransaction tx = await late.BeginTransactionAsync(token).ConfigureAwait(false);
            await WriteAsync(late, tx, env.ContainerId, "le:1", "t", "after", token).ConfigureAwait(false);

            // Waits for the transaction. The other node sees the index at once.
            Task<string> create = env.OkAsync(token, "FT.CREATE", "le", "PREFIX", "1", "le:", "SCHEMA", "t", "TEXT");
            bool seen = await TestWait.UntilAsync(async () => (await FtsKit.OkAsync(env.Other, env.Context(), token, "FT._LIST").ConfigureAwait(false)).Contains("le", StringComparison.Ordinal), token, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            Check.True(seen, "the other node knows the index");
            Check.Equal("le:1", await FtsKit.FindAsync(env.Other, env.Context(), token, "le", "before").ConfigureAwait(false), "the other node, before the commit");
            await tx.CommitAsync(token).ConfigureAwait(false);
            await create.ConfigureAwait(false);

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
                string info = await FtsKit.OkAsync(node, env.Context(), token, "FT.INFO", "ao").ConfigureAwait(false);
                Check.Equal(I(writers * 3), FtsKit.Info(info, "num_docs"), "num_docs");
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

        private static async Task ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction? tx, string sql, CancellationToken token)
        {
            await using NpgsqlCommand cmd = new NpgsqlCommand(sql, connection, tx);
            await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }

        // Change a field of a hash as a script does that has not ended yet.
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
