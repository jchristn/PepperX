namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Data;
    using System.Diagnostics;
    using System.Globalization;
    using System.Text;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Models;
    using Touchstone.Core;

    /// <summary>
    /// T-FLSH: <c>FLUSHDB</c> and <c>FLUSHALL</c> of very many keys in Durable mode, through a running server: no row in memory for each
    /// key, events in order, and the deleted rows destroyed in the background.
    /// </summary>
    public static class RespFlushSuite
    {
        #region Private-Members

        private const string Suite = "RespFlush";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(Suite, "RESP: FLUSHDB and FLUSHALL of very many keys (Durable)", new List<TestCaseDescriptor>
            {
                Case("T-FLSH-01", "FLUSHDB and FLUSHALL of very many keys, alone and in MULTI: a quick reply, events in order, all rows destroyed afterwards", FlushManyAsync),
                Case("T-FLSH-02", "FLUSHDB of a few keys takes no longer while very many deleted ones wait to be destroyed, and reads them only while an older transaction can see them", FlushBesideAsync),
                Case("T-FLSH-03", "Every event of FLUSHDB arrives once, also when PostgreSQL ends the connection meanwhile", FlushEventsSurviveAsync),
                Case("T-FLSH-04", "Each page of deleted rows reads only its own rows, also when the statistics do not know that so many are deleted", DeletedPagesAsync)
            });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, async ct => await body(ct).ConfigureAwait(false), skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable");
        }

        private static async Task<RespPushClient> ConnectAsync(int port, int database, CancellationToken token)
        {
            RespPushClient client = await RespPushClient.ConnectAsync(port, token).ConfigureAwait(false);
            client.ReplyTimeout = TimeSpan.FromMinutes(2);
            await client.CommandAsync("SELECT", database.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
            return client;
        }

        private static Task<RestTestServer> ServerAsync(CancellationToken token)
        {
            return RestTestServer.StartAsync(TestTargetEnum.Durable, false, true, false, false, null, token);
        }

        private static async Task OkAsync(RespPushClient client, params string[] command)
        {
            string reply = await client.CommandAsync(command).ConfigureAwait(false);
            Check.False(reply.StartsWith('-'), String.Join(" ", command) + ": " + reply);
        }

        // Rows as of strings. Their files are missing, which is no obstacle to deleting them.
        private static async Task SeedAsync(RestTestServer server, int rows, CancellationToken token)
        {
            await using NpgsqlCommand find = server.Server.DurableEngine!.Pg.DataSource.CreateCommand("SELECT container_id FROM extents WHERE state = 'Active' LIMIT 1;");
            string id = (string)(await find.ExecuteScalarAsync(token).ConfigureAwait(false))!;
            await using NpgsqlCommand cmd = server.Server.DurableEngine!.Pg.DataSource.CreateCommand(
                "INSERT INTO extents (id, container_id, object_key, state, size_bytes, sha256, storage_driver, storage_location) " +
                "SELECT @cid || '_' || g, @cid, convert_to('seeded:' || g, 'UTF8'), 'Active', 10, '', 'Distributed', @cid || '/00/00/' || @cid || '_' || g || '.ext' FROM generate_series(1, @rows) g;" +
                "UPDATE containers SET object_count = object_count + @rows, total_bytes = total_bytes + 10 * @rows WHERE id = @cid;");
            cmd.CommandTimeout = 0;
            cmd.Parameters.AddWithValue("cid", id);
            cmd.Parameters.AddWithValue("rows", rows);
            await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }

        private static async Task<long> DeletingAsync(RestTestServer server, CancellationToken token)
        {
            await using NpgsqlCommand cmd = server.Server.DurableEngine!.Pg.DataSource.CreateCommand("SELECT count(*) FROM extents WHERE state = 'Deleting';");
            return (long)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!;
        }

        private static async Task FlushManyAsync(CancellationToken token)
        {
            int rows = Int32.TryParse(Environment.GetEnvironmentVariable("FLUSH_TEST_KEYS"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int configured) ? configured : 50000;
            await using RestTestServer server = await ServerAsync(token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            List<string> events = new List<string>();
            int flushed = 0;
            server.Server.Events!.AddObserver(evt =>
            {
                lock (events)
                {
                    if (evt.Command == "flushdb" && evt.EventType == ObjectEventTypeEnum.Deleted) flushed++;
                    if (events.Count == 0 || events[events.Count - 1] != evt.Command) events.Add(evt.Command ?? String.Empty);
                }
            });
            foreach (string flush in new string[] { "FLUSHDB", "FLUSHALL" })
            foreach (string way in new string[] { "MULTI", "plain" })
            {
                string mark = flush + " " + way;
                await OkAsync(client, "SET", "real", "x").ConfigureAwait(false);
                await client.CommandAsync("HSET", "hash", "f", "v").ConfigureAwait(false);
                await SeedAsync(server, rows, token).ConfigureAwait(false);
                lock (events)
                {
                    events.Clear();
                    flushed = 0;
                }
                long start = Stopwatch.GetTimestamp();
                string reply;
                if (way == "plain")
                {
                    reply = await client.CommandAsync(flush).ConfigureAwait(false);
                }
                else
                {
                    await OkAsync(client, "MULTI").ConfigureAwait(false);
                    await OkAsync(client, "RPUSH", "first", "1").ConfigureAwait(false);
                    await OkAsync(client, "SET", "own", "x").ConfigureAwait(false);
                    await OkAsync(client, flush).ConfigureAwait(false);
                    await OkAsync(client, "HSET", "last", "a", "1").ConfigureAwait(false);
                    await OkAsync(client, "DBSIZE").ConfigureAwait(false);
                    reply = await client.CommandAsync("EXEC").ConfigureAwait(false);
                }
                TimeSpan took = Stopwatch.GetElapsedTime(start);
                string expected = way == "plain" ? "+OK\r\n" : "*5\r\n:1\r\n+OK\r\n+OK\r\n:1\r\n:1\r\n";
                Check.Equal(expected, reply, mark);
                Check.Equal(way == "plain" ? ":0\r\n" : ":1\r\n", await client.CommandAsync("DBSIZE").ConfigureAwait(false), mark + ", keys");
                lock (events)
                {
                    // The reply comes after the events.
                    Check.Equal(rows + (way == "plain" ? 2 : 4), flushed, mark + ", events");
                    Check.Equal(way == "plain" ? "flushdb" : "rpush,set,flushdb,hset", String.Join(",", events), mark + ", order of events");
                }
                Console.WriteLine("T-FLSH-01: " + mark + " of " + rows + " keys: reply after " + took.TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture) + " ms, then " + await DeletingAsync(server, token).ConfigureAwait(false) + " rows left to destroy");
                long left = -1;
                while (left != 0 && Stopwatch.GetElapsedTime(start) < TimeSpan.FromMinutes(20))
                {
                    if (left > 0) await Task.Delay(100, token).ConfigureAwait(false);
                    left = await DeletingAsync(server, token).ConfigureAwait(false);
                }
                Check.Equal(0L, left, mark + ", rows left");
                Console.WriteLine("T-FLSH-01: " + mark + ": all destroyed after " + Stopwatch.GetElapsedTime(start).TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture) + " ms");
                await OkAsync(client, "FLUSHDB").ConfigureAwait(false);
            }
        }

        private static async Task FlushBesideAsync(CancellationToken token)
        {
            await using RestTestServer server = await ServerAsync(token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            using RespPushClient elsewhere = await ConnectAsync(server.RespPort, 8, token).ConfigureAwait(false);

            // The same in a container without deleted rows, in turns, so that a busy machine slows down both. Returns the medians.
            async Task<double[]> FlushesAsync(int keys)
            {
                RespPushClient[] clients = new RespPushClient[] { client, elsewhere };
                List<double>[] took = new List<double>[] { new List<double>(), new List<double>() };
                for (int round = 0; round < 9; round++)
                {
                    for (int c = 0; c < clients.Length; c++)
                    {
                        List<string> set = new List<string> { "MSET" };
                        for (int i = 0; i < keys; i++) set.AddRange(new string[] { "k" + i, "v" });
                        await OkAsync(clients[c], set.ToArray()).ConfigureAwait(false);
                        long start = Stopwatch.GetTimestamp();
                        await OkAsync(clients[c], "FLUSHDB").ConfigureAwait(false);
                        took[c].Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                        Check.Equal(":0\r\n", await clients[c].CommandAsync("DBSIZE").ConfigureAwait(false), "keys");
                    }
                }
                return Array.ConvertAll(took, list =>
                {
                    list.Sort();
                    return list[list.Count / 2];
                });
            }

            // As long as a transaction is open that began before the rows were deleted, PostgreSQL has to look at each of them every
            // time. An ANALYZE that autovacuum starts by chance is such a transaction, for up to ten seconds. So here autovacuum
            // leaves the table alone, and the test opens the transaction itself.
            NpgsqlDataSource database = server.Server.DurableEngine!.Pg.DataSource;
            await ExecuteAsync(database, "ALTER TABLE extents SET (autovacuum_enabled = off);", token).ConfigureAwait(false);
            await OkAsync(client, "SET", "seed", "x").ConfigureAwait(false);
            await SeedAsync(server, 400000, token).ConfigureAwait(false);
            double[] oneSeen;
            double[] moreSeen;
            List<string> passSeen;

            // The sweeper must not destroy the deleted rows before the test has measured beside them, however fast it is: a
            // transaction that begins after the FLUSHDB holds them, and the sweeper leaves out rows that another session holds. It
            // sees the old versions of those rows as gone, so it does not keep them in the way as the older transaction does.
            await using NpgsqlConnection holder = await database.OpenConnectionAsync(token).ConfigureAwait(false);
            await using NpgsqlTransaction held = await holder.BeginTransactionAsync(IsolationLevel.ReadCommitted, token).ConfigureAwait(false);
            await using (NpgsqlConnection older = await database.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction open = await older.BeginTransactionAsync(IsolationLevel.RepeatableRead, token).ConfigureAwait(false))
            {
                await using (NpgsqlCommand look = new NpgsqlCommand("SELECT count(*) FROM containers;", older, open)) await look.ExecuteScalarAsync(token).ConfigureAwait(false);
                await OkAsync(client, "FLUSHDB").ConfigureAwait(false);
                await using (NpgsqlCommand hold = new NpgsqlCommand("SELECT count(*) FROM (SELECT id FROM extents WHERE state = 'Deleting' AND object_key >= convert_to('seeded:', 'UTF8') FOR UPDATE) h;", holder, held))
                {
                    hold.CommandTimeout = 0;
                    await hold.ExecuteScalarAsync(token).ConfigureAwait(false);
                }
                oneSeen = await FlushesAsync(1).ConfigureAwait(false);
                moreSeen = await FlushesAsync(200).ConfigureAwait(false);
                passSeen = await PassAsync(database, token).ConfigureAwait(false);
            }
            double[] one = await FlushesAsync(1).ConfigureAwait(false);
            double[] more = await FlushesAsync(200).ConfigureAwait(false);
            List<string> pass = await PassAsync(database, token).ConfigureAwait(false);
            long left = await DeletingAsync(server, token).ConfigureAwait(false);
            await held.RollbackAsync(token).ConfigureAwait(false);

            Report("beside " + left + " deleted rows", one, more, pass);
            Report("while an older transaction sees them", oneSeen, moreSeen, passSeen);

            // The sweeper goes on meanwhile but leaves the held rows, and the index keeps an entry for each of the 400000 rows; those are what counts.
            Check.True(left > 100000, "rows left to destroy: " + left);
            Check.True(Pages(passSeen) > 50000, "pages of the deleted rows: " + Pages(passSeen));

            // How many pages a pass reads does not depend on how busy the machine is, so this tells whether the rows are out of the way.
            Check.True(Pages(pass) < Pages(passSeen) / 4, "pages read beside deleted rows: " + Pages(pass) + ", while they are seen " + Pages(passSeen));
            Check.True(one[0] < (one[1] * 3) + 30 && more[0] < (more[1] * 3) + 30, "FLUSHDB takes longer: " + one[0] + " and " + more[0] + " ms, elsewhere " + one[1] + " and " + more[1] + " ms");
            double most = 30 + (Took(passSeen) * 2);
            Check.True(oneSeen[0] < (oneSeen[1] * 3) + most && moreSeen[0] < (moreSeen[1] * 3) + most, "FLUSHDB takes longer than a pass over the deleted rows: " + oneSeen[0] + " and " + moreSeen[0] + " ms, a pass " + Took(passSeen) + " ms");
        }

        private static void Report(string when, double[] one, double[] more, List<string> pass)
        {
            string Ms(double value)
            {
                return value.ToString("F0", CultureInfo.InvariantCulture);
            }
            Console.WriteLine("T-FLSH-02: FLUSHDB of 1 and of 200 keys " + when + ": " + Ms(one[0]) + " and " + Ms(more[0]) + " ms, elsewhere " + Ms(one[1]) + " and " + Ms(more[1]) +
                " ms; one pass over them " + Ms(Took(pass)) + " ms, " + Pages(pass) + " pages");
        }

        // What PostgreSQL itself needs to find out that the index of the active keys has no active row: plans with their figures.
        private static async Task<List<string>> PassAsync(NpgsqlDataSource database, CancellationToken token)
        {
            List<string> plans = new List<string>();
            await using NpgsqlConnection connection = await database.OpenConnectionAsync(token).ConfigureAwait(false);
            await using NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false);
            for (int round = 0; round < 5; round++)
            {
                await using NpgsqlCommand cmd = new NpgsqlCommand("SET LOCAL enable_seqscan = off; SET LOCAL enable_bitmapscan = off; SET LOCAL enable_sort = off; EXPLAIN (ANALYZE, BUFFERS) " +
                    "SELECT id FROM extents WHERE container_id = (SELECT container_id FROM extents WHERE state = 'Deleting' LIMIT 1) AND state = 'Active' ORDER BY object_key LIMIT 1;", connection, tx);
                await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false);
                StringBuilder plan = new StringBuilder();
                while (await reader.ReadAsync(token).ConfigureAwait(false)) plan.AppendLine(reader.GetString(0));
                plans.Add(plan.ToString());
            }
            return plans;
        }

        private static double Took(List<string> plans)
        {
            List<double> took = plans.ConvertAll(plan => Double.Parse(Regex.Match(plan, "Execution Time: ([0-9.]+)").Groups[1].Value, CultureInfo.InvariantCulture));
            took.Sort();
            return took[took.Count / 2];
        }

        // The first line about buffers is that of the whole statement.
        private static long Pages(List<string> plans)
        {
            Match line = Regex.Match(plans[plans.Count - 1], "Buffers: shared(?: hit=([0-9]+))?(?: read=([0-9]+))?");
            Check.True(line.Success, "a plan with buffers: " + plans[plans.Count - 1]);
            long pages = 0;
            for (int i = 1; i <= 2; i++)
            {
                if (line.Groups[i].Success) pages += Int64.Parse(line.Groups[i].Value, CultureInfo.InvariantCulture);
            }
            return pages;
        }

        private static async Task ExecuteAsync(NpgsqlDataSource database, string sql, CancellationToken token)
        {
            await using NpgsqlCommand cmd = database.CreateCommand(sql);
            cmd.CommandTimeout = 0;
            await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }

        private static async Task DeletedPagesAsync(CancellationToken token)
        {
            const int rows = 100000;
            const int pages = 20;
            const int size = 256;
            await using RestTestServer server = await ServerAsync(token).ConfigureAwait(false);
            NpgsqlDataSource database = server.Server.DurableEngine!.Pg.DataSource;
            using RespPushClient client = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            await OkAsync(client, "SET", "seed", "x").ConfigureAwait(false);
            await ExecuteAsync(database, "ALTER TABLE extents SET (autovacuum_enabled = off);", token).ConfigureAwait(false);
            await SeedAsync(server, rows, token).ConfigureAwait(false);
            await ExecuteAsync(database, "ANALYZE extents;", token).ConfigureAwait(false);
            await ExecuteAsync(database, "UPDATE extents SET state = 'Deleting';", token).ConfigureAwait(false);
            string container;
            await using (NpgsqlCommand cmd = database.CreateCommand("SELECT container_id FROM extents LIMIT 1;")) container = (string)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!;

            foreach (bool leased in new bool[] { true, false })
            {
                long before = await FetchedAsync(database, 0, token).ConfigureAwait(false);
                IBackupMethods backups = server.Server.DurableEngine!.Pg.Backups!;
                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                Extent? last = null;
                long start = Stopwatch.GetTimestamp();
                for (int page = 0; page < pages; page++)
                {
                    IReadOnlyList<Extent> found = await backups.ListTombstonesAsync(container, last, size, leased, token).ConfigureAwait(false);
                    Check.Equal(size, found.Count, "rows of a page");
                    foreach (Extent row in found) Check.True(seen.Add(row.Id), "twice: " + row.Id);
                    last = found[found.Count - 1];
                }
                double took = Stopwatch.GetElapsedTime(start).TotalMilliseconds / pages;
                long fetched = await FetchedAsync(database, before + (pages * size), token).ConfigureAwait(false) - before;
                Console.WriteLine("T-FLSH-04: " + pages + " pages of " + size + " rows (leased " + leased + "): " + took.ToString("F1", CultureInfo.InvariantCulture) + " ms each, " + fetched + " rows read");
                Check.True(fetched >= pages * size, "PostgreSQL has counted the reads: " + fetched);
                Check.True(fetched < pages * size * 4, "rows read for " + (pages * size) + " rows: " + fetched);
            }
        }

        // Rows read through an index. The server reads the whole table now and then for its figures, which does not count here.
        // PostgreSQL adds a session's reads with a delay of up to ten seconds.
        private static async Task<long> FetchedAsync(NpgsqlDataSource database, long atLeast, CancellationToken token)
        {
            long fetched = 0;
            for (int i = 0; i < 60; i++)
            {
                await Task.Delay(i == 0 ? 1500 : 250, token).ConfigureAwait(false);
                await using NpgsqlCommand cmd = database.CreateCommand("SELECT pg_stat_force_next_flush(); SELECT idx_tup_fetch FROM pg_stat_user_tables WHERE relname = 'extents';");
                await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false);
                await reader.NextResultAsync(token).ConfigureAwait(false);
                await reader.ReadAsync(token).ConfigureAwait(false);
                fetched = reader.GetInt64(0);
                if (fetched >= atLeast) break;
            }
            return fetched;
        }

        private static async Task FlushEventsSurviveAsync(CancellationToken token)
        {
            const int rows = 5000;
            await using RestTestServer server = await ServerAsync(token).ConfigureAwait(false);
            NpgsqlDataSource database = server.Server.DurableEngine!.Pg.DataSource;
            using RespPushClient client = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            client.ReplyTimeout = TimeSpan.FromSeconds(60);
            foreach (string way in new string[] { "plain", "MULTI" })
            {
                await OkAsync(client, "SET", "seed", "x").ConfigureAwait(false);
                await SeedAsync(server, rows, token).ConfigureAwait(false);
                ConcurrentDictionary<string, int> seen = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
                int count = 0;
                int ended = 0;
                Action<ObjectEvent> observer = evt =>
                {
                    if (evt.EventType != ObjectEventTypeEnum.Deleted) return;
                    seen.AddOrUpdate(evt.Key, 1, (_, n) => n + 1);
                    if (Interlocked.Increment(ref count) != 1500) return;
                    // The connection that reads the rows is the one that has just run FETCH.
                    using NpgsqlCommand end = database.CreateCommand("SELECT count(pg_terminate_backend(pid)) FROM pg_stat_activity WHERE datname = current_database() AND pid <> pg_backend_pid() AND query LIKE 'FETCH %';");
                    ended = (int)(long)end.ExecuteScalar()!;
                };
                server.Server.Events!.AddObserver(observer);
                if (way == "MULTI")
                {
                    await OkAsync(client, "MULTI").ConfigureAwait(false);
                    await OkAsync(client, "FLUSHDB").ConfigureAwait(false);
                }
                await OkAsync(client, way == "MULTI" ? "EXEC" : "FLUSHDB").ConfigureAwait(false);
                server.Server.Events!.RemoveObserver(observer);
                Check.Equal(1, ended, way + ": connections ended");
                Check.Equal(rows + 1, seen.Count, way + ": keys with an event");
                Check.Equal(rows + 1, count, way + ": events");
                Check.Equal(0L, await LeftAsync(server, token).ConfigureAwait(false), way + ": rows left");
            }
        }

        // How many deleted rows are still there after a while.
        private static async Task<long> LeftAsync(RestTestServer server, CancellationToken token)
        {
            long left = -1;
            for (int i = 0; i < 200 && left != 0; i++)
            {
                if (i > 0) await Task.Delay(50, token).ConfigureAwait(false);
                left = await DeletingAsync(server, token).ConfigureAwait(false);
            }
            return left;
        }

        #endregion
    }
}
