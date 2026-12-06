namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Responses;
    using Test.Shared.Suites.EngineContract;
    using Touchstone.Core;

    /// <summary>
    /// Case builders shared by the RESP family suites (T-STR, T-BIT, T-HLL, T-KEY): parity scripts against the
    /// pinned Redis, cases over a raw RESP connection to the current target's shared server, cases skipped until a
    /// later phase, and contention cases that run on two Durable nodes (engine level, one container) or on the
    /// Memory shared server over many RESP connections.
    /// </summary>
    internal static class RespFamilyCases
    {
        #region Private-Members

        private static readonly Regex _BulkPattern = new Regex("\\$\\d+\\r\\n([^\\r]*)\\r\\n", RegexOptions.Compiled);

        #endregion

        #region Internal-Methods

        /// <summary>
        /// A parity script case; the display name carries the case id.
        /// </summary>
        internal static TestCaseDescriptor Parity(string suiteId, string caseId, string name, string script)
        {
            return RedisParityRunner.Case(suiteId, caseId, caseId + ": " + name, script);
        }

        /// <summary>
        /// A case over one raw RESP connection to the current target's shared server (database 9).
        /// </summary>
        internal static TestCaseDescriptor Resp(string suiteId, string caseId, string name, Func<RawResp, string, CancellationToken, Task> body)
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestCaseDescriptor(suiteId, caseId, caseId + ": " + name, async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                string prefix = "rfc" + Guid.NewGuid().ToString("N").Substring(0, 10) + ":";
                using (RawResp px = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct).ConfigureAwait(false))
                {
                    await px.CommandAsync("SELECT", "9").ConfigureAwait(false);
                    try
                    {
                        await body(px, prefix, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        await DeletePrefixAsync(px, prefix).ConfigureAwait(false);
                    }
                }
            }, skipReason: skip);
        }

        /// <summary>
        /// A case over one raw RESP connection to the current target's shared server and one to the reference Redis,
        /// both in database 9, with one key prefix cleaned on both afterwards.
        /// </summary>
        internal static TestCaseDescriptor RespWithRedis(string suiteId, string caseId, string name, Func<RawResp, RawResp, string, CancellationToken, Task> body)
        {
            string? skip = !RedisReference.IsAvailable() ? RedisReference.SkipReason : PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestCaseDescriptor(suiteId, caseId, caseId + ": " + name, async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                string prefix = "rfc" + Guid.NewGuid().ToString("N").Substring(0, 10) + ":";
                using (RawResp px = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct).ConfigureAwait(false))
                using (RawResp redis = await RawResp.ConnectAsync(RedisReference.Endpoint, ct).ConfigureAwait(false))
                {
                    await px.CommandAsync("SELECT", "9").ConfigureAwait(false);
                    await redis.CommandAsync("SELECT", "9").ConfigureAwait(false);
                    try
                    {
                        await body(px, redis, prefix, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        await DeletePrefixAsync(px, prefix).ConfigureAwait(false);
                        await DeletePrefixAsync(redis, prefix).ConfigureAwait(false);
                    }
                }
            }, skipReason: skip);
        }

        /// <summary>
        /// A case that waits for a later phase.
        /// </summary>
        internal static TestCaseDescriptor Later(string suiteId, string caseId, string name, string phase)
        {
            return new TestCaseDescriptor(suiteId, caseId, caseId + ": " + name, _ => Task.CompletedTask, skipReason: "Needs " + phase);
        }

        /// <summary>
        /// A contention case. On the Durable target it runs on two nodes (two service stacks with their own engines
        /// over one database and one fresh container), worker <c>i</c> on node <c>i % 2</c>; on the Memory target it
        /// runs on the shared Memory server, one RESP3 connection per worker. Replies are RESP3 wire text either way.
        /// </summary>
        internal static TestCaseDescriptor Contention(string suiteId, string caseId, string name, int workers, Func<ContentionNodes, CancellationToken, Task> body)
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestCaseDescriptor(suiteId, caseId, caseId + ": " + name, async ct =>
            {
                if (TestTarget.Current == TestTargetEnum.Memory)
                {
                    RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                    string prefix = "rfc" + Guid.NewGuid().ToString("N").Substring(0, 10) + ":";
                    List<RawResp> clients = new List<RawResp>();
                    try
                    {
                        for (int i = 0; i < workers; i++)
                        {
                            RawResp c = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct).ConfigureAwait(false);
                            clients.Add(c);
                            await c.CommandAsync("HELLO", "3").ConfigureAwait(false);
                            await c.CommandAsync("SELECT", "9").ConfigureAwait(false);
                        }
                        await body(new ContentionNodes(prefix, clients), ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        if (clients.Count > 0) await DeletePrefixAsync(clients[0], prefix).ConfigureAwait(false);
                        foreach (RawResp c in clients) c.Dispose();
                    }
                    return;
                }

                IMetadataDatabaseDriver driver = await PostgresTestFixture.GetSharedAsync(ct).ConfigureAwait(false);
                string root = StorageTestHelper.NewRoot();
                try
                {
                    using (ServiceStack node1 = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, "node1", ct).ConfigureAwait(false))
                    using (ServiceStack node2 = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, "node2", ct).ConfigureAwait(false))
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(node1, ct).ConfigureAwait(false);
                        DataTypeContext context = new DataTypeContext(new DataTypeContainer(c.Id, c.Name, 0));
                        await body(new ContentionNodes(node1.CreateEngine(), node2.CreateEngine(), context), ct).ConfigureAwait(false);
                    }
                }
                finally
                {
                    StorageTestHelper.Cleanup(root);
                }
            }, skipReason: skip);
        }

        /// <summary>
        /// Run <paramref name="count"/> workers in parallel.
        /// </summary>
        internal static async Task Parallel(int count, Func<int, Task> body)
        {
            List<Task> tasks = new List<Task>(count);
            for (int i = 0; i < count; i++)
            {
                int index = i;
                tasks.Add(Task.Run(() => body(index)));
            }
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }

        /// <summary>
        /// Require a reply that is not an error.
        /// </summary>
        internal static void Ok(string wire)
        {
            Check.False(wire.StartsWith("-", StringComparison.Ordinal), "unexpected error reply: " + wire.TrimEnd());
        }

        /// <summary>
        /// The value of an integer reply.
        /// </summary>
        internal static long Int(string wire)
        {
            Check.True(wire.StartsWith(":", StringComparison.Ordinal), "integer reply expected: " + wire.TrimEnd());
            return Int64.Parse(wire.Substring(1, wire.IndexOf('\r') - 1), CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// The payload of a bulk reply, or null for a null reply.
        /// </summary>
        internal static string? Bulk(string wire)
        {
            if (wire == "_\r\n" || wire == "$-1\r\n") return null;
            int eol = wire.IndexOf("\r\n", StringComparison.Ordinal);
            Check.True(wire.StartsWith("$", StringComparison.Ordinal) && eol > 0, "bulk reply expected: " + wire.TrimEnd());
            int len = Int32.Parse(wire.Substring(1, eol - 1), CultureInfo.InvariantCulture);
            return wire.Substring(eol + 2, len);
        }

        /// <summary>
        /// Every bulk payload in a reply, in order (payloads without CR).
        /// </summary>
        internal static List<string> Bulks(string wire)
        {
            List<string> values = new List<string>();
            foreach (Match m in _BulkPattern.Matches(wire)) values.Add(m.Groups[1].Value);
            return values;
        }

        /// <summary>
        /// Delete every key with a prefix in the connection's current database.
        /// </summary>
        internal static async Task DeletePrefixAsync(RawResp client, string prefix)
        {
            try
            {
                string cursor = "0";
                do
                {
                    string reply = await client.CommandAsync("SCAN", cursor, "MATCH", prefix + "*", "COUNT", "1000").ConfigureAwait(false);
                    List<string> items = Bulks(reply);
                    if (items.Count == 0) break;
                    cursor = items[0];
                    if (items.Count > 1)
                    {
                        List<string> del = new List<string> { "DEL" };
                        for (int i = 1; i < items.Count; i++) del.Add(items[i]);
                        await client.CommandAsync(del.ToArray()).ConfigureAwait(false);
                    }
                }
                while (cursor != "0");
            }
            catch (Exception)
            {
                // Cleanup is best effort.
            }
        }

        /// <summary>
        /// Latin-1 bytes of a string (every char one byte).
        /// </summary>
        internal static byte[] Latin1(string text)
        {
            return Encoding.Latin1.GetBytes(text);
        }

        #endregion
    }
}
