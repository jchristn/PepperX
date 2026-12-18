namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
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
                Case("T-FLSH-02", "FLUSHDB of a few keys takes no longer while very many deleted ones wait to be destroyed", FlushBesideAsync),
                Case("T-FLSH-03", "Every event of FLUSHDB arrives once, also when PostgreSQL ends the connection meanwhile", FlushEventsSurviveAsync)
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
                "SELECT @cid || '_' || g, @cid, convert_to('seeded:' || g, 'UTF8'), 'Active', 10, '', 'Disk', @cid || '/00/00/' || @cid || '_' || g || '.ext' FROM generate_series(1, @rows) g;" +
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
            async Task<double> MedianAsync(int keys)
            {
                List<double> took = new List<double>();
                for (int round = 0; round < 9; round++)
                {
                    List<string> set = new List<string> { "MSET" };
                    for (int i = 0; i < keys; i++) set.AddRange(new string[] { "k" + i, "v" });
                    await OkAsync(client, set.ToArray()).ConfigureAwait(false);
                    long start = Stopwatch.GetTimestamp();
                    await OkAsync(client, "FLUSHDB").ConfigureAwait(false);
                    took.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                    Check.Equal(":0\r\n", await client.CommandAsync("DBSIZE").ConfigureAwait(false), "keys");
                }
                took.Sort();
                return took[4];
            }
            double one = await MedianAsync(1).ConfigureAwait(false);
            double more = await MedianAsync(200).ConfigureAwait(false);
            await OkAsync(client, "SET", "seed", "x").ConfigureAwait(false);
            await SeedAsync(server, 400000, token).ConfigureAwait(false);
            await OkAsync(client, "FLUSHDB").ConfigureAwait(false);
            double oneBeside = await MedianAsync(1).ConfigureAwait(false);
            double moreBeside = await MedianAsync(200).ConfigureAwait(false);
            long left = await DeletingAsync(server, token).ConfigureAwait(false);
            Console.WriteLine("T-FLSH-02: FLUSHDB of 1 key " + one.ToString("F0", CultureInfo.InvariantCulture) + " ms, of 200 " + more.ToString("F0", CultureInfo.InvariantCulture) + " ms; beside " + left + " deleted rows " + oneBeside.ToString("F0", CultureInfo.InvariantCulture) + " and " + moreBeside.ToString("F0", CultureInfo.InvariantCulture) + " ms");
            Check.True(left > 200000, "rows left to destroy: " + left);
            Check.True(oneBeside < (one * 3) + 30 && moreBeside < (more * 3) + 30, "FLUSHDB takes longer: " + oneBeside + " and " + moreBeside + " ms");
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
