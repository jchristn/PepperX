namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Resp;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using Test.Shared.ExternalClients;
    using Touchstone.Core;

    /// <summary>
    /// Scripts and functions through Warden (E10): a command is allowed inside a script exactly when it is allowed directly,
    /// tenants cannot reach each other through scripts, and Warden denies a script when the node did not take its rules.
    /// </summary>
    public static class WardenScriptSuite
    {
        private const string _SuiteId = "WardenScript";
        private const string _Refused = "ACL failure in script";

        // Every deliberate difference between a command sent directly by a tenant and the same command in its scripts.
        private static readonly Dictionary<string, string> _Exceptions = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "pubsub|channels", "Warden rewrites the reply, which it cannot do inside a script" },
            { "pubsub|numsub", "Warden rewrites the reply, which it cannot do inside a script" },
            { "pubsub|numpat", "Warden rewrites the reply, which it cannot do inside a script" },
            { "pubsub|shardchannels", "Warden rewrites the reply, which it cannot do inside a script" },
            { "pubsub|shardnumsub", "Warden rewrites the reply, which it cannot do inside a script" },
            { "info", "Warden answers it itself, because the node's answer describes every tenant" },
            { "pubsub|help", "goes with the other PUBSUB subcommands" }
        };

        // More of them over REST and WebSockets, where a script stays in the container of its request.
        private static readonly HashSet<string> _HttpExceptions = new HashSet<string>(StringComparer.Ordinal) { "select", "flushall" };

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden: scripts and functions",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "InsideEqualsDirect", "Every command of the catalog is allowed in a script exactly when it is allowed directly, per role and database", ct => InsideEqualsDirectAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Disabled", "Without the setting every script command is denied, for an administrator too", ct => DisabledAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "ContextOnce", "The rules are sent before the first script and again only when they changed", ct => ContextOnceAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "ContextRefused", "A node that refuses the rules gets no script, also in MULTI", ct => ContextRefusedAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "DenialsAudited", "A refusal that the script hides is audited: direct, pipelined, in MULTI, and after a hang-up", ct => DenialsAuditedAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "TenantsApart", "Two tenants with the same script, library, channel, key, and database number", ct => TenantsApartAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "CrossDatabase", "SELECT, MOVE, COPY DB, and FLUSHALL in scripts stay within the caller's rights", ct => CrossDatabaseAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Revoked", "A revoked permission applies to the next script and to a script queued before EXEC", ct => RevokedAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "PrivateCommands", "PEPPERX.SCRIPTCONTEXT and PEPPERX.SCRIPTDENIALS are denied to every caller", ct => PrivateCommandsAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "ManagementAudited", "Loading and removing scripts and libraries is audited; source only with the setting", ct => ManagementAuditedAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "PayloadSurfaces", "REST, WebSocket, and MCP deny script commands when the node does not allow them there", ct => PayloadSurfacesAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "SharedContainer", "Two database numbers that select one container do not break scripts", ct => SharedContainerAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "TenantRemoved", "Nuking a tenant removes its scripts and libraries from the node and no others", ct => TenantRemovedAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "BullMq", "BullMQ and node-redlock through Warden, and BullMQ for two tenants with one queue name", ct => BullMqAsync(ct), skipReason: ExternalToolResolver.SkipReason(ExternalToolEnum.Node, ExternalToolEnum.Npm))
                });
        }

        private static async Task InsideEqualsDirectAsync(CancellationToken ct)
        {
            // Refused hundreds of times on purpose, which would throttle the principals.
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(false, s => s.Audit.ThrottleRefusals = 0, true, s => s.Resp.Scripting.AllowOnCommandInterface = true).ConfigureAwait(false))
            {
                User admin = await f.TenantAsync("parity").ConfigureAwait(false);
                string tenant = admin.TenantId;
                List<FrontendContainer> databases = await DatabasesAsync(f, admin, 2, ct).ConfigureAwait(false);

                User viewer = await f.Harness.UserAsync(tenant, "viewer@parity.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                User editor = await f.Harness.UserAsync(tenant, "editor@parity.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false);
                User split = await f.Harness.UserAsync(tenant, "split@parity.example", BuiltInRoles.Editor, databases[0].Id, ct).ConfigureAwait(false);
                await f.AssignAsync(split, BuiltInRoles.Viewer, databases[1].Id).ConfigureAwait(false);
                await f.GrantAsync(split, "split-scripts", PermissionTypeEnum.Permit, ResourceTypeEnum.Script, OperationTypeEnum.Read, null).ConfigureAwait(false);
                User limited = await f.Harness.UserAsync(tenant, "limited@parity.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false);
                await f.GrantAsync(limited, "no-deletes", PermissionTypeEnum.Deny, ResourceTypeEnum.Object, OperationTypeEnum.Delete, null).ConfigureAwait(false);
                await f.SyncAsync(tenant).ConfigureAwait(false);

                List<string> problems = new List<string>();
                foreach (User user in new User[] { viewer, editor, split, limited, admin })
                {
                    Dictionary<string, string> headers = WardenHarness.Bearer(await f.Harness.UserTokenAsync(tenant, user.Email, ct).ConfigureAwait(false), tenant);
                    using (RespPushClient client = await f.ConnectAsync(user).ConfigureAwait(false))
                    await using (WardenWsClient ws = await f.Harness.WebsocketAsync(headers, ct).ConfigureAwait(false))
                    {
                        for (int database = 0; database < 2; database++)
                        {
                            string name = databases[database].Name;
                            await CompareAsync(client, user.Email, database, true, problems, async body =>
                            {
                                WardenRestReply rest = await f.Harness.RestAsync(HttpMethod.Post, "/v1.0/containers/" + name + "/command", headers, body, ct).ConfigureAwait(false);
                                string frame = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Command\",\"Container\":\"" + name + "\",\"Body\":" + body + "}", ct).ConfigureAwait(false);
                                return new string[] { rest.Status + " " + rest.Body, frame };
                            }).ConfigureAwait(false);
                        }
                    }
                }

                using (RespPushClient system = await f.ConnectAsync(await f.Harness.AdminTokenAsync(ct).ConfigureAwait(false)).ConfigureAwait(false))
                {
                    await CompareAsync(system, "system administrator", 0, false, problems, null).ConfigureAwait(false);
                }

                Check.Equal(0, problems.Count, "inside equals direct:\n" + String.Join('\n', problems));
            }
        }

        private static async Task CompareAsync(RespPushClient client, string who, int database, bool tenant, List<string> problems, Func<string, Task<string[]>>? http)
        {
            int allowed = 0;
            int denied = 0;
            string number = database.ToString(CultureInfo.InvariantCulture);
            foreach (RespCommandSpec spec in DataTypeCommandCatalog.AllWithSubcommands)
            {
                if (spec.HasFlag("noscript")) continue;

                // The name of a group, such as OBJECT, is not a command by itself; its subcommands are in the list too.
                if (spec.Subcommands.Count > 0) continue;

                // The PepperX commands cannot run in a script for anyone; PrivateCommands covers two of them.
                if (spec.Name.StartsWith("pepperx.", StringComparison.Ordinal)) continue;
                List<string> args = new List<string>(spec.Name.Split('|'));

                // Arguments are only as many as needed to get past the arity check; "1" also ends a blocking wait.
                while (args.Count < Math.Abs(spec.Arity)) args.Add("1");
                if (spec.Name == "select") args[1] = number;
                string selected = await client.CommandAsync("SELECT", number).ConfigureAwait(false);
                Check.Equal("+OK\r\n", selected, who + " selects " + number);
                string direct = await client.CommandAsync(args.ToArray()).ConfigureAwait(false);
                await client.CommandAsync("SELECT", number).ConfigureAwait(false);
                List<string> eval = new List<string> { "EVAL", "return redis.pcall(unpack(ARGV))", "0" };
                eval.AddRange(args);
                string inside = await client.CommandAsync(eval.ToArray()).ConfigureAwait(false);
                if (direct == RespPushClient.Nothing || inside == RespPushClient.Nothing || inside.StartsWith("-NOPERM", StringComparison.Ordinal))
                {
                    problems.Add(who + " db" + number + " " + spec.Name + ": no usable answer, direct " + direct.Trim() + ", inside " + inside.Trim());
                    continue;
                }

                bool directly = !direct.StartsWith("-NOPERM", StringComparison.Ordinal);
                bool within = !inside.Contains(_Refused, StringComparison.Ordinal);
                if (http != null)
                {
                    // The same script over REST and then over a WebSocket.
                    foreach (string answer in await http("{\"Command\":\"EVAL\",\"Arguments\":" + JsonSerializer.Serialize(eval.GetRange(1, eval.Count - 1)) + "}").ConfigureAwait(false))
                    {
                        bool there = !answer.Contains(_Refused, StringComparison.Ordinal);
                        bool expected = within && !_HttpExceptions.Contains(spec.Name);
                        if (there != expected || answer.Contains("not permitted", StringComparison.Ordinal) || answer.Contains("not available", StringComparison.Ordinal)) problems.Add(who + " db" + number + " " + spec.Name + " over HTTP: RESP " + inside.Trim() + ", there " + answer);
                    }
                }

                if (tenant && _Exceptions.ContainsKey(spec.Name))
                {
                    if (within) problems.Add(who + " db" + number + " " + spec.Name + ": a documented exception is allowed inside");
                    continue;
                }

                if (within) allowed++;
                else denied++;
                if (directly != within) problems.Add(who + " db" + number + " " + spec.Name + ": direct " + direct.Trim() + ", inside " + inside.Trim());
            }

            Check.True(allowed > 50, who + " may run something: " + allowed);
            if (tenant) Check.True(denied > 0, who + " may not run everything");
        }

        private static async Task DisabledAsync(CancellationToken ct)
        {
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(true, s => s.Scripting.Enabled = false).ConfigureAwait(false))
            {
                User admin = await f.TenantAsync("off").ConfigureAwait(false);
                using (RespPushClient tenant = await f.ConnectAsync(admin).ConfigureAwait(false))
                using (RespPushClient system = await f.ConnectAsync(await f.Harness.AdminTokenAsync(ct).ConfigureAwait(false)).ConfigureAwait(false))
                {
                    foreach (string line in new string[] { "EVAL x 0", "EVAL_RO x 0", "EVALSHA x 0", "EVALSHA_RO x 0", "FCALL f 0", "FCALL_RO f 0", "SCRIPT LOAD x", "SCRIPT EXISTS x", "SCRIPT FLUSH", "SCRIPT KILL", "FUNCTION LOAD x", "FUNCTION LIST", "FUNCTION FLUSH", "FUNCTION KILL", "FUNCTION STATS", "FUNCTION DUMP", "FUNCTION RESTORE x", "FUNCTION DELETE x" })
                    {
                        Denied(await tenant.CommandAsync(line.Split(' ')).ConfigureAwait(false), "tenant: " + line);
                        Denied(await system.CommandAsync(line.Split(' ')).ConfigureAwait(false), "system: " + line);
                    }
                }

                Check.Equal(0, f.Fake.Count("EVAL") + f.Fake.Count("FCALL") + f.Fake.Count("SCRIPT ") + f.Fake.Count("FUNCTION "), "nothing reached the node");
                Check.Equal(0, f.Fake.Contexts.Count, "no rules either");
            }
        }

        private static async Task ContextOnceAsync(CancellationToken ct)
        {
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(true).ConfigureAwait(false))
            {
                User admin = await f.TenantAsync("once").ConfigureAwait(false);
                await f.Harness.Server.Namespace!.Database.AuthzVersions.IncrementAsync(admin.TenantId, ct).ConfigureAwait(false);
                using (RespPushClient client = await f.ConnectAsync(admin).ConfigureAwait(false))
                {
                    Check.Equal("+OK\r\n", await client.CommandAsync("SET", "k", "v").ConfigureAwait(false), "SET");
                    Check.Equal(0, f.Fake.Contexts.Count, "no rules without a script");
                    for (int i = 0; i < 3; i++) Check.Equal("+OK\r\n", await client.CommandAsync("EVAL", "return 1", "0").ConfigureAwait(false), "EVAL");
                    for (int i = 0; i < 50; i++) await client.SendAsync("EVAL", "return 1", "0").ConfigureAwait(false);
                    for (int i = 0; i < 50; i++) Check.Equal("+OK\r\n", await client.ReadAsync().ConfigureAwait(false), "pipelined EVAL");
                    Check.Equal(1, f.Fake.Contexts.Count, "sent once");

                    string json = Last(f);
                    using (JsonDocument document = JsonDocument.Parse(json))
                    {
                        JsonElement root = document.RootElement;
                        Check.Equal("t:" + admin.TenantId, root.GetProperty("Scope").GetString(), "scope");
                        Check.Equal(5000, root.GetProperty("MaxDurationMs").GetInt32(), "duration");
                        Check.Equal(4, root.GetProperty("MaxConcurrent").GetInt32(), "concurrent");
                        Check.False(root.GetProperty("AllowCrossDatabase").GetBoolean(), "cross database");
                        Check.False(root.GetProperty("AllowLog").GetBoolean(), "log");
                        Check.Equal(1, root.GetProperty("Containers").GetArrayLength(), "only the container that exists; none created");
                    }

                    // The same rules after an unrelated change are not sent again; changed rules are.
                    await f.SyncAsync(admin.TenantId).ConfigureAwait(false);
                    await client.CommandAsync("EVAL", "return 1", "0").ConfigureAwait(false);
                    Check.Equal(1, f.Fake.Contexts.Count, "the same rules are not sent again");
                    User editor = await f.Harness.UserAsync(admin.TenantId, "editor@once.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false);
                    using (RespPushClient second = await f.ConnectAsync(editor).ConfigureAwait(false))
                    {
                        await second.CommandAsync("EVAL", "return 1", "0").ConfigureAwait(false);
                        string before = Last(f);
                        await f.GrantAsync(editor, "no-deletes", PermissionTypeEnum.Deny, ResourceTypeEnum.Object, OperationTypeEnum.Delete, null).ConfigureAwait(false);
                        await f.SyncAsync(admin.TenantId).ConfigureAwait(false);
                        await second.CommandAsync("EVAL", "return 1", "0").ConfigureAwait(false);
                        Check.True(before.Contains("\"del\"", StringComparison.Ordinal), "DEL was allowed");
                        Check.False(Last(f).Contains("\"del\"", StringComparison.Ordinal), "DEL is not allowed any more");
                        Check.Equal(3, f.Fake.Contexts.Count, "changed rules are sent");
                    }

                    // A container selected by name joins the list, and RESET forgets everything.
                    Check.Equal("+OK\r\n", await client.CommandAsync("PEPPERX.SELECT", "named").ConfigureAwait(false), "select by name");
                    await client.CommandAsync("EVAL", "return 1", "0").ConfigureAwait(false);
                    Check.Equal(4, f.Fake.Contexts.Count, "a container without a number");
                    await client.CommandAsync("RESET").ConfigureAwait(false);
                    Check.Equal("+OK\r\n", await client.CommandAsync("AUTH", await f.Harness.UserTokenAsync(admin.TenantId, admin.Email, ct).ConfigureAwait(false)).ConfigureAwait(false), "AUTH after RESET");
                    await client.CommandAsync("EVAL", "return 1", "0").ConfigureAwait(false);
                    Check.Equal(5, f.Fake.Contexts.Count, "sent again after RESET");
                }
            }
        }

        private static async Task ContextRefusedAsync(CancellationToken ct)
        {
            foreach (string answer in new string[] { "-ERR invalid script context: test\r\n", "+QUEUED\r\n", "$-1\r\n", "-ERR unknown command\r\n" })
            {
                await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(true).ConfigureAwait(false))
                {
                    User admin = await f.TenantAsync("refused").ConfigureAwait(false);
                    using (RespPushClient client = await f.ConnectAsync(admin).ConfigureAwait(false))
                    {
                        // Rules the node took earlier must not be used once it refuses newer ones.
                        Check.Equal("+OK\r\n", await client.CommandAsync("EVAL", "return 1", "0").ConfigureAwait(false), "before");
                        f.Fake.ContextReply = answer;
                        Check.Equal("+OK\r\n", await client.CommandAsync("PEPPERX.SELECT", "other").ConfigureAwait(false), "new rules needed");
                        Denied(await client.CommandAsync("EVAL", "return 1", "0").ConfigureAwait(false), "EVAL after " + answer.Trim());
                        Denied(await client.CommandAsync("SCRIPT", "LOAD", "return 1").ConfigureAwait(false), "SCRIPT LOAD after " + answer.Trim());
                        Check.Equal("+OK\r\n", await client.CommandAsync("SET", "k", "v").ConfigureAwait(false), "other commands go on");
                        Check.Equal("+OK\r\n", await client.CommandAsync("MULTI").ConfigureAwait(false), "MULTI");
                        Denied(await client.CommandAsync("EVAL", "return 1", "0").ConfigureAwait(false), "EVAL in MULTI");
                        Check.True((await client.CommandAsync("EXEC").ConfigureAwait(false)).StartsWith("-EXECABORT", StringComparison.Ordinal), "EXEC");
                        Check.Equal(1, f.Fake.Count("EVAL"), "only the first script reached the node");
                        Check.Equal(0, f.Fake.Count("SCRIPT "), "no SCRIPT LOAD either");
                        f.Fake.ContextReply = "+OK\r\n";
                        Check.Equal("+OK\r\n", await client.CommandAsync("EVAL", "return 1", "0").ConfigureAwait(false), "works again");
                    }

                    await f.AuditAsync(admin.TenantId, AuditEventTypeEnum.AuthorizationDenied, r => (r.DenialReason ?? String.Empty).Contains("did not confirm", StringComparison.Ordinal), "a script denied without rules").ConfigureAwait(false);
                }
            }
        }

        private static async Task DenialsAuditedAsync(CancellationToken ct)
        {
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(false).ConfigureAwait(false))
            {
                User admin = await f.TenantAsync("denials").ConfigureAwait(false);
                await DatabasesAsync(f, admin, 1, ct).ConfigureAwait(false);
                User viewer = await f.Harness.UserAsync(admin.TenantId, "viewer@denials.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                User limited = await f.Harness.UserAsync(admin.TenantId, "limited@denials.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false);
                await f.GrantAsync(limited, "no-deletes", PermissionTypeEnum.Deny, ResourceTypeEnum.Object, OperationTypeEnum.Delete, null).ConfigureAwait(false);
                await f.SyncAsync(admin.TenantId).ConfigureAwait(false);
                using (RespPushClient client = await f.ConnectAsync(viewer).ConfigureAwait(false))
                {
                    string direct = "redis.pcall('set', KEYS[1], ARGV[1]) return 'fine'";
                    Check.Equal("$4\r\nfine\r\n", await client.CommandAsync("EVAL", direct, "1", "secret-key", "secret-value").ConfigureAwait(false), "hidden from the caller");
                    AuditRecord record = await HiddenAsync(f, viewer, direct).ConfigureAwait(false);
                    Check.False(JsonSerializer.Serialize(record).Contains("secret-", StringComparison.Ordinal), "no keys or arguments in the audit");

                    string piped = "redis.pcall('set', 'a', 1) return 'piped'";
                    for (int i = 0; i < 20; i++)
                    {
                        await client.SendAsync("EVAL", piped, "0").ConfigureAwait(false);
                        await client.SendAsync("PING").ConfigureAwait(false);
                    }

                    for (int i = 0; i < 20; i++)
                    {
                        Check.Equal("$5\r\npiped\r\n", await client.ReadAsync().ConfigureAwait(false), "reply " + i);
                        Check.Equal("+PONG\r\n", await client.ReadAsync().ConfigureAwait(false), "replies stay in order " + i);
                    }

                    await HiddenAsync(f, viewer, piped).ConfigureAwait(false);

                    // New rules drop what the node has not reported, so the report is fetched first.
                    string before = "redis.pcall('flushdb') return 'before'";
                    await client.SendAsync("EVAL", before, "0").ConfigureAwait(false);
                    await f.GrantAsync(viewer, "more", PermissionTypeEnum.Permit, ResourceTypeEnum.Object, OperationTypeEnum.Update, null).ConfigureAwait(false);
                    await f.SyncAsync(admin.TenantId).ConfigureAwait(false);
                    await client.SendAsync("EVAL", "return 1", "0").ConfigureAwait(false);
                    Check.Equal("$6\r\nbefore\r\n", await client.ReadAsync().ConfigureAwait(false), "before the change");
                    Check.Equal(":1\r\n", await client.ReadAsync().ConfigureAwait(false), "after the change");
                    await HiddenAsync(f, viewer, before).ConfigureAwait(false);
                }

                // A transaction needs Object:Update, which a viewer does not have.
                using (RespPushClient client = await f.ConnectAsync(limited).ConfigureAwait(false))
                {
                    string queued = "redis.pcall('del', 'a') return 'queued'";
                    Check.Equal("+OK\r\n", await client.CommandAsync("MULTI").ConfigureAwait(false), "MULTI");
                    Check.Equal("+QUEUED\r\n", await client.CommandAsync("EVAL", queued, "0").ConfigureAwait(false), "queued");
                    Check.Equal("+QUEUED\r\n", await client.CommandAsync("GET", "a").ConfigureAwait(false), "queued GET");
                    Check.Equal("*2\r\n$6\r\nqueued\r\n$-1\r\n", await client.CommandAsync("EXEC").ConfigureAwait(false), "EXEC shows nothing of the rules");
                    await HiddenAsync(f, limited, queued).ConfigureAwait(false);
                }

                string slow = "local n = 0 for i = 1, 3000000 do n = n + 1 end redis.pcall('flushdb') return 'slow'";
                using (RespPushClient gone = await f.ConnectAsync(viewer).ConfigureAwait(false))
                {
                    await gone.SendAsync("EVAL", slow, "0").ConfigureAwait(false);
                }

                await HiddenAsync(f, viewer, slow).ConfigureAwait(false);
            }
        }

        private static async Task TenantsApartAsync(CancellationToken ct)
        {
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(false).ConfigureAwait(false))
            {
                User a = await f.TenantAsync("red").ConfigureAwait(false);
                User b = await f.TenantAsync("blue").ConfigureAwait(false);
                string backend = (await DatabasesAsync(f, a, 1, ct).ConfigureAwait(false))[0].BackendName;
                string other = (await DatabasesAsync(f, b, 1, ct).ConfigureAwait(false))[0].BackendName;
                List<string> seen = new List<string>();
                using (RespPushClient ca = await f.ConnectAsync(a).ConfigureAwait(false))
                using (RespPushClient cb = await f.ConnectAsync(b).ConfigureAwait(false))
                using (RespPushClient la = await f.ConnectAsync(a).ConfigureAwait(false))
                using (RespPushClient lb = await f.ConnectAsync(b).ConfigureAwait(false))
                {
                    // Keys and database numbers.
                    const string write = "redis.call('select', 0) return redis.call('set', KEYS[1], ARGV[1])";
                    Check.Equal("+OK\r\n", await ca.CommandAsync("EVAL", write, "1", "k", "red").ConfigureAwait(false), "red writes");
                    Check.Equal("+OK\r\n", await cb.CommandAsync("EVAL", write, "1", "k", "blue").ConfigureAwait(false), "blue writes");
                    Check.Equal("$3\r\nred\r\n", await ca.CommandAsync("EVAL", "return redis.call('get', 'k')", "0").ConfigureAwait(false), "red reads");
                    Check.Equal("$4\r\nblue\r\n", await cb.CommandAsync("GET", "k").ConfigureAwait(false), "blue reads");

                    // Cached scripts.
                    const string secret = "return 'from red'";
                    string sha = Sha(secret);
                    Check.True((await ca.CommandAsync("SCRIPT", "LOAD", secret).ConfigureAwait(false)).Contains(sha, StringComparison.Ordinal), "red loads");
                    Check.Equal("*1\r\n:0\r\n", await cb.CommandAsync("SCRIPT", "EXISTS", sha).ConfigureAwait(false), "blue does not see it");
                    Check.True((await cb.CommandAsync("EVALSHA", sha, "0").ConfigureAwait(false)).StartsWith("-NOSCRIPT", StringComparison.Ordinal), "nor run it");
                    Check.Equal("+OK\r\n", await cb.CommandAsync("SCRIPT", "FLUSH").ConfigureAwait(false), "blue flushes");
                    Check.Equal("$8\r\nfrom red\r\n", await ca.CommandAsync("EVALSHA", sha, "0").ConfigureAwait(false), "red's script is still there");

                    // Libraries with one name.
                    Check.Equal("$3\r\nlib\r\n", await ca.CommandAsync("FUNCTION", "LOAD", Library("red")).ConfigureAwait(false), "red's library");
                    Check.Equal("*0\r\n", await cb.CommandAsync("FUNCTION", "LIST").ConfigureAwait(false), "blue sees none");
                    Check.True((await cb.CommandAsync("FCALL", "who", "0").ConfigureAwait(false)).StartsWith("-ERR Function not found", StringComparison.Ordinal), "nor calls it");
                    Check.Equal("$3\r\nlib\r\n", await cb.CommandAsync("FUNCTION", "LOAD", Library("blue")).ConfigureAwait(false), "blue's library");
                    Check.Equal("$3\r\nred\r\n", await ca.CommandAsync("FCALL", "who", "0").ConfigureAwait(false), "red's function");
                    Check.Equal("$4\r\nblue\r\n", await cb.CommandAsync("FCALL", "who", "0").ConfigureAwait(false), "blue's function");
                    Check.Equal("+OK\r\n", await cb.CommandAsync("FUNCTION", "FLUSH").ConfigureAwait(false), "blue flushes its libraries");
                    Check.Equal("$3\r\nred\r\n", await ca.CommandAsync("FCALL", "who", "0").ConfigureAwait(false), "red's library is still there");
                    seen.Add(await ca.CommandAsync("FUNCTION", "LIST", "WITHCODE").ConfigureAwait(false));
                    seen.Add(await ca.CommandAsync("FUNCTION", "STATS").ConfigureAwait(false));

                    // Channels.
                    await la.CommandAsync("SUBSCRIBE", "news").ConfigureAwait(false);
                    await lb.CommandAsync("SUBSCRIBE", "news").ConfigureAwait(false);
                    Check.Equal(":1\r\n", await ca.CommandAsync("EVAL", "return redis.call('publish', 'news', 'hello')", "0").ConfigureAwait(false), "one receiver");
                    Check.Equal("*3\r\n$7\r\nmessage\r\n$4\r\nnews\r\n$5\r\nhello\r\n", await la.ReadAsync().ConfigureAwait(false), "red receives it under its own name");
                    Check.Equal(0, (await lb.DrainAsync(TimeSpan.FromMilliseconds(300)).ConfigureAwait(false)).Count, "blue receives nothing");

                    // Killing.
                    await ca.SendAsync("EVAL", "local i = 0 while true do i = i + 1 end", "0").ConfigureAwait(false);
                    await Task.Delay(500, ct).ConfigureAwait(false);
                    Check.True((await cb.CommandAsync("SCRIPT", "KILL").ConfigureAwait(false)).StartsWith("-NOTBUSY", StringComparison.Ordinal), "blue cannot kill red's script");
                    Check.True((await cb.CommandAsync("FUNCTION", "KILL").ConfigureAwait(false)).StartsWith("-NOTBUSY", StringComparison.Ordinal), "nor with FUNCTION KILL");
                    seen.Add(await cb.CommandAsync("FUNCTION", "STATS").ConfigureAwait(false));
                    Check.False(seen[seen.Count - 1].Contains("while", StringComparison.Ordinal), "nor see it");
                    string ended = await ca.ReadAsync().ConfigureAwait(false);
                    Check.True(ended.StartsWith("-ERR", StringComparison.Ordinal), "Warden's time limit ends it: " + ended);
                    seen.Add(ended);

                    // Nothing a script can get at names the node's containers.
                    foreach (string body in new string[]
                    {
                        "return redis.call('select', 9)", "return redis.call('select', 99)", "return redis.call('get')", "return redis.call('lpush', 'k', 1)",
                        "return redis.call('flushall')", "return redis.call('info')", "return redis.call('move', 'k', 1)", "return redis.call('pepperx.select', 'x')", "syntax error here",
                        "return redis.call('client', 'info')", "return redis.call('object', 'encoding', 'k')", "return redis.call('command', 'getkeys', 'get', 'x')", "error('x')"
                    }) seen.Add(await ca.CommandAsync("EVAL", body, "0").ConfigureAwait(false));
                }

                foreach (string reply in seen)
                {
                    Check.False(reply.Contains(backend, StringComparison.Ordinal) || reply.Contains(other, StringComparison.Ordinal) || reply.Contains(a.TenantId, StringComparison.Ordinal) || reply.Contains(b.TenantId, StringComparison.Ordinal), "no name of the node's: " + reply);
                }
            }
        }

        private static async Task CrossDatabaseAsync(CancellationToken ct)
        {
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(false).ConfigureAwait(false))
            {
                User admin = await f.TenantAsync("cross").ConfigureAwait(false);
                User victim = await f.TenantAsync("victim").ConfigureAwait(false);
                List<FrontendContainer> databases = await DatabasesAsync(f, admin, 3, ct).ConfigureAwait(false);
                await DatabasesAsync(f, victim, 3, ct).ConfigureAwait(false);
                User one = await f.Harness.UserAsync(admin.TenantId, "one@cross.example", BuiltInRoles.Editor, databases[0].Id, ct).ConfigureAwait(false);
                await f.AssignAsync(one, BuiltInRoles.Viewer, databases[1].Id).ConfigureAwait(false);
                await f.GrantAsync(one, "one-scripts", PermissionTypeEnum.Permit, ResourceTypeEnum.Script, OperationTypeEnum.Read, null).ConfigureAwait(false);
                await f.SyncAsync(admin.TenantId).ConfigureAwait(false);
                using (RespPushClient owner = await f.ConnectAsync(admin).ConfigureAwait(false))
                using (RespPushClient foreign = await f.ConnectAsync(victim).ConfigureAwait(false))
                using (RespPushClient client = await f.ConnectAsync(one).ConfigureAwait(false))
                {
                    foreach (RespPushClient c in new RespPushClient[] { owner, foreign })
                    {
                        for (int i = 0; i < 3; i++)
                        {
                            await c.CommandAsync("SELECT", i.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                            Check.Equal("+OK\r\n", await c.CommandAsync("SET", "k" + i, "v" + i).ConfigureAwait(false), "seed " + i);
                        }
                    }

                    Check.Equal("$2\r\nv1\r\n", await client.CommandAsync("EVAL", "redis.call('select', 1) return redis.call('get', 'k1')", "0").ConfigureAwait(false), "reads where it may read");
                    foreach (string body in new string[]
                    {
                        "redis.call('select', 1) return redis.call('set', 'x', 1)",
                        "redis.call('select', 2) return redis.call('get', 'k2')",
                        "return redis.call('move', 'k0', 1)",
                        "return redis.call('copy', 'k0', 'x', 'DB', 1)",
                        "return redis.call('copy', 'k0', 'x', 'db', 2)",
                        "return redis.call('flushall')"
                    })
                    {
                        string reply = await client.CommandAsync("EVAL", body, "0").ConfigureAwait(false);
                        Check.True(reply.Contains(_Refused, StringComparison.Ordinal), body + " gave " + reply);
                    }

                    Check.Equal(":1\r\n", await client.CommandAsync("EVAL", "return redis.call('copy', 'k0', 'x')", "0").ConfigureAwait(false), "COPY in one database");
                    string everything = await owner.CommandAsync("EVAL", "return redis.call('flushall')", "0").ConfigureAwait(false);
                    string directly = await owner.CommandAsync("FLUSHALL").ConfigureAwait(false);
                    Check.Equal(directly.StartsWith("-NOPERM", StringComparison.Ordinal), everything.Contains(_Refused, StringComparison.Ordinal), "FLUSHALL of a tenant administrator: direct " + directly + " inside " + everything);
                    for (int i = 0; i < 3; i++)
                    {
                        await foreign.CommandAsync("SELECT", i.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                        Check.Equal("$2\r\nv" + i + "\r\n", await foreign.CommandAsync("GET", "k" + i).ConfigureAwait(false), "the other tenant keeps database " + i);
                    }
                }
            }
        }

        private static async Task RevokedAsync(CancellationToken ct)
        {
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(false).ConfigureAwait(false))
            {
                User admin = await f.TenantAsync("revoked").ConfigureAwait(false);
                await DatabasesAsync(f, admin, 1, ct).ConfigureAwait(false);
                User user = await f.Harness.UserAsync(admin.TenantId, "user@revoked.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false);
                const string body = "return redis.pcall('del', 'k')";
                using (RespPushClient client = await f.ConnectAsync(user).ConfigureAwait(false))
                using (RespPushClient queued = await f.ConnectAsync(user).ConfigureAwait(false))
                {
                    Check.Equal(":0\r\n", await client.CommandAsync("EVAL", body, "0").ConfigureAwait(false), "allowed");
                    Check.Equal("+OK\r\n", await queued.CommandAsync("MULTI").ConfigureAwait(false), "MULTI");
                    Check.Equal("+QUEUED\r\n", await queued.CommandAsync("EVAL", body, "0").ConfigureAwait(false), "queued while allowed");
                    await f.GrantAsync(user, "no-deletes", PermissionTypeEnum.Deny, ResourceTypeEnum.Object, OperationTypeEnum.Delete, null).ConfigureAwait(false);
                    await f.SyncAsync(admin.TenantId).ConfigureAwait(false);
                    Check.True((await client.CommandAsync("EVAL", body, "0").ConfigureAwait(false)).Contains(_Refused, StringComparison.Ordinal), "refused in the next script");
                    string exec = await queued.CommandAsync("EXEC").ConfigureAwait(false);
                    Check.True(exec.StartsWith("*1\r\n", StringComparison.Ordinal) && exec.Contains(_Refused, StringComparison.Ordinal), "refused in the queued script: " + exec);
                    await HiddenAsync(f, user, body).ConfigureAwait(false);

                    // Losing the right to run scripts at all, between MULTI and EXEC.
                    Check.Equal("+OK\r\n", await queued.CommandAsync("MULTI").ConfigureAwait(false), "MULTI again");
                    Check.Equal("+QUEUED\r\n", await queued.CommandAsync("SET", "marker", "1").ConfigureAwait(false), "queued SET");
                    Check.Equal("+QUEUED\r\n", await queued.CommandAsync("EVAL", "return 1", "0").ConfigureAwait(false), "queued EVAL");
                    await f.GrantAsync(user, "no-scripts", PermissionTypeEnum.Deny, ResourceTypeEnum.Script, OperationTypeEnum.Read, null).ConfigureAwait(false);
                    await f.SyncAsync(admin.TenantId).ConfigureAwait(false);
                    exec = await queued.CommandAsync("EXEC").ConfigureAwait(false);
                    Check.True(exec.StartsWith("-EXECABORT", StringComparison.Ordinal), "the transaction is aborted: " + exec);
                    Check.Equal("$-1\r\n", await queued.CommandAsync("GET", "marker").ConfigureAwait(false), "none of it ran");
                    Denied(await client.CommandAsync("EVAL", "return 1", "0").ConfigureAwait(false), "no scripts any more");
                    Check.Equal("+OK\r\n", await queued.CommandAsync("SET", "marker", "2").ConfigureAwait(false), "the connection goes on");
                }
            }
        }

        private static async Task PrivateCommandsAsync(CancellationToken ct)
        {
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(true).ConfigureAwait(false))
            {
                User admin = await f.TenantAsync("private").ConfigureAwait(false);
                string token = await f.Harness.AdminTokenAsync(ct).ConfigureAwait(false);
                using (RespPushClient tenant = await f.ConnectAsync(admin).ConfigureAwait(false))
                using (RespPushClient system = await f.ConnectAsync(token).ConfigureAwait(false))
                {
                    const string open = "{\"Scope\":\"\",\"CommandSets\":[[\"get\"]],\"AnyDatabase\":0}";
                    foreach (RespPushClient client in new RespPushClient[] { tenant, system })
                    {
                        Denied(await client.CommandAsync("PEPPERX.SCRIPTCONTEXT", open).ConfigureAwait(false), "context");
                        Denied(await client.CommandAsync("pepperx.ScriptDenials").ConfigureAwait(false), "denials");
                        Check.Equal("+OK\r\n", await client.CommandAsync("MULTI").ConfigureAwait(false), "MULTI");
                        Denied(await client.CommandAsync("PEPPERX.SCRIPTCONTEXT", open).ConfigureAwait(false), "context in MULTI");
                        Check.True((await client.CommandAsync("EXEC").ConfigureAwait(false)).StartsWith("-EXECABORT", StringComparison.Ordinal), "EXEC");
                        Denied(await client.CommandAsync("SCRIPT", "DEBUG", "YES").ConfigureAwait(false), "SCRIPT DEBUG");
                    }
                }

                Check.Equal(0, f.Fake.Contexts.Count, "the node got no context");
                Check.Equal(0, f.Fake.Count("PEPPERX.SCRIPTDENIALS"), "nor the question");
            }
        }

        private static async Task ManagementAuditedAsync(CancellationToken ct)
        {
            foreach (bool source in new bool[] { false, true })
            {
                await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(false, s => s.Scripting.AuditFunctionSource = source).ConfigureAwait(false))
                {
                    User admin = await f.TenantAsync("managed").ConfigureAwait(false);
                    User viewer = await f.Harness.UserAsync(admin.TenantId, "viewer@managed.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                    using (RespPushClient client = await f.ConnectAsync(admin).ConfigureAwait(false))
                    using (RespPushClient reader = await f.ConnectAsync(viewer).ConfigureAwait(false))
                    {
                        const string body = "return 'in the audit?'";
                        await client.CommandAsync("SCRIPT", "LOAD", body).ConfigureAwait(false);
                        Check.Equal("$3\r\nlib\r\n", await client.CommandAsync("FUNCTION", "LOAD", Library("audited")).ConfigureAwait(false), "FUNCTION LOAD");
                        Denied(await reader.CommandAsync("FUNCTION", "LOAD", Library("viewer")).ConfigureAwait(false), "a viewer loads nothing");
                        Denied(await reader.CommandAsync("SCRIPT", "FLUSH").ConfigureAwait(false), "a viewer flushes nothing");
                        Check.Equal("+OK\r\n", await client.CommandAsync("FUNCTION", "DELETE", "lib").ConfigureAwait(false), "FUNCTION DELETE");
                        Check.Equal("+OK\r\n", await client.CommandAsync("SCRIPT", "FLUSH").ConfigureAwait(false), "SCRIPT FLUSH");

                        AuditRecord script = await f.AuditAsync(admin.TenantId, AuditEventTypeEnum.ScriptManaged, r => (r.StatusDescription ?? String.Empty).Contains(Sha(body), StringComparison.Ordinal), "SCRIPT LOAD with its SHA-1").ConfigureAwait(false);
                        Check.False(JsonSerializer.Serialize(script).Contains("in the audit?", StringComparison.Ordinal), "no script source");
                        await f.AuditAsync(admin.TenantId, AuditEventTypeEnum.ScriptManaged, r => r.RequestType?.Contains("function", StringComparison.OrdinalIgnoreCase) == true && (r.StatusDescription ?? String.Empty).Contains("lib", StringComparison.Ordinal), "FUNCTION commands with the library").ConfigureAwait(false);
                        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
                        List<AuditRecord> records = await f.RecordsAsync(admin.TenantId, AuditEventTypeEnum.ScriptManaged).ConfigureAwait(false);
                        while (records.Count < 4 && DateTime.UtcNow < deadline)
                        {
                            await Task.Delay(50, ct).ConfigureAwait(false);
                            records = await f.RecordsAsync(admin.TenantId, AuditEventTypeEnum.ScriptManaged).ConfigureAwait(false);
                        }

                        Check.Equal(4, records.Count, "one record per command");
                        int details = 0;
                        foreach (AuditRecord record in records)
                        {
                            if (record.Details == null) continue;
                            details++;
                            Check.True(record.Details.Contains("return 'audited'", StringComparison.Ordinal), "the library's source");
                        }

                        Check.Equal(source ? 1 : 0, details, "source only with the setting");
                    }
                }
            }
        }

        private static async Task PayloadSurfacesAsync(CancellationToken ct)
        {
            // Refused hundreds of times on purpose, which would throttle the principals.
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(false, s => s.Audit.ThrottleRefusals = 0, true).ConfigureAwait(false))
            {
                User admin = await f.TenantAsync("payload").ConfigureAwait(false);
                CredentialSecret secret = await f.Harness.CredentialAsync(admin.TenantId, "robot@payload.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                Dictionary<string, string> headers = WardenHarness.Headers(secret);
                Check.Equal(201, (await f.Harness.RestAsync(HttpMethod.Put, "/v1.0/containers", headers, "{\"Name\":\"open\"}", ct).ConfigureAwait(false)).Status, "container");
                WardenMcpHttpClient mcp = f.Harness.Mcp(headers);
                Check.Equal(200, (await mcp.InitializeAsync(ct).ConfigureAwait(false)).Status, "MCP");
                await using (WardenWsClient ws = await f.Harness.WebsocketAsync(headers, ct).ConfigureAwait(false))
                {
                    List<string> names = new List<string>(OperationScopeMap.DeniedRespCommands);
                    foreach (string name in names)
                    {
                        string[] words = name.ToUpperInvariant().Split('|');
                        string args = words.Length > 1 ? "\"" + words[1] + "\",\"return 1\"" : "\"return 1\",\"0\"";
                        string command = "\"Command\":\"" + words[0] + "\",\"Arguments\":[" + args + "]";
                        WardenRestReply reply = await f.Harness.RestAsync(HttpMethod.Post, "/v1.0/containers/open/command?key=k", headers, "{" + command + "}", ct).ConfigureAwait(false);
                        Check.Equal(403, reply.Status, "REST " + name + ": " + reply);
                        reply = await f.Harness.RestAsync(HttpMethod.Post, "/v1.0/containers/open/transaction", headers, "{\"Commands\":[{\"Key\":\"k\"," + command + "}]}", ct).ConfigureAwait(false);
                        Check.Equal(403, reply.Status, "REST transaction " + name + ": " + reply);
                        string frame = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Command\",\"Container\":\"open\",\"Key\":\"k\",\"Body\":{" + command + "}}", ct).ConfigureAwait(false);
                        Check.True(frame.Contains("403", StringComparison.Ordinal), "WebSocket " + name + ": " + frame);
                        frame = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Transaction\",\"Container\":\"open\",\"Body\":{\"Commands\":[{\"Key\":\"k\"," + command + "}]}}", ct).ConfigureAwait(false);
                        Check.True(frame.Contains("403", StringComparison.Ordinal), "WebSocket transaction " + name + ": " + frame);
                        string tool = "{\"container\":\"open\",\"key\":\"k\",\"command\":\"" + words[0] + "\",\"arguments\":[" + args + "]}";
                        Check.True(WardenMcpHttpClient.Failed(await mcp.CallAsync("pepperx_command", tool, ct).ConfigureAwait(false)), "MCP " + name);
                        tool = "{\"container\":\"open\",\"commands\":[{\"key\":\"k\",\"command\":\"" + words[0] + "\",\"arguments\":[" + args + "]}]}";
                        Check.True(WardenMcpHttpClient.Failed(await mcp.CallAsync("pepperx_transaction", tool, ct).ConfigureAwait(false)), "MCP transaction " + name);
                    }

                    // The same calls with an ordinary command work, so the refusals above are about the command.
                    WardenRestReply good = await f.Harness.RestAsync(HttpMethod.Post, "/v1.0/containers/open/command?key=k", headers, "{\"Command\":\"SET\",\"Arguments\":[\"v\"]}", ct).ConfigureAwait(false);
                    Check.Equal(200, good.Status, "REST SET: " + good);
                    good = await mcp.CallAsync("pepperx_command", "{\"container\":\"open\",\"key\":\"k\",\"command\":\"GET\",\"arguments\":[]}", ct).ConfigureAwait(false);
                    Check.False(WardenMcpHttpClient.Failed(good), "MCP GET: " + good);
                    string ok = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Command\",\"Container\":\"open\",\"Key\":\"k\",\"Body\":{\"Command\":\"GET\",\"Arguments\":[]}}", ct).ConfigureAwait(false);
                    Check.False(ok.Contains("403", StringComparison.Ordinal), "WebSocket GET: " + ok);
                }
            }
        }

        private static async Task SharedContainerAsync(CancellationToken ct)
        {
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(false).ConfigureAwait(false))
            {
                User admin = await f.TenantAsync("shared").ConfigureAwait(false);
                FrontendContainer first = (await DatabasesAsync(f, admin, 2, ct).ConfigureAwait(false))[1];

                // Database 1 finds the container by name and database 5 by its number.
                Check.NotNull(await f.Harness.Server.Database!.ContainerRespIndexes.AssignAsync(admin.TenantId, first.Id, 5, ct).ConfigureAwait(false), "map");
                using (RespPushClient client = await f.ConnectAsync(admin).ConfigureAwait(false))
                {
                    Check.Equal("$1\r\nv\r\n", await client.CommandAsync("EVAL", "redis.call('select', 1) redis.call('set', 'k', 'v') redis.call('select', 5) return redis.call('get', 'k')", "0").ConfigureAwait(false), "both numbers work");
                }
            }
        }

        private static async Task TenantRemovedAsync(CancellationToken ct)
        {
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(false).ConfigureAwait(false))
            {
                User gone = await f.TenantAsync("gone").ConfigureAwait(false);
                User stays = await f.TenantAsync("stays").ConfigureAwait(false);
                const string body = "return 'kept'";
                foreach (User user in new User[] { gone, stays })
                {
                    using (RespPushClient client = await f.ConnectAsync(user).ConfigureAwait(false))
                    {
                        Check.Equal("$3\r\nlib\r\n", await client.CommandAsync("FUNCTION", "LOAD", Library(user.Email)).ConfigureAwait(false), "library");
                        await client.CommandAsync("SCRIPT", "LOAD", body).ConfigureAwait(false);
                    }
                }

                WardenRestReply reply = await f.Harness.HttpAsync(HttpMethod.Delete, f.Harness.ManagementUrl + "/v1.0/tenants/" + gone.TenantId + "/nuke?confirm=" + gone.TenantId, WardenHarness.Bearer(await f.Harness.AdminTokenAsync(ct).ConfigureAwait(false), null), null, ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "nuke: " + reply);

                // Straight to the node, as Warden would for that tenant.
                foreach (User user in new User[] { gone, stays })
                {
                    using (RespPushClient node = await RespPushClient.ConnectAsync(f.Harness.Nodes[0].RespPort, ct).ConfigureAwait(false))
                    {
                        Check.Equal("+OK\r\n", await node.CommandAsync("PEPPERX.SCRIPTCONTEXT", "{\"Scope\":\"t:" + user.TenantId + "\",\"CommandSets\":[],\"Containers\":[]}").ConfigureAwait(false), "context");
                        bool empty = await node.CommandAsync("FUNCTION", "LIST").ConfigureAwait(false) == "*0\r\n";
                        Check.Equal(user == gone, empty, "libraries of " + user.Email);
                        Check.Equal(user == gone ? "*1\r\n:0\r\n" : "*1\r\n:1\r\n", await node.CommandAsync("SCRIPT", "EXISTS", Sha(body)).ConfigureAwait(false), "scripts of " + user.Email);
                    }
                }
            }
        }

        private static async Task BullMqAsync(CancellationToken ct)
        {
            string dir = await InteropPackages.ScriptClientsAsync(ct).ConfigureAwait(false);
            ExternalTool node = ExternalToolResolver.Resolve(ExternalToolEnum.Node);
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(false).ConfigureAwait(false))
            {
                User a = await f.TenantAsync("bulla").ConfigureAwait(false);
                User b = await f.TenantAsync("bullb").ConfigureAwait(false);

                // The clients never send SELECT 0, and Warden creates a container only for a SELECT.
                await DatabasesAsync(f, a, 1, ct).ConfigureAwait(false);
                await DatabasesAsync(f, b, 1, ct).ConfigureAwait(false);
                string port = f.Harness.RespPort.ToString(CultureInfo.InvariantCulture);
                ExternalRunRequest both = new ExternalRunRequest(Path.Combine(dir, "tenants.mjs"), "--port", port) { WorkDirectory = dir, Timeout = TimeSpan.FromMinutes(2) };
                both.Environment["PEPPERX_RESP_PASSWORD_A"] = await f.Harness.UserTokenAsync(a.TenantId, a.Email, ct).ConfigureAwait(false);
                both.Environment["PEPPERX_RESP_PASSWORD_B"] = await f.Harness.UserTokenAsync(b.TenantId, b.Email, ct).ConfigureAwait(false);
                ExternalRunResult result = await node.RunAsync(both, ct).ConfigureAwait(false);
                Check.True(result.ExitCode == 0 && result.Output.Contains("two tenants passed", StringComparison.Ordinal), "tenants.mjs: " + result.Output + result.Error);

                ExternalRunRequest one = new ExternalRunRequest(Path.Combine(dir, "check.mjs"), "--port", port, "--db", "3") { WorkDirectory = dir, Timeout = TimeSpan.FromMinutes(3) };
                one.Environment["PEPPERX_RESP_PASSWORD"] = both.Environment["PEPPERX_RESP_PASSWORD_A"];
                result = await node.RunAsync(one, ct).ConfigureAwait(false);
                Check.True(result.ExitCode == 0 && result.Output.Contains("10 passed, 0 failed", StringComparison.Ordinal), "check.mjs: " + result.Output + result.Error);
            }
        }

        private static async Task<List<FrontendContainer>> DatabasesAsync(WardenScriptFixture f, User admin, int count, CancellationToken ct)
        {
            List<FrontendContainer> list = new List<FrontendContainer>();
            using (RespPushClient client = await f.ConnectAsync(admin).ConfigureAwait(false))
            {
                for (int i = 0; i < count; i++)
                {
                    string number = i.ToString(CultureInfo.InvariantCulture);
                    Check.Equal("+OK\r\n", await client.CommandAsync("SELECT", number).ConfigureAwait(false), "SELECT " + number);
                    Check.Equal(":0\r\n", await client.CommandAsync("DBSIZE").ConfigureAwait(false), "database " + number + " is new");
                    FrontendContainer? container = await f.Harness.Server.Namespace!.ResolveAsync(admin.TenantId, ContainerNameRules.RespContainerName(i, f.Harness.Server.Namespace.Options), ct).ConfigureAwait(false);
                    list.Add(container ?? throw new Exception("Assertion failed: no container for database " + number));
                }
            }

            return list;
        }

        private static Task<AuditRecord> HiddenAsync(WardenScriptFixture f, User user, string body)
        {
            string sha = Sha(body);
            return f.AuditAsync(user.TenantId, AuditEventTypeEnum.AuthorizationDenied, r => r.UserId == user.Id && (r.DenialReason ?? String.Empty).Contains(sha, StringComparison.Ordinal), "a command refused in script " + sha);
        }

        private static string Last(WardenScriptFixture f)
        {
            string last = String.Empty;
            foreach (string json in f.Fake.Contexts) last = json;
            return last;
        }

        private static void Denied(string reply, string what)
        {
            Check.True(reply.StartsWith("-NOPERM", StringComparison.Ordinal), what + " should be denied: " + reply);
        }

        private static string Library(string answer)
        {
            return "#!lua name=lib\nredis.register_function('who', function() return '" + answer + "' end)";
        }

        private static string Sha(string body)
        {
            return Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(body)));
        }
    }
}
