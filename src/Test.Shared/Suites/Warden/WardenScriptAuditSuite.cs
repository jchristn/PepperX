namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Scripting.Host;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server.Settings;
    using Touchstone.Core;

    /// <summary>
    /// What Warden records about scripts when a transaction or a connection ends early, when the node cannot list every
    /// refusal, and what is left of a tenant's scripts when the tenant is removed while another replica still serves it.
    /// </summary>
    public static class WardenScriptAuditSuite
    {
        private const string _SuiteId = "WardenScriptAudit";
        private const string _Hidden = "redis.pcall('SET', 'k', 'v') return 'fine'";
        private const string _Library = "#!lua name=lib\nredis.register_function('f', function() return 1 end)";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>The suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden script audit",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "QueuedRecords", "Script management queued in MULTI is recorded when the transaction is discarded, aborted, reset, or cut off", ct => QueuedRecordsAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Unanswered", "Script management that the node never answered is recorded when the client leaves", ct => UnansweredAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "ManyRefusals", "Refusals beyond the node's list are recorded with their number", ct => ManyRefusalsAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "BeforeSubscribe", "A refusal before SUBSCRIBE or HELLO in one batch is recorded with its command", ct => BeforeSubscribeAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "NodeError", "A node that does not list its refusals is recorded as that, not as a lost connection", ct => NodeErrorAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "RemovedWhileLoading", "Nuking or deleting a tenant leaves no library, also when another replica still loads them", ct => RemovedWhileLoadingAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "SlotForOthers", "One tenant cannot take every script slot of a node", ct => SlotForOthersAsync(ct))
                });
        }

        private static async Task QueuedRecordsAsync(CancellationToken token)
        {
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(false).ConfigureAwait(false))
            {
                User admin = await f.TenantAsync("queued").ConfigureAwait(false);
                using (RespPushClient client = await f.ConnectAsync(admin).ConfigureAwait(false))
                {
                    await QueueAsync(client, "discarded").ConfigureAwait(false);
                    Check.Equal("+OK\r\n", await client.CommandAsync("DISCARD").ConfigureAwait(false), "DISCARD");
                    await ManagedAsync(f, admin, "discarded", "in MULTI; discarded").ConfigureAwait(false);

                    await QueueAsync(client, "aborted").ConfigureAwait(false);
                    Check.True((await client.CommandAsync("SCRIPT", "DEBUG", "YES").ConfigureAwait(false)).StartsWith("-NOPERM", StringComparison.Ordinal), "refused");
                    Check.True((await client.CommandAsync("EXEC").ConfigureAwait(false)).StartsWith("-EXECABORT", StringComparison.Ordinal), "EXEC");
                    await ManagedAsync(f, admin, "aborted", "in MULTI; not run").ConfigureAwait(false);

                    await QueueAsync(client, "reset").ConfigureAwait(false);
                    Check.Equal("+RESET\r\n", await client.CommandAsync("RESET").ConfigureAwait(false), "RESET");
                    await ManagedAsync(f, admin, "reset", "in MULTI; discarded").ConfigureAwait(false);
                }

                using (RespPushClient client = await f.ConnectAsync(admin).ConfigureAwait(false)) await QueueAsync(client, "left").ConfigureAwait(false);
                await ManagedAsync(f, admin, "left", "in MULTI; the connection ended first").ConfigureAwait(false);

                // However many there are, each has its own record.
                User many = await f.TenantAsync("queuedmany").ConfigureAwait(false);
                StringBuilder batch = new StringBuilder(Wire("MULTI"));
                for (int i = 0; i < 5000; i++) batch.Append(Wire("SCRIPT", "LOAD", "return " + i.ToString(CultureInfo.InvariantCulture)));
                using (RespPushClient client = await f.ConnectAsync(many).ConfigureAwait(false))
                {
                    await client.SendRawAsync(Encoding.UTF8.GetBytes(batch.ToString())).ConfigureAwait(false);
                    Check.Equal("+OK\r\n", await client.ReadAsync().ConfigureAwait(false), "MULTI");
                    for (int i = 0; i < 5000; i++) Check.Equal("+QUEUED\r\n", await client.ReadAsync().ConfigureAwait(false), "queued");
                    Check.Equal("+OK\r\n", await client.CommandAsync("DISCARD").ConfigureAwait(false), "DISCARD of many");
                }

                AuditFilter filter = new AuditFilter { EventTypes = new List<AuditEventTypeEnum> { AuditEventTypeEnum.ScriptManaged } };
                Check.True(await TestWait.UntilAsync(async () => (await f.Harness.Server.Audit!.EnumerateAsync(many.TenantId, filter, new EnumerationQuery { MaxResults = 1 }).ConfigureAwait(false)).TotalRecords == 5000, token).ConfigureAwait(false), "5000 records");
            }
        }

        private static async Task QueueAsync(RespPushClient client, string script)
        {
            Check.Equal("+OK\r\n", await client.CommandAsync("MULTI").ConfigureAwait(false), "MULTI");
            Check.Equal("+QUEUED\r\n", await client.CommandAsync("SCRIPT", "LOAD", "return '" + script + "'").ConfigureAwait(false), "SCRIPT LOAD");
        }

        private static Task ManagedAsync(WardenScriptFixture f, User admin, string script, string outcome)
        {
            string sha = ScriptHost.Sha(Encoding.UTF8.GetBytes("return '" + script + "'"));
            return f.AuditAsync(admin.TenantId, AuditEventTypeEnum.ScriptManaged, r => Has(r.StatusDescription, sha) && Has(r.StatusDescription, outcome), script);
        }

        private static async Task UnansweredAsync(CancellationToken token)
        {
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(true).ConfigureAwait(false))
            {
                User admin = await f.TenantAsync("unanswered").ConfigureAwait(false);
                f.Fake.ManagementReply = String.Empty;
                using (RespPushClient client = await f.ConnectAsync(admin).ConfigureAwait(false))
                {
                    await client.SendAsync("SCRIPT", "LOAD", "return 'silent'").ConfigureAwait(false);
                    Check.True(await TestWait.UntilAsync(() => f.Fake.Count("SCRIPT LOAD") == 1, token).ConfigureAwait(false), "the node has the command");
                }

                await ManagedAsync(f, admin, "silent", "the connection ended before the node answered").ConfigureAwait(false);
            }
        }

        private static async Task ManyRefusalsAsync(CancellationToken token)
        {
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(false).ConfigureAwait(false))
            {
                User viewer = await ViewerAsync(f, "many").ConfigureAwait(false);
                string[] commands = new string[]
                {
                    "SET", "GETSET", "SETNX", "SETEX", "PSETEX", "APPEND", "DEL", "UNLINK", "INCR", "INCRBY", "DECR", "DECRBY", "INCRBYFLOAT", "SETRANGE",
                    "EXPIRE", "PEXPIRE", "PERSIST", "RENAME", "RENAMENX", "LPUSH", "RPUSH", "LPOP", "RPOP", "LSET", "LTRIM", "LINSERT", "LREM", "SADD", "SREM",
                    "SPOP", "SMOVE", "HSET", "HDEL", "HINCRBY", "HSETNX", "ZADD", "ZREM", "ZINCRBY", "ZPOPMIN", "ZPOPMAX"
                };
                long expected;
                string body = "local n = 0 for _, c in ipairs({'" + String.Join("','", commands) + "'}) do for a = 1, 4 do local r = redis.pcall(c, unpack({'1', '1', '1', '1'}, 1, a)) if type(r) == 'table' and r.err and r.err:find('permission') then n = n + 1 end end end return n";
                using (RespPushClient client = await f.ConnectAsync(viewer).ConfigureAwait(false))
                {
                    string reply = await client.CommandAsync("EVAL", body, "0").ConfigureAwait(false);
                    Check.True(reply.StartsWith(':'), reply);
                    expected = long.Parse(reply.Trim('\r', '\n', ':'), CultureInfo.InvariantCulture);
                    Check.True(expected >= 40, "refusals: " + expected);
                }

                AuditRecord more = await f.AuditAsync(viewer.TenantId, AuditEventTypeEnum.AuthorizationDenied, r => Has(r.DenialReason, "more commands refused inside scripts"), "the rest").ConfigureAwait(false);
                long total = long.Parse(more.DenialReason!.Split(' ')[0], CultureInfo.InvariantCulture);
                int listed = 0;
                foreach (AuditRecord record in await f.RecordsAsync(viewer.TenantId, AuditEventTypeEnum.AuthorizationDenied).ConfigureAwait(false))
                {
                    if (!Has(record.DenialReason, "refused inside script ")) continue;
                    listed++;
                    string count = record.DenialReason!.Substring(record.DenialReason.LastIndexOf(", ", StringComparison.Ordinal) + 2);
                    total += long.Parse(count.Split(' ')[0], CultureInfo.InvariantCulture);
                }

                Check.Equal(32, listed, "listed one by one");
                Check.Equal(expected, total, "every refusal is counted");
            }
        }

        private static async Task BeforeSubscribeAsync(CancellationToken token)
        {
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(false).ConfigureAwait(false))
            {
                User viewer = await ViewerAsync(f, "subscribe").ConfigureAwait(false);
                string session = await f.Harness.UserTokenAsync(viewer.TenantId, viewer.Email, token).ConfigureAwait(false);
                string[][] nexts = new string[][] { new string[] { "SUBSCRIBE", "ch" }, new string[] { "PSUBSCRIBE", "ch*" }, new string[] { "HELLO", "3" } };
                foreach (string[] next in nexts)
                {
                    string script = "-- " + next[0] + "\n" + _Hidden;
                    using (TcpClient client = new TcpClient())
                    {
                        await client.ConnectAsync("127.0.0.1", f.Harness.RespPort, token).ConfigureAwait(false);
                        byte[] batch = Encoding.UTF8.GetBytes(Wire("AUTH", session) + Wire("EVAL", script, "0") + Wire(next));
                        await client.GetStream().WriteAsync(batch, token).ConfigureAwait(false);
                        string sha = ScriptHost.Sha(Encoding.UTF8.GetBytes(script));
                        await f.AuditAsync(viewer.TenantId, AuditEventTypeEnum.AuthorizationDenied, r => Has(r.DenialReason, sha) && Has(r.RequestType, "SET"), next[0]).ConfigureAwait(false);
                    }
                }

                foreach (AuditRecord record in await f.RecordsAsync(viewer.TenantId, AuditEventTypeEnum.AuthorizationDenied).ConfigureAwait(false))
                {
                    Check.False(Has(record.DenialReason, "before the node reported"), "nothing was missed: " + record.DenialReason);
                }
            }
        }

        private static async Task NodeErrorAsync(CancellationToken token)
        {
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(true).ConfigureAwait(false))
            {
                User viewer = await ViewerAsync(f, "nodeerror").ConfigureAwait(false);
                f.Fake.DenialsReply = "-ERR not now\r\n";
                using (RespPushClient client = await f.ConnectAsync(viewer).ConfigureAwait(false))
                {
                    Check.Equal("+OK\r\n", await client.CommandAsync("EVAL", _Hidden, "0").ConfigureAwait(false), "EVAL");
                    await f.AuditAsync(viewer.TenantId, AuditEventTypeEnum.AuthorizationDenied, r => Has(r.DenialReason, "the node did not report") && Has(r.DenialReason, "ERR not now"), "the node's error").ConfigureAwait(false);
                }
            }
        }

        private static async Task RemovedWhileLoadingAsync(CancellationToken token)
        {
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(false).ConfigureAwait(false))
            {
                WardenSettings replica = await f.Harness.StartReplicaAsync(token).ConfigureAwait(false);
                string root = await f.Harness.AdminTokenAsync(token).ConfigureAwait(false);
                foreach (string verb in new string[] { "/nuke?confirm=", String.Empty })
                {
                    User user = await f.TenantAsync(verb.Length > 0 ? "nuked" : "deleted").ConfigureAwait(false);
                    string session = await f.Harness.UserTokenAsync(user.TenantId, user.Email, token).ConfigureAwait(false);
                    long loaded = 0;
                    using (CancellationTokenSource stop = new CancellationTokenSource())
                    using (RespPushClient client = await RespPushClient.ConnectAsync(replica.DataPlane.Resp.Port, token).ConfigureAwait(false))
                    {
                        Check.Equal("+OK\r\n", await client.CommandAsync("AUTH", session).ConfigureAwait(false), "AUTH on the replica");
                        Task loop = Task.Run(async () =>
                        {
                            while (!stop.IsCancellationRequested && (await client.CommandAsync("FUNCTION", "LOAD", "REPLACE", _Library).ConfigureAwait(false)).StartsWith('$')) Interlocked.Increment(ref loaded);
                        });
                        Check.True(await TestWait.UntilAsync(() => Interlocked.Read(ref loaded) > 0, token).ConfigureAwait(false), "a library is loaded");

                        if (verb.Length == 0)
                        {
                            // Only a tenant without containers can be deleted.
                            FrontendContainer container = (await f.Harness.Server.Namespace!.ResolveAsync(user.TenantId, ContainerNameRules.RespContainerName(0, f.Harness.Server.Namespace.Options), token).ConfigureAwait(false))!;
                            await f.Harness.Server.Database!.ContainerRespIndexes.ClearAsync(user.TenantId, container.Id, token).ConfigureAwait(false);
                            await f.Harness.Server.Database.Containers.DeleteAsync(user.TenantId, container.Id, token).ConfigureAwait(false);
                        }

                        string path = "/v1.0/tenants/" + user.TenantId + (verb.Length > 0 ? verb + user.TenantId : String.Empty);
                        WardenRestReply reply = await f.Harness.HttpAsync(HttpMethod.Delete, f.Harness.ManagementUrl + path, WardenHarness.Bearer(root, null), null, token).ConfigureAwait(false);
                        Check.Equal(verb.Length > 0 ? 200 : 204, reply.Status, "removed");

                        // A second on top of the replica's poll interval.
                        await Task.Delay(2500, token).ConfigureAwait(false);
                        stop.Cancel();
                        await loop.ConfigureAwait(false);
                    }

                    using (RespPushClient node = await RespPushClient.ConnectAsync(f.Harness.Nodes[0].RespPort, token).ConfigureAwait(false))
                    {
                        Check.Equal("+OK\r\n", await node.CommandAsync("PEPPERX.SCRIPTCONTEXT", "{\"Scope\":\"" + ScriptScopeCleaner.ScopeOf(user.TenantId) + "\",\"CommandSets\":[],\"Containers\":[]}").ConfigureAwait(false), "scope");
                        Check.Equal("*0\r\n", await node.CommandAsync("FUNCTION", "LIST").ConfigureAwait(false), "no library is left after " + (verb.Length > 0 ? "nuke" : "delete"));
                    }
                }
            }
        }

        private static async Task SlotForOthersAsync(CancellationToken token)
        {
            WardenHarnessOptions options = new WardenHarnessOptions { NodeCount = 1, Rest = false, Websockets = false, McpHttp = false, McpTcp = false, S3 = false };
            options.Configure = s => { s.Scripting.Enabled = true; s.Scripting.MaxDurationMs = 10000; };
            options.ConfigureNode = s => { s.Resp.Scripting.MaxConcurrent = 2; s.Resp.Scripting.MaxDurationMs = 10000; };
            await using (WardenHarness h = await WardenHarness.StartAsync(options, token).ConfigureAwait(false))
            {
                List<string> sessions = new List<string>();
                foreach (string name in new string[] { "greedy", "modest" })
                {
                    Tenant tenant = await h.TenantAsync(name, token).ConfigureAwait(false);
                    User user = await h.UserAsync(tenant.Id, "a@" + name + ".example", BuiltInRoles.TenantAdmin, null, token).ConfigureAwait(false);
                    sessions.Add(await h.UserTokenAsync(tenant.Id, user.Email, token).ConfigureAwait(false));
                }

                List<RespPushClient> greedy = new List<RespPushClient>();
                try
                {
                    for (int i = 0; i < 4; i++)
                    {
                        RespPushClient client = await RespPushClient.ConnectAsync(h.RespPort, token).ConfigureAwait(false);
                        greedy.Add(client);
                        Check.Equal("+OK\r\n", await client.CommandAsync("AUTH", sessions[0]).ConfigureAwait(false), "AUTH");
                        Check.Equal("+OK\r\n", await client.CommandAsync("SELECT", i.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false), "SELECT");
                        await client.SendAsync("EVAL", "while true do end", "0").ConfigureAwait(false);
                    }

                    await Task.Delay(1000, token).ConfigureAwait(false);
                    using (RespPushClient modest = await RespPushClient.ConnectAsync(h.RespPort, token).ConfigureAwait(false))
                    {
                        Check.Equal("+OK\r\n", await modest.CommandAsync("AUTH", sessions[1]).ConfigureAwait(false), "AUTH");
                        Check.Equal(":1\r\n", await modest.CommandAsync("EVAL", "return 1", "0").ConfigureAwait(false), "the other tenant's script runs");
                    }

                    foreach (RespPushClient client in greedy) Check.Equal(RespPushClient.Nothing, await client.ReadAsync(TimeSpan.FromMilliseconds(1), token).ConfigureAwait(false), "the endless scripts still hold their slots");
                }
                finally
                {
                    foreach (RespPushClient client in greedy) client.Dispose();
                }
            }
        }

        private static async Task<User> ViewerAsync(WardenScriptFixture f, string name)
        {
            User admin = await f.TenantAsync(name).ConfigureAwait(false);
            using (RespPushClient client = await f.ConnectAsync(admin).ConfigureAwait(false)) await client.CommandAsync("SELECT", "0").ConfigureAwait(false);
            User viewer = await f.Harness.UserAsync(admin.TenantId, "viewer@" + name + ".example", BuiltInRoles.Viewer, null, CancellationToken.None).ConfigureAwait(false);
            await f.SyncAsync(admin.TenantId).ConfigureAwait(false);
            return viewer;
        }

        private static string Wire(params string[] args)
        {
            StringBuilder text = new StringBuilder("*" + args.Length.ToString(CultureInfo.InvariantCulture) + "\r\n");
            foreach (string arg in args) text.Append('$').Append(Encoding.UTF8.GetByteCount(arg).ToString(CultureInfo.InvariantCulture)).Append("\r\n").Append(arg).Append("\r\n");
            return text.ToString();
        }

        private static bool Has(string? text, string part)
        {
            return text != null && text.Contains(part, StringComparison.Ordinal);
        }
    }
}
