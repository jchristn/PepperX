namespace Test.Shared.Suites.Search
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Data;
    using System.Diagnostics;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Responses;
    using Touchstone.Core;

    /// <summary>
    /// T-FTS-E37 to T-FTS-E40: the marks that say which keys an index created with SKIPINITIALSCAN holds. They are catalog versions:
    /// migration 16 converts the transaction ids of before, and a move to another cluster changes nothing.
    /// </summary>
    internal static class SearchMarkCases
    {
        #region Internal-Methods

        /// <summary>
        /// Add the cases.
        /// </summary>
        /// <param name="cases">Case list.</param>
        internal static void Add(List<TestCaseDescriptor> cases)
        {
            cases.Add(Own("T-FTS-E37-Durable", "Migration 16 gives every SKIPINITIALSCAN index the keys it had, from both forms of migration 15 and after a move to another cluster, and repairs the first form", ConvertAsync));
            cases.Add(Own("T-FTS-E38-Durable", "Change-log rows of another cluster are renumbered once when two nodes start together beside a writer, and no index loses or gains a key", ForeignAsync));
            cases.Add(FtsEngineCases.DurableOnly("T-FTS-E39-Durable", "The mark of a write that is open while FT.CREATE runs: not below the index when it commits later, at every isolation level", OpenWriterAsync));
            cases.Add(FtsEngineCases.DurableOnly("T-FTS-E40-Durable", "Every write that begins after FT.CREATE answered is in a SKIPINITIALSCAN index, beside writers at every isolation level", RaceAsync));
        }

        #endregion

        #region Cases

        private static async Task ConvertAsync(string database, CancellationToken token)
        {
            await using NpgsqlConnection conn = await OpenAsync(database, token).ConfigureAwait(false);
            foreach (bool first in new bool[] { true, false })
            {
                string form = first ? "first form of 15" : "15";
                await ExecuteAsync(conn, "DROP SCHEMA public CASCADE; CREATE SCHEMA public;", token).ConfigureAwait(false);
                foreach (SchemaMigration migration in PostgresqlMigrations.All())
                {
                    if (migration.Version > 15) continue;
                    foreach (string statement in migration.Statements) await ExecuteAsync(conn, first && migration.Version == 15 ? FirstForm(statement) : statement, token).ConfigureAwait(false);
                }

                // Ids as two clusters gave them: the second starts low again.
                Random random = new Random(16);
                for (int c = 0; c < 6; c++)
                {
                    string container = "c" + I(c);
                    await ExecuteAsync(conn, "INSERT INTO containers (id, name) VALUES ('" + container + "', '" + container + "');", token).ConfigureAwait(false);
                    int indexes = 0;
                    for (int cluster = 0; cluster < (c % 2 == 0 ? 1 : 2); cluster++)
                    {
                        long next = cluster == 0 ? 1000000 : 800;
                        List<long> open = new List<long>();
                        for (int step = 0; step < 60; step++)
                        {
                            int what = random.Next(6);
                            if (what == 0 && indexes < 12)
                            {
                                open.Sort();
                                string snapshot = I(open.Count > 0 ? open[0] : next) + ":" + I(next) + ":" + String.Join(",", open.ConvertAll(I));
                                await ExecuteAsync(conn, "INSERT INTO search_indexes (id, container_id, name, definition, state, created_snapshot, skip_scan, created_utc) VALUES ('" + container + "i" + I(indexes) + "', '" + container + "', 'i" + I(indexes) + "', '{}', 'Ready', '" + snapshot + "', true, now() + interval '" + I(cluster * 100 + step) + " seconds');", token).ConfigureAwait(false);
                                indexes++;
                            }
                            else if (what < 3) open.Add(next++);
                            else
                            {
                                long xid = next++;
                                if (open.Count > 0 && random.Next(2) == 0)
                                {
                                    int at = random.Next(open.Count);
                                    xid = open[at];
                                    open.RemoveAt(at);
                                }
                                await ExecuteAsync(conn, "INSERT INTO search_changes (container_id, object_key, xid, writes, value_type, indexed_xid) VALUES ('" + container + "', convert_to('k" + I(cluster) + "-" + I(step) + "', 'UTF8'), '" + I(xid) + "', 1, 1, " + (random.Next(5) == 0 ? "NULL" : "'" + I(xid) + "'") + ");", token).ConfigureAwait(false);
                            }
                        }
                    }
                    await ExecuteAsync(conn, "INSERT INTO search_indexes (id, container_id, name, definition, state) VALUES ('" + container + "old', '" + container + "', 'old', '{}', 'Ready');", token).ConfigureAwait(false);
                    await ExecuteAsync(conn, "INSERT INTO search_catalog (container_id, version) VALUES ('" + container + "', " + I(indexes + random.Next(4)) + ");", token).ConfigureAwait(false);
                }

                const string pairs = "SELECT string_agg(i.id || '=' || encode(g.object_key, 'escape'), ' ' ORDER BY i.id, g.object_key) FROM search_indexes i JOIN search_changes g ON g.container_id = i.container_id WHERE ";
                string before = await TextAsync(conn, pairs + "g.indexed_xid IS NOT NULL AND NOT pg_visible_in_snapshot(g.indexed_xid, i.created_snapshot::pg_snapshot);", token).ConfigureAwait(false);

                // A hash, and its snapshot file: the first form clears the mark.
                await ExecuteAsync(conn, RowSql("h1", "Active"), token).ConfigureAwait(false);
                await ExecuteAsync(conn, RowSql("s1", "Noncurrent"), token).ConfigureAwait(false);
                Check.Equal(first ? "cleared" : "marked", await TextAsync(conn, "SELECT CASE WHEN indexed_xid IS NULL THEN 'cleared' ELSE 'marked' END FROM search_changes WHERE object_key = convert_to('live', 'UTF8');", token).ConfigureAwait(false), form + ": the mark before migration 16");
                await ExecuteAsync(conn, "DELETE FROM search_changes WHERE object_key = convert_to('live', 'UTF8');", token).ConfigureAwait(false);

                await using (NpgsqlTransaction tx = await conn.BeginTransactionAsync(token).ConfigureAwait(false))
                {
                    foreach (SchemaMigration migration in PostgresqlMigrations.All())
                    {
                        if (migration.Version != 16) continue;
                        foreach (string statement in migration.Statements) await ExecuteAsync(conn, statement, token).ConfigureAwait(false);
                    }
                    await tx.CommitAsync(token).ConfigureAwait(false);
                }
                Check.True(before.Split(' ').Length > 100, form + ": enough keys in the indexes: " + before.Split(' ').Length);
                Check.Equal(before, await TextAsync(conn, pairs + "g.indexed_version >= i.created_version;", token).ConfigureAwait(false), form + ": the keys of each index");
                Check.Equal("0", await TextAsync(conn, "SELECT count(*)::text FROM search_indexes i JOIN search_catalog c ON c.container_id = i.container_id WHERE i.created_version > c.version;", token).ConfigureAwait(false), form + ": no index is newer than its catalog");

                await ExecuteAsync(conn, "UPDATE extents SET version = version + 1 WHERE id = 'h1';", token).ConfigureAwait(false);
                await ExecuteAsync(conn, RowSql("s2", "Noncurrent"), token).ConfigureAwait(false);
                Check.Equal("0", await TextAsync(conn, "SELECT count(*)::text FROM search_indexes i WHERE i.container_id = 'c0' AND NOT EXISTS (SELECT 1 FROM search_changes g WHERE g.container_id = 'c0' AND g.object_key = convert_to('live', 'UTF8') AND g.indexed_version >= i.created_version) AND i.created_version IS NOT NULL;", token).ConfigureAwait(false), form + ": a write after the migration is in every index, also once its snapshot file is written");
            }
        }

        private static async Task ForeignAsync(string database, CancellationToken token)
        {
            string root = StorageTestHelper.NewRoot();
            try
            {
                await using IMetadataDatabaseDriver driver = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(database), null, token).ConfigureAwait(false);
                using ServiceStack node = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, "fm1", token).ConfigureAwait(false);
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(node, token).ConfigureAwait(false);
                using PostgresqlDataTypeEngine running = node.CreateEngine();
                FtsEnv env = new FtsEnv(running, running, true) { ContainerId = c.Id, ContainerName = c.Name, Node = node };
                await env.OkAsync(token, "HSET", "k:old", "t", "a", "n", "0").ConfigureAwait(false);
                await env.OkAsync(token, "HSET", "k:busy", "t", "a", "n", "0").ConfigureAwait(false);
                await env.OkAsync(token, "FT.CREATE", "full", "PREFIX", "1", "k:", "SCHEMA", "t", "TEXT").ConfigureAwait(false);
                await env.OkAsync(token, "FT.CREATE", "skip", "PREFIX", "1", "k:", "SKIPINITIALSCAN", "SCHEMA", "t", "TEXT").ConfigureAwait(false);
                await env.OkAsync(token, "HSET", "k:new", "t", "a").ConfigureAwait(false);
                Check.Equal("k:new", await env.FindAsync("skip", "*", token).ConfigureAwait(false), "before the move");

                await using NpgsqlConnection conn = await OpenAsync(database, token).ConfigureAwait(false);
                await ExecuteAsync(conn, "UPDATE search_changes SET xid = (xid::text::numeric + 1000000000000)::text::xid8;", token).ConfigureAwait(false);

                // A writer that does not stop while the nodes start.
                int writes = 0;
                using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(token);
                Task writer = Task.Run(async () =>
                {
                    while (!stop.IsCancellationRequested)
                    {
                        await env.OkAsync(token, "HSET", "k:busy", "t", "a", "n", I(++writes)).ConfigureAwait(false);
                    }
                }, token);
                IMetadataDatabaseDriver[] started;
                try
                {
                    started = await Task.WhenAll(
                        MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(database), null, token),
                        MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(database), null, token)).ConfigureAwait(false);
                }
                finally
                {
                    await stop.CancelAsync().ConfigureAwait(false);
                    await writer.ConfigureAwait(false);
                }
                Check.True(writes > 0, "the writer wrote");
                Check.Equal("0", await TextAsync(conn, "SELECT count(*)::text FROM search_changes WHERE xid >= pg_snapshot_xmax(pg_current_snapshot());", token).ConfigureAwait(false), "rows of another cluster that are left");

                List<string> infos = new List<string>();
                using (ServiceStack two = await ServiceStack.CreateAsync(started[0], root, DeleteCoordinationModeEnum.Cluster, "fm2", token).ConfigureAwait(false))
                using (ServiceStack three = await ServiceStack.CreateAsync(started[1], root, DeleteCoordinationModeEnum.Cluster, "fm3", token).ConfigureAwait(false))
                using (PostgresqlDataTypeEngine second = two.CreateEngine())
                using (PostgresqlDataTypeEngine third = three.CreateEngine())
                {
                    await env.OkAsync(token, "HSET", "k:after", "t", "a").ConfigureAwait(false);
                    foreach (IDataTypeEngine each in new IDataTypeEngine[] { running, second, third })
                    {
                        Check.Equal("k:after,k:busy,k:new,k:old", await FtsKit.FindAsync(each, env.Context(), token, "full", "*").ConfigureAwait(false), "the index of every key");
                        Check.Equal("k:after,k:busy,k:new", await FtsKit.FindAsync(each, env.Context(), token, "skip", "*").ConfigureAwait(false), "the index created with SKIPINITIALSCAN");
                        string info = await FtsKit.OkAsync(each, env.Context(), token, "FT.INFO", "full").ConfigureAwait(false);
                        int at = info.IndexOf("max_doc_id", StringComparison.Ordinal);
                        infos.Add(info.Substring(at, 25).Replace("\r\n", " "));
                    }
                }
                Check.Equal(infos[0], infos[1], "max_doc_id on nodes 1 and 2");
                Check.Equal(infos[0], infos[2], "max_doc_id on nodes 1 and 3");
                foreach (IMetadataDatabaseDriver each in started) await each.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                StorageTestHelper.Cleanup(root);
            }
        }

        private static async Task OpenWriterAsync(FtsEnv env, CancellationToken token)
        {
            int round = 0;
            foreach (bool other in new bool[] { false, true })
            foreach (IsolationLevel level in new IsolationLevel[] { IsolationLevel.ReadCommitted, IsolationLevel.RepeatableRead, IsolationLevel.Serializable })
            foreach (string phase in new string[] { "written", "logging", "begun" })
            {
                string index = "ow" + I(round++);
                string key = index + ":1";
                string where = level + ", " + phase + (other ? ", beside another index" : String.Empty);
                await env.DropAllAsync(token).ConfigureAwait(false);
                if (other) await env.OkAsync(token, "FT.CREATE", "beside", "PREFIX", "1", "ow", "SCHEMA", "t", "TEXT").ConfigureAwait(false);
                await env.OkAsync(token, "HSET", key, "t", "a").ConfigureAwait(false);

                await using NpgsqlConnection late = await ((PostgresqlDataTypeEngine)env.Engine).Pg.DataSource.OpenConnectionAsync(token).ConfigureAwait(false);
                await using NpgsqlTransaction tx = await late.BeginTransactionAsync(level, token).ConfigureAwait(false);
                if (phase == "begun") await ExecuteAsync(late, "SELECT pg_current_xact_id();", token).ConfigureAwait(false);
                else await WriteAsync(late, env.ContainerId, key, token).ConfigureAwait(false);

                // As at a commit that is under way: the triggers have run.
                if (phase == "logging") await ExecuteAsync(late, "SET CONSTRAINTS ALL IMMEDIATE;", token).ConfigureAwait(false);
                Task<string> create = env.OkAsync(token, "FT.CREATE", index, "PREFIX", "1", index + ":", "SKIPINITIALSCAN", "SCHEMA", "t", "TEXT");
                bool waits = phase == "logging" && level == IsolationLevel.ReadCommitted;
                bool answered = await Task.WhenAny(create, Task.Delay(waits ? 500 : 5000, token)).ConfigureAwait(false) == create;
                Check.Equal(!waits, answered, where + ": FT.CREATE answers while the write is open");
                if (phase == "begun") await WriteAsync(late, env.ContainerId, key, token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                await create.ConfigureAwait(false);

                // Not held: the write was first (it made FT.CREATE wait), or its snapshot is older than FT.CREATE.
                string expected = waits || level != IsolationLevel.ReadCommitted ? String.Empty : key;
                foreach (IDataTypeEngine node in new IDataTypeEngine[] { env.Engine, env.Other })
                {
                    Check.Equal(expected, await FtsKit.FindAsync(node, env.Context(), token, index, "*").ConfigureAwait(false), where + (ReferenceEquals(node, env.Engine) ? ": node 1" : ": node 2"));
                }

                // The next write is held in any case.
                await env.OkAsync(token, "HSET", key, "t", "b").ConfigureAwait(false);
                foreach (IDataTypeEngine node in new IDataTypeEngine[] { env.Engine, env.Other })
                {
                    Check.Equal(key, await FtsKit.FindAsync(node, env.Context(), token, index, "*").ConfigureAwait(false), where + ": a write after FT.CREATE");
                }
            }
        }

        private static async Task RaceAsync(FtsEnv env, CancellationToken token)
        {
            const int keys = 12;
            const int writers = 8;
            const int indexes = 25;
            for (int i = 0; i < writers * keys; i++) await env.OkAsync(token, "HSET", "ra:" + I(i), "t", "a").ConfigureAwait(false);
            ConcurrentQueue<KeyValuePair<string, long[]>> writes = new ConcurrentQueue<KeyValuePair<string, long[]>>();
            using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            List<Task> running = new List<Task>();
            for (int w = 0; w < writers; w++)
            {
                int writer = w;
                running.Add(Task.Run(async () =>
                {
                    Random random = new Random(writer);
                    IsolationLevel[] levels = new IsolationLevel[] { IsolationLevel.ReadCommitted, IsolationLevel.RepeatableRead, IsolationLevel.Serializable };
                    while (!stop.IsCancellationRequested)
                    {
                        string key = "ra:" + I(writer * keys + random.Next(keys));
                        long began = Stopwatch.GetTimestamp();
                        if (writer < 4)
                        {
                            await env.OkAsync(token, "HSET", key, "t", "b").ConfigureAwait(false);
                        }
                        else
                        {
                            await using NpgsqlConnection conn = await ((PostgresqlDataTypeEngine)env.Engine).Pg.DataSource.OpenConnectionAsync(token).ConfigureAwait(false);
                            await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(levels[random.Next(3)], token).ConfigureAwait(false);
                            await WriteAsync(conn, env.ContainerId, key, token).ConfigureAwait(false);
                            await Task.Delay(random.Next(4), token).ConfigureAwait(false);
                            try
                            {
                                await tx.CommitAsync(token).ConfigureAwait(false);
                            }
                            catch (PostgresException ex) when (ex.SqlState == "40001")
                            {
                                continue;
                            }
                        }
                        writes.Enqueue(new KeyValuePair<string, long[]>(key, new long[] { began, Stopwatch.GetTimestamp() }));
                        await Task.Delay(random.Next(20), token).ConfigureAwait(false);
                    }
                }, token));
            }

            long[] asked = new long[indexes];
            long[] answered = new long[indexes];
            for (int i = 0; i < indexes; i++)
            {
                asked[i] = Stopwatch.GetTimestamp();
                await env.OkAsync(token, "FT.CREATE", "ra" + I(i), "PREFIX", "1", "ra:", "SKIPINITIALSCAN", "SCHEMA", "t", "TEXT").ConfigureAwait(false);
                answered[i] = Stopwatch.GetTimestamp();
                await Task.Delay(20, token).ConfigureAwait(false);
            }
            await Task.Delay(200, token).ConfigureAwait(false);
            await stop.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(running).ConfigureAwait(false);

            List<string> wrong = new List<string>();
            for (int i = 0; i < indexes; i++)
            {
                HashSet<string> must = new HashSet<string>(StringComparer.Ordinal);
                HashSet<string> may = new HashSet<string>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, long[]> write in writes)
                {
                    if (write.Value[0] > answered[i]) must.Add(write.Key);
                    if (write.Value[1] > asked[i]) may.Add(write.Key);
                }
                string? one = null;
                foreach (IDataTypeEngine node in new IDataTypeEngine[] { env.Engine, env.Other })
                {
                    string found = await FtsKit.FindAsync(node, env.Context(), token, "ra" + I(i), "*").ConfigureAwait(false);
                    HashSet<string> held = new HashSet<string>(found.Split(',', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
                    foreach (string key in must) if (!held.Contains(key)) wrong.Add("ra" + I(i) + " misses " + key);
                    foreach (string key in held) if (!may.Contains(key)) wrong.Add("ra" + I(i) + " holds " + key);
                    if (one != null && one != found) wrong.Add("ra" + I(i) + " differs between the nodes");
                    one = found;
                }
            }
            Check.True(writes.Count > 100, "enough writes: " + writes.Count);
            Check.Equal(String.Empty, String.Join("; ", wrong), "keys of the indexes");
        }

        #endregion

        #region Private-Methods

        // A case on a database of its own.
        private static TestCaseDescriptor Own(string id, string name, Func<string, CancellationToken, Task> body)
        {
            if (!PostgresTestFixture.IsAvailable()) return FtsKit.Skipped(id, name, FtsKit.NoDatabase);
            return FtsKit.Async(id, name, async ct =>
            {
                string database = await PostgresTestFixture.CreateDatabaseAsync(ct).ConfigureAwait(false);
                try
                {
                    await body(database, ct).ConfigureAwait(false);
                }
                finally
                {
                    await PostgresTestFixture.DropDatabaseAsync(database, ct).ConfigureAwait(false);
                }
            });
        }

        // Migration 15 as it was at first: rows that are not live were logged too, and only counted writes set the mark.
        private static string FirstForm(string statement)
        {
            if (!statement.Contains("REPLACE FUNCTION pepperx_search_log", StringComparison.Ordinal)) return statement;
            int from = statement.IndexOf("IF (TG_OP = 'INSERT' AND NEW.state <> 'Active')", StringComparison.Ordinal);
            int to = statement.IndexOf("IF TG_OP = 'INSERT' OR TG_OP = 'UPDATE' THEN", StringComparison.Ordinal);
            Check.True(from > 0 && to > from && statement.Contains("indexed OR counted > 0", StringComparison.Ordinal), "the text of migration 15");
            return (statement.Substring(0, from) + statement.Substring(to)).Replace("indexed OR counted > 0", "counted > 0", StringComparison.Ordinal);
        }

        private static string RowSql(string id, string state)
        {
            return "INSERT INTO extents (id, container_id, object_key, state, size_bytes, sha256, storage_driver, storage_location, value_type, member_count) VALUES ('" + id + "', 'c0', convert_to('live', 'UTF8'), '" + state + "', 0, '', 'Distributed', '', 1, 1);";
        }

        private static async Task<NpgsqlConnection> OpenAsync(string database, CancellationToken token)
        {
            NpgsqlConnection conn = new NpgsqlConnection("Host=" + TestEnvironment.Host + ";Port=" + TestEnvironment.Port + ";Database=" + database + ";Username=" + TestEnvironment.User + ";Password=" + TestEnvironment.Password + ";GSS Encryption Mode=Disable;Pooling=false");
            await conn.OpenAsync(token).ConfigureAwait(false);
            return conn;
        }

        private static async Task ExecuteAsync(NpgsqlConnection conn, string sql, CancellationToken token)
        {
            await using NpgsqlCommand cmd = new NpgsqlCommand(sql, conn);
            await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }

        private static async Task<string> TextAsync(NpgsqlConnection conn, string sql, CancellationToken token)
        {
            await using NpgsqlCommand cmd = new NpgsqlCommand(sql, conn);
            return await cmd.ExecuteScalarAsync(token).ConfigureAwait(false) as string ?? String.Empty;
        }

        // What an HSET of an existing hash does to its row, in the open transaction of the connection.
        private static async Task WriteAsync(NpgsqlConnection conn, string container, string key, CancellationToken token)
        {
            await using NpgsqlCommand cmd = new NpgsqlCommand("UPDATE extents SET version = version + 1 WHERE container_id = @c AND object_key = @k AND state = 'Active';", conn);
            cmd.Parameters.AddWithValue("c", container);
            cmd.Parameters.AddWithValue("k", Encoding.UTF8.GetBytes(key));
            Check.Equal(1, await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false), "rows written");
        }

        private static string I(long value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        private static string I(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        #endregion
    }
}
