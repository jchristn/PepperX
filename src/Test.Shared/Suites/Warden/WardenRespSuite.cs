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
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server.DataPlane.Resp;
    using StackExchange.Redis;
    using Touchstone.Core;

    /// <summary>
    /// W12: the RESP data plane end to end, with a real PepperX node behind Warden. Pre-authentication answers, AUTH
    /// forms (Q8), container selection through the resolver (W12.4), D16's tenant-safe replies, denials (W12.3),
    /// pub/sub isolation between tenants (W12.5), MULTI/EXEC (W12.6), blocking commands, revocation (W12.7), and
    /// StackExchange.Redis through Warden. Most cases use <see cref="FakeRespContainerResolver"/>; the Namespace and
    /// CrossDatabase cases run through Warden's own container namespace (W7) against the node.
    /// </summary>
    public static class WardenRespSuite
    {
        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: "WardenResp",
                displayName: "Warden RESP data plane",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor("WardenResp", "PreAuth", "Only AUTH, HELLO, PING, QUIT, and RESET answer before authentication", _ => PreAuthAsync()),
                    new TestCaseDescriptor("WardenResp", "Auth", "Token and access key forms; failures are WRONGPASS; data lands in the resolved backend container", _ => AuthAsync()),
                    new TestCaseDescriptor("WardenResp", "Select", "SELECT n and PEPPERX.SELECT rewrite to backend containers; range and refusals", _ => SelectAsync()),
                    new TestCaseDescriptor("WardenResp", "TenantReplies", "INFO, CONFIG GET, and CLIENT LIST are answered by Warden for tenants (D16)", _ => TenantRepliesAsync()),
                    new TestCaseDescriptor("WardenResp", "Denials", "Commands outside the principal's permissions are NOPERM", _ => DenialsAsync()),
                    new TestCaseDescriptor("WardenResp", "PubSub", "Channels are tenant-prefixed both ways; tenants cannot see each other", _ => PubSubAsync()),
                    new TestCaseDescriptor("WardenResp", "Transactions", "MULTI/EXEC relays; a denied queued command aborts EXEC", _ => TransactionsAsync()),
                    new TestCaseDescriptor("WardenResp", "Blocking", "BLPOP waits on the node and returns in order", _ => BlockingAsync()),
                    new TestCaseDescriptor("WardenResp", "ManyConnections", "Forty connections open at once each reach a node (no per-node cap of ten)", _ => ManyConnectionsAsync()),
                    new TestCaseDescriptor("WardenResp", "Revocation", "A deleted principal's open connection is closed with an error", _ => RevocationAsync()),
                    new TestCaseDescriptor("WardenResp", "TenantNukeAndDeactivate", "Nuking or deactivating a tenant through the management API closes its open connections; other tenants stay open", _ => TenantNukeAndDeactivateAsync()),
                    new TestCaseDescriptor("WardenResp", "StackExchangeRedis", "StackExchange.Redis works through Warden", _ => StackExchangeAsync()),
                    new TestCaseDescriptor("WardenResp", "Namespace", "Containers come from the namespace (W7): tenants isolated by name, SELECT n creates resp<n> for creators only", _ => NamespaceAsync()),
                    new TestCaseDescriptor("WardenResp", "SelectTogether", "Connections that select a new database at the same moment all get it", _ => SelectTogetherAsync()),
                    new TestCaseDescriptor("WardenResp", "CrossDatabase", "MOVE, COPY ... DB, SWAPDB, and FLUSHALL cannot reach another container", _ => CrossDatabaseAsync()),
                    new TestCaseDescriptor("WardenResp", "AllocationBudget", "Pipelined GET and SET through Warden allocate no more per command than the parser's share (W12.8)", _ => AllocationBudgetAsync())
                });
        }

        private static async Task PreAuthAsync()
        {
            await using (WardenRespFixture f = await WardenRespFixture.StartAsync().ConfigureAwait(false))
            {
                using (RespPushClient c = await f.ConnectAsync().ConfigureAwait(false))
                {
                    Check.Equal("+PONG\r\n", await c.CommandAsync("PING").ConfigureAwait(false), "PING");
                    Check.Equal("$2\r\nhi\r\n", await c.CommandAsync("PING", "hi").ConfigureAwait(false), "PING message");
                    Check.True((await c.CommandAsync("ECHO", "x").ConfigureAwait(false)).StartsWith("-NOAUTH", StringComparison.Ordinal), "ECHO before AUTH");
                    Check.True((await c.CommandAsync("GET", "k").ConfigureAwait(false)).StartsWith("-NOAUTH", StringComparison.Ordinal), "GET before AUTH");
                    Check.True((await c.CommandAsync("HELLO", "3").ConfigureAwait(false)).StartsWith("-NOAUTH HELLO", StringComparison.Ordinal), "HELLO without AUTH");
                    Check.Equal("+RESET\r\n", await c.CommandAsync("RESET").ConfigureAwait(false), "RESET");
                    Check.Equal("+OK\r\n", await c.CommandAsync("QUIT").ConfigureAwait(false), "QUIT");
                    Check.Equal(RespPushClient.Closed, await c.ReadAsync().ConfigureAwait(false), "closed after QUIT");
                }
            }
        }

        private static async Task AuthAsync()
        {
            await using (WardenRespFixture f = await WardenRespFixture.StartAsync().ConfigureAwait(false))
            {
                Tenant tenant = await f.TenantAsync("Auth").ConfigureAwait(false);
                User user = await f.UserAsync(tenant.Id, "auth@example.com", BuiltInRoles.Editor).ConfigureAwait(false);
                string token = await f.TokenAsync(tenant.Id, user.Email).ConfigureAwait(false);
                CredentialSecret credential = await f.CredentialAsync(tenant.Id, user.Id, BuiltInRoles.Editor).ConfigureAwait(false);

                using (RespPushClient c = await f.ConnectAsync().ConfigureAwait(false))
                {
                    Check.True((await c.CommandAsync("AUTH", "not-a-token").ConfigureAwait(false)).StartsWith("-WRONGPASS", StringComparison.Ordinal), "bad token");
                    Check.True((await c.CommandAsync("AUTH", credential.Credential.AccessKey, "wrong").ConfigureAwait(false)).StartsWith("-WRONGPASS", StringComparison.Ordinal), "bad secret");
                    Check.True((await c.CommandAsync("GET", "k").ConfigureAwait(false)).StartsWith("-NOAUTH", StringComparison.Ordinal), "still unauthenticated");
                    Check.Equal("+OK\r\n", await c.CommandAsync("AUTH", token).ConfigureAwait(false), "AUTH token");
                    Check.Equal("+OK\r\n", await c.CommandAsync("SET", "k", "v1").ConfigureAwait(false), "SET");
                    Check.Equal("$2\r\nv1\r\n", await c.CommandAsync("GET", "k").ConfigureAwait(false), "GET");
                    Check.Equal("+OK\r\n", await c.CommandAsync("AUTH", "default", token).ConfigureAwait(false), "AUTH default token on an open connection");
                }

                using (RespPushClient c = await f.ConnectAsync().ConfigureAwait(false))
                {
                    Check.Equal("+OK\r\n", await c.CommandAsync("AUTH", credential.Credential.AccessKey, credential.SecretKey).ConfigureAwait(false), "AUTH access key and secret");
                    Check.Equal("$2\r\nv1\r\n", await c.CommandAsync("GET", "k").ConfigureAwait(false), "same tenant, same database 0");
                }

                using (RespPushClient c = await f.ConnectAsync().ConfigureAwait(false))
                {
                    string hello = await c.CommandAsync("HELLO", "3", "AUTH", "default", token, "SETNAME", "app").ConfigureAwait(false);
                    Check.True(hello.StartsWith("%", StringComparison.Ordinal), "HELLO 3 AUTH answers a map: " + hello);
                    Check.Equal("$2\r\nv1\r\n", await c.CommandAsync("GET", "k").ConfigureAwait(false), "GET after HELLO");
                }

                using (RespPushClient node = await f.NodeAsync().ConfigureAwait(false))
                {
                    Check.Equal("+OK\r\n", await node.CommandAsync("PEPPERX.SELECT", FakeRespContainerResolver.Backend(tenant.Id, "resp0")).ConfigureAwait(false), "node select");
                    Check.Equal("$2\r\nv1\r\n", await node.CommandAsync("GET", "k").ConfigureAwait(false), "the key is in the tenant's backend container");
                }
            }
        }

        private static async Task SelectAsync()
        {
            await using (WardenRespFixture f = await WardenRespFixture.StartAsync().ConfigureAwait(false))
            {
                Tenant tenant = await f.TenantAsync("Select").ConfigureAwait(false);
                User user = await f.UserAsync(tenant.Id, "select@example.com", BuiltInRoles.Editor).ConfigureAwait(false);
                string token = await f.TokenAsync(tenant.Id, user.Email).ConfigureAwait(false);
                f.Resolver.Refused["resp5"] = 0;
                using (RespPushClient c = await f.AuthenticatedAsync(token).ConfigureAwait(false))
                {
                    Check.Equal("+OK\r\n", await c.CommandAsync("SET", "k", "zero").ConfigureAwait(false), "SET in 0");
                    Check.Equal("+OK\r\n", await c.CommandAsync("SELECT", "3").ConfigureAwait(false), "SELECT 3");
                    Check.Equal("$-1\r\n", await c.CommandAsync("GET", "k").ConfigureAwait(false), "database 3 is separate");
                    Check.Equal("+OK\r\n", await c.CommandAsync("SET", "k", "three").ConfigureAwait(false), "SET in 3");
                    Check.True((await c.CommandAsync("SELECT", "16").ConfigureAwait(false)).StartsWith("-ERR DB index is out of range", StringComparison.Ordinal), "SELECT 16 out of range");
                    Check.True((await c.CommandAsync("SELECT", "x").ConfigureAwait(false)).StartsWith("-ERR", StringComparison.Ordinal), "SELECT x");
                    Check.True((await c.CommandAsync("SELECT", "5").ConfigureAwait(false)).StartsWith("-NOPERM", StringComparison.Ordinal), "SELECT of a refused database");
                    Check.Equal("$5\r\nthree\r\n", await c.CommandAsync("GET", "k").ConfigureAwait(false), "a refused SELECT keeps the current database");
                    Check.Equal("+OK\r\n", await c.CommandAsync("PEPPERX.SELECT", "orders").ConfigureAwait(false), "PEPPERX.SELECT by name");
                    Check.Equal("+OK\r\n", await c.CommandAsync("SET", "k", "orders").ConfigureAwait(false), "SET in orders");
                    Check.True((await c.CommandAsync("PEPPERX.SELECT", "Bad Name").ConfigureAwait(false)).StartsWith("-NOPERM", StringComparison.Ordinal), "unknown name");
                    Check.Equal("+OK\r\n", await c.CommandAsync("SELECT", "0").ConfigureAwait(false), "SELECT 0");
                    Check.Equal("$4\r\nzero\r\n", await c.CommandAsync("GET", "k").ConfigureAwait(false), "back in 0");
                    string list = await c.CommandAsync("CLIENT", "LIST").ConfigureAwait(false);
                    Check.True(list.Contains(" db=0 ", StringComparison.Ordinal), "CLIENT LIST shows the frontend database: " + list);
                }

                using (RespPushClient node = await f.NodeAsync().ConfigureAwait(false))
                {
                    await node.CommandAsync("PEPPERX.SELECT", FakeRespContainerResolver.Backend(tenant.Id, "orders")).ConfigureAwait(false);
                    Check.Equal("$6\r\norders\r\n", await node.CommandAsync("GET", "k").ConfigureAwait(false), "PEPPERX.SELECT rewrote to the backend name");
                }
            }
        }

        private static async Task TenantRepliesAsync()
        {
            await using (WardenRespFixture f = await WardenRespFixture.StartAsync().ConfigureAwait(false))
            {
                Tenant tenant = await f.TenantAsync("Replies").ConfigureAwait(false);
                User user = await f.UserAsync(tenant.Id, "replies@example.com", BuiltInRoles.Editor).ConfigureAwait(false);
                string token = await f.TokenAsync(tenant.Id, user.Email).ConfigureAwait(false);
                using (RespPushClient other = await f.AuthenticatedAsync(token).ConfigureAwait(false))
                using (RespPushClient c = await f.AuthenticatedAsync(token).ConfigureAwait(false))
                {
                    await other.CommandAsync("CLIENT", "SETNAME", "other").ConfigureAwait(false);
                    await c.CommandAsync("CLIENT", "SETNAME", "mine").ConfigureAwait(false);
                    string info = await c.CommandAsync("INFO").ConfigureAwait(false);
                    Check.True(info.Contains("pepperx_warden:1", StringComparison.Ordinal), "INFO is Warden's: " + info);
                    Check.True(info.Contains("redis_version:", StringComparison.Ordinal) && info.Contains("role:master", StringComparison.Ordinal), "INFO has the fields clients read");
                    Check.True(info.Contains("\r\nos:PepperX.Warden\r\n", StringComparison.Ordinal), "INFO has os, or Redisson misreads the messages of its scripts");
                    Check.False(info.Contains("used_memory", StringComparison.Ordinal) || info.Contains("connected_clients:2", StringComparison.Ordinal), "INFO has no node-wide figures");
                    string server = await c.CommandAsync("INFO", "server").ConfigureAwait(false);
                    Check.False(server.Contains("# Replication", StringComparison.Ordinal), "INFO server is one section");

                    string config = await c.CommandAsync("CONFIG", "GET", "databases").ConfigureAwait(false);
                    Check.Equal("*2\r\n$9\r\ndatabases\r\n$2\r\n16\r\n", config, "CONFIG GET databases");
                    string none = await c.CommandAsync("CONFIG", "GET", "maxmemory").ConfigureAwait(false);
                    Check.Equal("*0\r\n", none, "CONFIG GET of a node setting is empty");

                    string list = await c.CommandAsync("CLIENT", "LIST").ConfigureAwait(false);
                    Check.True(list.Contains("name=mine", StringComparison.Ordinal), "CLIENT LIST shows this connection: " + list);
                    Check.False(list.Contains("name=other", StringComparison.Ordinal), "CLIENT LIST shows no other connection");
                    Check.False(list.Contains("wx-", StringComparison.Ordinal), "CLIENT LIST shows no backend name");
                    string clientInfo = await c.CommandAsync("CLIENT", "INFO").ConfigureAwait(false);
                    Check.True(clientInfo.Contains("name=mine", StringComparison.Ordinal), "CLIENT INFO");
                    Check.True((await c.CommandAsync("CONFIG", "SET", "timeout", "5").ConfigureAwait(false)).StartsWith("-NOPERM", StringComparison.Ordinal), "CONFIG SET is denied");
                    Check.True((await c.CommandAsync("CLIENT", "KILL", "ID", "1").ConfigureAwait(false)).StartsWith("-NOPERM", StringComparison.Ordinal), "CLIENT KILL is denied");
                }

                using (RespPushClient admin = await f.AuthenticatedAsync(f.AdminToken).ConfigureAwait(false))
                {
                    string info = await admin.CommandAsync("INFO", "server").ConfigureAwait(false);
                    Check.False(info.Contains("pepperx_warden", StringComparison.Ordinal), "a system administrator gets the node's INFO");
                }
            }
        }

        private static async Task DenialsAsync()
        {
            await using (WardenRespFixture f = await WardenRespFixture.StartAsync().ConfigureAwait(false))
            {
                Tenant tenant = await f.TenantAsync("Denials").ConfigureAwait(false);
                User editor = await f.UserAsync(tenant.Id, "editor@example.com", BuiltInRoles.Editor).ConfigureAwait(false);
                User viewer = await f.UserAsync(tenant.Id, "viewer@example.com", BuiltInRoles.Viewer).ConfigureAwait(false);
                User nobody = await f.UserAsync(tenant.Id, "nobody@example.com", null).ConfigureAwait(false);
                using (RespPushClient e = await f.AuthenticatedAsync(await f.TokenAsync(tenant.Id, editor.Email).ConfigureAwait(false)).ConfigureAwait(false))
                {
                    Check.Equal("+OK\r\n", await e.CommandAsync("SET", "k", "v").ConfigureAwait(false), "editor SET");
                    Check.True((await e.CommandAsync("FLUSHALL").ConfigureAwait(false)).StartsWith("-NOPERM", StringComparison.Ordinal), "FLUSHALL is system only");
                    Check.True((await e.CommandAsync("DEBUG", "SLEEP", "0").ConfigureAwait(false)).StartsWith("-NOPERM", StringComparison.Ordinal), "unmapped command fails closed");
                    Check.True((await e.CommandAsync("SUBSCRIBE", "__keyspace@0__:k").ConfigureAwait(false)).StartsWith("-NOPERM keyspace", StringComparison.Ordinal), "keyspace notifications denied");
                    Check.True((await e.CommandAsync("COPY", "k", "k2", "DB", "1").ConfigureAwait(false)).StartsWith("-NOPERM", StringComparison.Ordinal), "COPY ... DB denied");
                    Check.True((await e.CommandAsync("MOVE", "k", "1").ConfigureAwait(false)).StartsWith("-NOPERM", StringComparison.Ordinal), "MOVE denied");
                    Check.True((await e.CommandAsync("SWAPDB", "0", "1").ConfigureAwait(false)).StartsWith("-NOPERM", StringComparison.Ordinal), "SWAPDB denied");
                    Check.Equal("+PONG\r\n", await e.CommandAsync("PING").ConfigureAwait(false), "connection still usable after denials");
                }

                using (RespPushClient v = await f.AuthenticatedAsync(await f.TokenAsync(tenant.Id, viewer.Email).ConfigureAwait(false)).ConfigureAwait(false))
                {
                    Check.Equal("$1\r\nv\r\n", await v.CommandAsync("GET", "k").ConfigureAwait(false), "viewer GET");
                    string set = await v.CommandAsync("SET", "k", "x").ConfigureAwait(false);
                    Check.True(set.StartsWith("-NOPERM", StringComparison.Ordinal) && set.Contains("SET", StringComparison.Ordinal), "viewer SET denied: " + set);
                    Check.True((await v.CommandAsync("DEL", "k").ConfigureAwait(false)).StartsWith("-NOPERM", StringComparison.Ordinal), "viewer DEL denied");
                    Check.True((await v.CommandAsync("PUBLISH", "c", "m").ConfigureAwait(false)).StartsWith("-NOPERM", StringComparison.Ordinal), "viewer PUBLISH denied");
                }

                using (RespPushClient n = await f.ConnectAsync().ConfigureAwait(false))
                {
                    string auth = await n.CommandAsync("AUTH", await f.TokenAsync(tenant.Id, nobody.Email).ConfigureAwait(false)).ConfigureAwait(false);
                    if (auth == "+OK\r\n")
                    {
                        Check.True((await n.CommandAsync("GET", "k").ConfigureAwait(false)).StartsWith("-NOPERM", StringComparison.Ordinal), "a user with no assignment reads nothing (D17)");
                    }
                }

                bool audited = false;
                for (int i = 0; i < 50 && !audited; i++)
                {
                    EnumerationResult<AuditRecord> records = await f.Warden.Audit!.EnumerateAsync(tenant.Id, null, null).ConfigureAwait(false);
                    audited = records.Objects != null && records.Objects.Count > 0;
                    if (!audited) await Task.Delay(100).ConfigureAwait(false);
                }

                Check.True(audited, "denials are audited");
            }
        }

        private static async Task PubSubAsync()
        {
            await using (WardenRespFixture f = await WardenRespFixture.StartAsync().ConfigureAwait(false))
            {
                Tenant a = await f.TenantAsync("PubA").ConfigureAwait(false);
                Tenant b = await f.TenantAsync("PubB").ConfigureAwait(false);
                User ua = await f.UserAsync(a.Id, "a@example.com", BuiltInRoles.Editor).ConfigureAwait(false);
                User ub = await f.UserAsync(b.Id, "b@example.com", BuiltInRoles.Editor).ConfigureAwait(false);
                string ta = await f.TokenAsync(a.Id, ua.Email).ConfigureAwait(false);
                string tb = await f.TokenAsync(b.Id, ub.Email).ConfigureAwait(false);
                using (RespPushClient subA = await f.AuthenticatedAsync(ta).ConfigureAwait(false))
                using (RespPushClient patA = await f.AuthenticatedAsync(ta).ConfigureAwait(false))
                using (RespPushClient subB = await f.AuthenticatedAsync(tb).ConfigureAwait(false))
                using (RespPushClient pubA = await f.AuthenticatedAsync(ta).ConfigureAwait(false))
                using (RespPushClient pubB = await f.AuthenticatedAsync(tb).ConfigureAwait(false))
                using (RespPushClient node = await f.NodeAsync().ConfigureAwait(false))
                {
                    Check.Equal("*3\r\n$9\r\nsubscribe\r\n$4\r\nnews\r\n:1\r\n", await subA.CommandAsync("SUBSCRIBE", "news").ConfigureAwait(false), "A subscribes; confirmation has the frontend name");
                    Check.Equal("*3\r\n$10\r\npsubscribe\r\n$2\r\nn*\r\n:1\r\n", await patA.CommandAsync("PSUBSCRIBE", "n*").ConfigureAwait(false), "A pattern-subscribes");
                    await subB.CommandAsync("SUBSCRIBE", "news").ConfigureAwait(false);
                    await node.CommandAsync("PSUBSCRIBE", "*").ConfigureAwait(false);

                    Check.Equal(":3\r\n", await pubA.CommandAsync("PUBLISH", "news", "hello").ConfigureAwait(false), "A's publish reaches A's two subscribers and the raw node observer, not B");
                    Check.Equal("*3\r\n$7\r\nmessage\r\n$4\r\nnews\r\n$5\r\nhello\r\n", await subA.ReadAsync().ConfigureAwait(false), "A receives with the frontend name");
                    Check.Equal("*4\r\n$8\r\npmessage\r\n$2\r\nn*\r\n$4\r\nnews\r\n$5\r\nhello\r\n", await patA.ReadAsync().ConfigureAwait(false), "A's pattern receives with frontend names");
                    Check.Equal(RespPushClient.Nothing, await subB.ReadAsync(TimeSpan.FromMilliseconds(500), CancellationToken.None).ConfigureAwait(false), "B receives nothing from A");
                    string seen = await node.ReadAsync().ConfigureAwait(false);
                    Check.True(seen.Contains("t:" + a.Id + ":news", StringComparison.Ordinal), "the node sees the tenant prefix: " + seen);

                    Check.Equal(":2\r\n", await pubB.CommandAsync("PUBLISH", "news", "b").ConfigureAwait(false), "B's publish reaches B and the raw node observer, not A");
                    Check.Equal("*3\r\n$7\r\nmessage\r\n$4\r\nnews\r\n$1\r\nb\r\n", await subB.ReadAsync().ConfigureAwait(false), "B receives");
                    Check.Equal(RespPushClient.Nothing, await subA.ReadAsync(TimeSpan.FromMilliseconds(500), CancellationToken.None).ConfigureAwait(false), "A receives nothing from B");

                    string channels = await pubA.CommandAsync("PUBSUB", "CHANNELS").ConfigureAwait(false);
                    Check.Equal("*1\r\n$4\r\nnews\r\n", channels, "PUBSUB CHANNELS lists A's channels only, unprefixed");
                    string numsub = await pubA.CommandAsync("PUBSUB", "NUMSUB", "news").ConfigureAwait(false);
                    Check.Equal("*2\r\n$4\r\nnews\r\n:1\r\n", numsub, "PUBSUB NUMSUB counts A's subscribers");
                    Check.True((await pubA.CommandAsync("PUBSUB", "NUMPAT").ConfigureAwait(false)).StartsWith("-NOPERM", StringComparison.Ordinal), "PUBSUB NUMPAT is node-wide and denied");

                    Check.Equal("*3\r\n$11\r\nunsubscribe\r\n$4\r\nnews\r\n:0\r\n", await subA.CommandAsync("UNSUBSCRIBE").ConfigureAwait(false), "UNSUBSCRIBE with no channels");
                    Check.Equal("+PONG\r\n", await subA.CommandAsync("PING").ConfigureAwait(false), "out of subscribed mode");
                }
            }
        }

        private static async Task TransactionsAsync()
        {
            await using (WardenRespFixture f = await WardenRespFixture.StartAsync().ConfigureAwait(false))
            {
                Tenant tenant = await f.TenantAsync("Multi").ConfigureAwait(false);
                User editor = await f.UserAsync(tenant.Id, "multi-e@example.com", BuiltInRoles.Editor).ConfigureAwait(false);
                User viewer = await f.UserAsync(tenant.Id, "multi-v@example.com", BuiltInRoles.Viewer).ConfigureAwait(false);
                using (RespPushClient c = await f.AuthenticatedAsync(await f.TokenAsync(tenant.Id, editor.Email).ConfigureAwait(false)).ConfigureAwait(false))
                {
                    Check.Equal("+OK\r\n", await c.CommandAsync("MULTI").ConfigureAwait(false), "MULTI");
                    Check.Equal("+QUEUED\r\n", await c.CommandAsync("SET", "t", "1").ConfigureAwait(false), "queued SET");
                    Check.Equal("+QUEUED\r\n", await c.CommandAsync("INCR", "t").ConfigureAwait(false), "queued INCR");
                    Check.Equal("*2\r\n+OK\r\n:2\r\n", await c.CommandAsync("EXEC").ConfigureAwait(false), "EXEC");

                    Check.Equal("+OK\r\n", await c.CommandAsync("MULTI").ConfigureAwait(false), "MULTI again");
                    Check.True((await c.CommandAsync("SUBSCRIBE", "x").ConfigureAwait(false)).StartsWith("-ERR", StringComparison.Ordinal), "SUBSCRIBE inside MULTI");
                    Check.Equal("-EXECABORT Transaction discarded because of previous errors.\r\n", await c.CommandAsync("EXEC").ConfigureAwait(false), "EXEC aborts");
                    Check.Equal("$1\r\n2\r\n", await c.CommandAsync("GET", "t").ConfigureAwait(false), "out of the transaction");

                    Check.Equal("+OK\r\n", await c.CommandAsync("MULTI").ConfigureAwait(false), "MULTI to discard");
                    Check.Equal("+QUEUED\r\n", await c.CommandAsync("SET", "t", "9").ConfigureAwait(false), "queued");
                    Check.Equal("+OK\r\n", await c.CommandAsync("DISCARD").ConfigureAwait(false), "DISCARD");
                    Check.Equal("$1\r\n2\r\n", await c.CommandAsync("GET", "t").ConfigureAwait(false), "discarded");

                    // StackExchange.Redis queues a SELECT of its own database after each script of a transaction.
                    Check.Equal("+OK\r\n", await c.CommandAsync("SELECT", "3").ConfigureAwait(false), "SELECT 3");
                    Check.Equal("+OK\r\n", await c.CommandAsync("MULTI").ConfigureAwait(false), "MULTI with SELECT");
                    Check.Equal("+QUEUED\r\n", await c.CommandAsync("SET", "t", "three").ConfigureAwait(false), "queued before SELECT");
                    Check.Equal("+QUEUED\r\n", await c.CommandAsync("SELECT", "3").ConfigureAwait(false), "SELECT of the same database");
                    Check.Equal("+QUEUED\r\n", await c.CommandAsync("GET", "t").ConfigureAwait(false), "queued after SELECT");
                    Check.Equal("*3\r\n+OK\r\n+OK\r\n$5\r\nthree\r\n", await c.CommandAsync("EXEC").ConfigureAwait(false), "EXEC with SELECT");
                    foreach (string[] other in new string[][] { new string[] { "SELECT", "0" }, new string[] { "SELECT", "99" }, new string[] { "SELECT", "x" }, new string[] { "SELECT" }, new string[] { "PEPPERX.SELECT", "resp0" } })
                    {
                        string text = String.Join(' ', other) + " in MULTI";
                        Check.Equal("+OK\r\n", await c.CommandAsync("MULTI").ConfigureAwait(false), "MULTI before " + text);
                        Check.True((await c.CommandAsync(other).ConfigureAwait(false)).StartsWith("-ERR Command not allowed", StringComparison.Ordinal), text);
                        Check.Equal("-EXECABORT Transaction discarded because of previous errors.\r\n", await c.CommandAsync("EXEC").ConfigureAwait(false), "EXEC after " + text);
                        Check.Equal("$5\r\nthree\r\n", await c.CommandAsync("GET", "t").ConfigureAwait(false), "still in database 3 after " + text);
                    }

                    Check.Equal("+OK\r\n", await c.CommandAsync("PEPPERX.SELECT", "resp3").ConfigureAwait(false), "selected by name");
                    Check.Equal("+OK\r\n", await c.CommandAsync("MULTI").ConfigureAwait(false), "MULTI with a name selected");
                    Check.True((await c.CommandAsync("SELECT", "3").ConfigureAwait(false)).StartsWith("-ERR Command not allowed", StringComparison.Ordinal), "a name is not a number");
                    Check.Equal("+OK\r\n", await c.CommandAsync("DISCARD").ConfigureAwait(false), "DISCARD after the refusal");
                }

                using (RespPushClient v = await f.AuthenticatedAsync(await f.TokenAsync(tenant.Id, viewer.Email).ConfigureAwait(false)).ConfigureAwait(false))
                {
                    Check.Equal("+OK\r\n", await v.CommandAsync("MULTI").ConfigureAwait(false), "viewer MULTI");
                    Check.True((await v.CommandAsync("SET", "t", "5").ConfigureAwait(false)).StartsWith("-NOPERM", StringComparison.Ordinal), "viewer SET in MULTI denied");
                    Check.Equal("-EXECABORT Transaction discarded because of previous errors.\r\n", await v.CommandAsync("EXEC").ConfigureAwait(false), "EXEC aborts after a denial");
                    Check.Equal("$1\r\n2\r\n", await v.CommandAsync("GET", "t").ConfigureAwait(false), "nothing ran");
                }
            }
        }

        private static async Task BlockingAsync()
        {
            await using (WardenRespFixture f = await WardenRespFixture.StartAsync().ConfigureAwait(false))
            {
                Tenant tenant = await f.TenantAsync("Blocking").ConfigureAwait(false);
                User user = await f.UserAsync(tenant.Id, "block@example.com", BuiltInRoles.Editor).ConfigureAwait(false);
                string token = await f.TokenAsync(tenant.Id, user.Email).ConfigureAwait(false);
                using (RespPushClient waiter = await f.AuthenticatedAsync(token).ConfigureAwait(false))
                using (RespPushClient pusher = await f.AuthenticatedAsync(token).ConfigureAwait(false))
                {
                    await waiter.SendAsync("BLPOP", "q", "10").ConfigureAwait(false);
                    await waiter.SendAsync("PING").ConfigureAwait(false);
                    Check.Equal(RespPushClient.Nothing, await waiter.ReadAsync(TimeSpan.FromMilliseconds(500), CancellationToken.None).ConfigureAwait(false), "BLPOP blocks");
                    Check.Equal(":1\r\n", await pusher.CommandAsync("RPUSH", "q", "job").ConfigureAwait(false), "RPUSH");
                    Check.Equal("*2\r\n$1\r\nq\r\n$3\r\njob\r\n", await waiter.ReadAsync().ConfigureAwait(false), "BLPOP returns");
                    Check.Equal("+PONG\r\n", await waiter.ReadAsync().ConfigureAwait(false), "the pipelined PING follows in order");
                }
            }
        }

        private static async Task ManyConnectionsAsync()
        {
            await using (WardenRespFixture f = await WardenRespFixture.StartAsync().ConfigureAwait(false))
            {
                Tenant tenant = await f.TenantAsync("Many").ConfigureAwait(false);
                User user = await f.UserAsync(tenant.Id, "many@example.com", BuiltInRoles.Editor).ConfigureAwait(false);
                string token = await f.TokenAsync(tenant.Id, user.Email).ConfigureAwait(false);
                List<RespPushClient> clients = new List<RespPushClient>();
                try
                {
                    for (int i = 0; i < 40; i++) clients.Add(await f.AuthenticatedAsync(token).ConfigureAwait(false));
                    for (int i = 0; i < clients.Count; i++)
                    {
                        string value = "v" + i.ToString(CultureInfo.InvariantCulture);
                        Check.Equal("+OK\r\n", await clients[i].CommandAsync("SET", "many:" + i.ToString(CultureInfo.InvariantCulture), value).ConfigureAwait(false), "SET on connection " + i);
                    }

                    for (int i = 0; i < clients.Count; i++)
                    {
                        string value = "v" + i.ToString(CultureInfo.InvariantCulture);
                        Check.Equal("$" + value.Length.ToString(CultureInfo.InvariantCulture) + "\r\n" + value + "\r\n", await clients[i].CommandAsync("GET", "many:" + i.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false), "GET on connection " + i);
                    }
                }
                finally
                {
                    foreach (RespPushClient c in clients) c.Dispose();
                }
            }
        }

        private static async Task RevocationAsync()
        {
            await using (WardenRespFixture f = await WardenRespFixture.StartAsync().ConfigureAwait(false))
            {
                Tenant tenant = await f.TenantAsync("Revoke").ConfigureAwait(false);
                User user = await f.UserAsync(tenant.Id, "revoke@example.com", BuiltInRoles.Editor).ConfigureAwait(false);
                User keep = await f.UserAsync(tenant.Id, "keep@example.com", BuiltInRoles.Editor).ConfigureAwait(false);
                using (RespPushClient c = await f.AuthenticatedAsync(await f.TokenAsync(tenant.Id, user.Email).ConfigureAwait(false)).ConfigureAwait(false))
                using (RespPushClient k = await f.AuthenticatedAsync(await f.TokenAsync(tenant.Id, keep.Email).ConfigureAwait(false)).ConfigureAwait(false))
                {
                    await c.CommandAsync("SUBSCRIBE", "events").ConfigureAwait(false);
                    await f.Users.DeleteAsync(tenant.Id, user.Id).ConfigureAwait(false);
                    await f.BumpAsync(tenant.Id).ConfigureAwait(false);
                    string frame = await c.ReadAsync().ConfigureAwait(false);
                    Check.True(frame.StartsWith("-ERR Warden closed the connection", StringComparison.Ordinal), "an error is written before closing: " + frame);
                    Check.Equal(RespPushClient.Closed, await c.ReadAsync().ConfigureAwait(false), "then the connection closes");
                    Check.Equal("+PONG\r\n", await k.CommandAsync("PING").ConfigureAwait(false), "a still-valid session stays open");
                }
            }
        }

        private static async Task TenantNukeAndDeactivateAsync()
        {
            await using (WardenRespFixture f = await WardenRespFixture.StartAsync().ConfigureAwait(false))
            using (HttpClient http = new HttpClient())
            {
                string management = "http://127.0.0.1:" + f.Settings.Management.Port;
                Tenant doomed = await f.TenantAsync("Doomed").ConfigureAwait(false);
                Tenant paused = await f.TenantAsync("Paused").ConfigureAwait(false);
                Tenant other = await f.TenantAsync("Bystander").ConfigureAwait(false);
                User doomedUser = await f.UserAsync(doomed.Id, "doomed@example.com", BuiltInRoles.Editor).ConfigureAwait(false);
                User doomedKeyOwner = await f.UserAsync(doomed.Id, "doomed-key@example.com", BuiltInRoles.Editor).ConfigureAwait(false);
                CredentialSecret doomedKey = await f.CredentialAsync(doomed.Id, doomedKeyOwner.Id, BuiltInRoles.Editor).ConfigureAwait(false);
                User pausedUser = await f.UserAsync(paused.Id, "paused@example.com", BuiltInRoles.Editor).ConfigureAwait(false);
                User otherUser = await f.UserAsync(other.Id, "bystander@example.com", BuiltInRoles.Editor).ConfigureAwait(false);

                using (RespPushClient d = await f.AuthenticatedAsync(await f.TokenAsync(doomed.Id, doomedUser.Email).ConfigureAwait(false)).ConfigureAwait(false))
                using (RespPushClient dk = await f.ConnectAsync().ConfigureAwait(false))
                using (RespPushClient p = await f.AuthenticatedAsync(await f.TokenAsync(paused.Id, pausedUser.Email).ConfigureAwait(false)).ConfigureAwait(false))
                using (RespPushClient o = await f.AuthenticatedAsync(await f.TokenAsync(other.Id, otherUser.Email).ConfigureAwait(false)).ConfigureAwait(false))
                {
                    Check.Equal("+OK\r\n", await dk.CommandAsync("AUTH", doomedKey.Credential.AccessKey, doomedKey.SecretKey).ConfigureAwait(false), "access key AUTH");
                    Check.Equal("+PONG\r\n", await d.CommandAsync("PING").ConfigureAwait(false), "the doomed tenant's token connection works");
                    Check.Equal("+PONG\r\n", await dk.CommandAsync("PING").ConfigureAwait(false), "the doomed tenant's access key connection works");

                    // Nuke through the management API, with no manual version bump: the nuke publishes the change.
                    using (HttpRequestMessage nuke = new HttpRequestMessage(HttpMethod.Delete, management + "/v1.0/tenants/" + doomed.Id + "/nuke?confirm=" + doomed.Id))
                    {
                        nuke.Headers.Add("Authorization", "Bearer " + f.AdminToken);
                        using (HttpResponseMessage response = await http.SendAsync(nuke).ConfigureAwait(false))
                        {
                            Check.Equal(200, (int)response.StatusCode, "nuked: " + await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                        }
                    }

                    await ExpectClosedAsync(d, "the nuked tenant's token connection").ConfigureAwait(false);
                    await ExpectClosedAsync(dk, "the nuked tenant's access key connection").ConfigureAwait(false);
                    Check.Equal("+PONG\r\n", await p.CommandAsync("PING").ConfigureAwait(false), "another tenant's connection stays open after a nuke");

                    using (HttpRequestMessage deactivate = new HttpRequestMessage(HttpMethod.Put, management + "/v1.0/tenants/" + paused.Id))
                    {
                        deactivate.Headers.Add("Authorization", "Bearer " + f.AdminToken);
                        deactivate.Content = new StringContent("{\"active\":false}", Encoding.UTF8, "application/json");
                        using (HttpResponseMessage response = await http.SendAsync(deactivate).ConfigureAwait(false))
                        {
                            Check.Equal(200, (int)response.StatusCode, "deactivated: " + await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                        }
                    }

                    await ExpectClosedAsync(p, "the deactivated tenant's connection").ConfigureAwait(false);
                    Check.Equal("+PONG\r\n", await o.CommandAsync("PING").ConfigureAwait(false), "a bystander tenant's connection stays open");
                }
            }
        }

        private static async Task ExpectClosedAsync(RespPushClient client, string what)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(15);
            string frame = String.Empty;
            while (DateTime.UtcNow < deadline)
            {
                frame = await client.ReadAsync(TimeSpan.FromSeconds(15), CancellationToken.None).ConfigureAwait(false);
                if (frame == RespPushClient.Closed) break;
            }

            Check.Equal(RespPushClient.Closed, frame, what + " is closed");
        }

        private static async Task SelectTogetherAsync()
        {
            await using (WardenRespFixture f = await WardenRespFixture.StartAsync(true).ConfigureAwait(false))
            {
                Tenant tenant = await f.TenantAsync("Together").ConfigureAwait(false);
                User admin = await f.UserAsync(tenant.Id, "admin@together.example", BuiltInRoles.TenantAdmin).ConfigureAwait(false);
                string token = await f.TokenAsync(tenant.Id, admin.Email).ConfigureAwait(false);
                List<RespPushClient> clients = new List<RespPushClient>();
                try
                {
                    for (int i = 0; i < 8; i++) clients.Add(await f.AuthenticatedAsync(token).ConfigureAwait(false));
                    for (int database = 1; database < 12; database++)
                    {
                        string[][] selects = new string[][]
                        {
                            new string[] { "SELECT", database.ToString(CultureInfo.InvariantCulture) },
                            new string[] { "PEPPERX.SELECT", "together" + database.ToString(CultureInfo.InvariantCulture) }
                        };
                        foreach (string[] select in selects)
                        {
                            List<Task<string>> replies = new List<Task<string>>();
                            foreach (RespPushClient client in clients) replies.Add(client.CommandAsync(select));
                            foreach (string reply in await Task.WhenAll(replies).ConfigureAwait(false)) Check.Equal("+OK\r\n", reply, String.Join(" ", select));
                            foreach (RespPushClient client in clients) await client.CommandAsync("INCR", "n").ConfigureAwait(false);
                            Check.Equal("$1\r\n8\r\n", await clients[0].CommandAsync("GET", "n").ConfigureAwait(false), "all are in the same database");
                        }
                    }
                }
                finally
                {
                    foreach (RespPushClient client in clients) client.Dispose();
                }
            }
        }

        private static async Task NamespaceAsync()
        {
            await using (WardenRespFixture f = await WardenRespFixture.StartAsync(true).ConfigureAwait(false))
            {
                Check.True(f.Warden.RespContainerResolver is NamespaceRespContainerResolver, "Warden wired its own namespace resolver");
                Tenant a = await f.TenantAsync("NamespaceA").ConfigureAwait(false);
                Tenant b = await f.TenantAsync("NamespaceB").ConfigureAwait(false);
                Tenant c = await f.TenantAsync("NamespaceC").ConfigureAwait(false);
                User adminA = await f.UserAsync(a.Id, "admin@a.example", BuiltInRoles.TenantAdmin).ConfigureAwait(false);
                User adminB = await f.UserAsync(b.Id, "admin@b.example", BuiltInRoles.TenantAdmin).ConfigureAwait(false);
                User editorA = await f.UserAsync(a.Id, "editor@a.example", BuiltInRoles.Editor).ConfigureAwait(false);
                User editorC = await f.UserAsync(c.Id, "editor@c.example", BuiltInRoles.Editor).ConfigureAwait(false);

                // Two tenants, the same database index and the same container name, separate data.
                using (RespPushClient ca = await f.AuthenticatedAsync(await f.TokenAsync(a.Id, adminA.Email).ConfigureAwait(false)).ConfigureAwait(false))
                using (RespPushClient cb = await f.AuthenticatedAsync(await f.TokenAsync(b.Id, adminB.Email).ConfigureAwait(false)).ConfigureAwait(false))
                {
                    Check.Equal("+OK\r\n", await ca.CommandAsync("SET", "k", "a0").ConfigureAwait(false), "A SET in 0");
                    Check.Equal("+OK\r\n", await cb.CommandAsync("SET", "k", "b0").ConfigureAwait(false), "B SET in 0");
                    Check.Equal("$2\r\na0\r\n", await ca.CommandAsync("GET", "k").ConfigureAwait(false), "A reads its own database 0");
                    Check.Equal("$2\r\nb0\r\n", await cb.CommandAsync("GET", "k").ConfigureAwait(false), "B reads its own database 0");

                    Check.True(await f.Warden.Database!.Containers.ReadByNameAsync(a.Id, "resp3").ConfigureAwait(false) == null, "resp3 does not exist yet");
                    Check.Equal("+OK\r\n", await ca.CommandAsync("SELECT", "3").ConfigureAwait(false), "A SELECT 3 creates resp3");
                    FrontendContainer? resp3 = await f.Warden.Database!.Containers.ReadByNameAsync(a.Id, "resp3").ConfigureAwait(false);
                    Check.NotNull(resp3, "resp3 created in A's namespace");
                    Check.Equal(ContainerStateEnum.Active, resp3!.State, "resp3 is active");
                    Check.Equal("$-1\r\n", await ca.CommandAsync("GET", "k").ConfigureAwait(false), "database 3 is empty");
                    Check.Equal("+OK\r\n", await ca.CommandAsync("SET", "k", "a3").ConfigureAwait(false), "A SET in 3");

                    Check.Equal("+OK\r\n", await ca.CommandAsync("PEPPERX.SELECT", "orders").ConfigureAwait(false), "A PEPPERX.SELECT orders creates it");
                    Check.Equal("+OK\r\n", await cb.CommandAsync("PEPPERX.SELECT", "orders").ConfigureAwait(false), "B PEPPERX.SELECT orders creates its own");
                    Check.Equal("+OK\r\n", await ca.CommandAsync("SET", "o", "a-orders").ConfigureAwait(false), "A SET in orders");
                    Check.Equal("+OK\r\n", await cb.CommandAsync("SET", "o", "b-orders").ConfigureAwait(false), "B SET in orders");
                    Check.Equal("$8\r\na-orders\r\n", await ca.CommandAsync("GET", "o").ConfigureAwait(false), "A reads its orders");
                    Check.Equal("$8\r\nb-orders\r\n", await cb.CommandAsync("GET", "o").ConfigureAwait(false), "B reads its orders");
                    Check.True((await ca.CommandAsync("PEPPERX.SELECT", "wx-system-x").ConfigureAwait(false)).StartsWith("-NOPERM", StringComparison.Ordinal), "reserved name refused");
                    Check.True((await ca.CommandAsync("PEPPERX.SELECT", "Bad Name").ConfigureAwait(false)).StartsWith("-NOPERM", StringComparison.Ordinal), "invalid name refused");
                }

                FrontendContainer ordersA = (await f.Warden.Database!.Containers.ReadByNameAsync(a.Id, "orders").ConfigureAwait(false))!;
                FrontendContainer ordersB = (await f.Warden.Database!.Containers.ReadByNameAsync(b.Id, "orders").ConfigureAwait(false))!;
                FrontendContainer zeroA = (await f.Warden.Database!.Containers.ReadByNameAsync(a.Id, "resp0").ConfigureAwait(false))!;
                Check.True(ordersA.BackendName.StartsWith("wx-", StringComparison.Ordinal), "backend name carries the prefix");
                Check.False(String.Equals(ordersA.BackendName, ordersB.BackendName, StringComparison.Ordinal), "the same frontend name has two backend names");
                using (RespPushClient node = await f.NodeAsync().ConfigureAwait(false))
                {
                    Check.Equal("+OK\r\n", await node.CommandAsync("PEPPERX.SELECT", ordersA.BackendName).ConfigureAwait(false), "node select A orders");
                    Check.Equal("$8\r\na-orders\r\n", await node.CommandAsync("GET", "o").ConfigureAwait(false), "A's orders key is in A's backend container");
                    Check.Equal("+OK\r\n", await node.CommandAsync("PEPPERX.SELECT", zeroA.BackendName).ConfigureAwait(false), "node select A resp0");
                    Check.Equal("$2\r\na0\r\n", await node.CommandAsync("GET", "k").ConfigureAwait(false), "A's database 0 is its resp0 container");
                }

                // A principal that may not create containers: existing ones resolve, new ones are refused and not created.
                using (RespPushClient e = await f.AuthenticatedAsync(await f.TokenAsync(a.Id, editorA.Email).ConfigureAwait(false)).ConfigureAwait(false))
                {
                    Check.Equal("$2\r\na0\r\n", await e.CommandAsync("GET", "k").ConfigureAwait(false), "editor reads the existing resp0");
                    Check.Equal("+OK\r\n", await e.CommandAsync("SELECT", "3").ConfigureAwait(false), "editor selects the existing resp3");
                    Check.Equal("$2\r\na3\r\n", await e.CommandAsync("GET", "k").ConfigureAwait(false), "editor reads resp3");
                    Check.True((await e.CommandAsync("SELECT", "7").ConfigureAwait(false)).StartsWith("-NOPERM", StringComparison.Ordinal), "editor cannot create resp7");
                    Check.True((await e.CommandAsync("PEPPERX.SELECT", "invoices").ConfigureAwait(false)).StartsWith("-NOPERM", StringComparison.Ordinal), "editor cannot create invoices");
                    Check.Equal("$2\r\na3\r\n", await e.CommandAsync("GET", "k").ConfigureAwait(false), "a refused SELECT keeps the current container");
                }

                Check.True(await f.Warden.Database!.Containers.ReadByNameAsync(a.Id, "resp7").ConfigureAwait(false) == null, "resp7 was not created");
                Check.True(await f.Warden.Database!.Containers.ReadByNameAsync(a.Id, "invoices").ConfigureAwait(false) == null, "invoices was not created");

                using (RespPushClient e = await f.AuthenticatedAsync(await f.TokenAsync(c.Id, editorC.Email).ConfigureAwait(false)).ConfigureAwait(false))
                {
                    Check.True((await e.CommandAsync("GET", "k").ConfigureAwait(false)).StartsWith("-NOPERM", StringComparison.Ordinal), "no container selected in a tenant without resp0");
                    Check.True((await e.CommandAsync("SELECT", "0").ConfigureAwait(false)).StartsWith("-NOPERM", StringComparison.Ordinal), "editor cannot create resp0");
                }

                Check.True(await f.Warden.Database!.Containers.ReadByNameAsync(c.Id, "resp0").ConfigureAwait(false) == null, "resp0 was not created for tenant C");
            }
        }

        private static async Task CrossDatabaseAsync()
        {
            await using (WardenRespFixture f = await WardenRespFixture.StartAsync(true).ConfigureAwait(false))
            {
                Tenant a = await f.TenantAsync("CrossA").ConfigureAwait(false);
                Tenant b = await f.TenantAsync("CrossB").ConfigureAwait(false);
                User adminA = await f.UserAsync(a.Id, "admin@cross-a.example", BuiltInRoles.TenantAdmin).ConfigureAwait(false);
                User adminB = await f.UserAsync(b.Id, "admin@cross-b.example", BuiltInRoles.TenantAdmin).ConfigureAwait(false);
                using (RespPushClient cb = await f.AuthenticatedAsync(await f.TokenAsync(b.Id, adminB.Email).ConfigureAwait(false)).ConfigureAwait(false))
                {
                    Check.Equal("+OK\r\n", await cb.CommandAsync("SELECT", "1").ConfigureAwait(false), "B SELECT 1");
                    Check.Equal("+OK\r\n", await cb.CommandAsync("SET", "b", "kept").ConfigureAwait(false), "B SET in 1");
                }

                using (RespPushClient ca = await f.AuthenticatedAsync(await f.TokenAsync(a.Id, adminA.Email).ConfigureAwait(false)).ConfigureAwait(false))
                {
                    Check.Equal("+OK\r\n", await ca.CommandAsync("SET", "k", "v").ConfigureAwait(false), "A SET in 0");
                    Check.Equal("+OK\r\n", await ca.CommandAsync("SELECT", "1").ConfigureAwait(false), "A SELECT 1");
                    Check.Equal("+OK\r\n", await ca.CommandAsync("SELECT", "0").ConfigureAwait(false), "A SELECT 0");

                    string move = await ca.CommandAsync("MOVE", "k", "1").ConfigureAwait(false);
                    Check.True(move.StartsWith("-NOPERM", StringComparison.Ordinal), "MOVE refused for a tenant administrator: " + move);
                    Check.True((await ca.CommandAsync("COPY", "k", "k2", "DB", "1").ConfigureAwait(false)).StartsWith("-NOPERM", StringComparison.Ordinal), "COPY ... DB refused");
                    Check.True((await ca.CommandAsync("COPY", "k", "k2", "REPLACE", "DB", "1").ConfigureAwait(false)).StartsWith("-NOPERM", StringComparison.Ordinal), "COPY ... REPLACE DB refused");
                    Check.True((await ca.CommandAsync("SWAPDB", "0", "1").ConfigureAwait(false)).StartsWith("-NOPERM", StringComparison.Ordinal), "SWAPDB refused");
                    Check.True((await ca.CommandAsync("FLUSHALL").ConfigureAwait(false)).StartsWith("-NOPERM", StringComparison.Ordinal), "FLUSHALL refused");
                    Check.Equal("+OK\r\n", await ca.CommandAsync("MULTI").ConfigureAwait(false), "MULTI");
                    Check.True((await ca.CommandAsync("MOVE", "k", "1").ConfigureAwait(false)).StartsWith("-NOPERM", StringComparison.Ordinal), "MOVE refused inside MULTI");
                    Check.Equal("-EXECABORT Transaction discarded because of previous errors.\r\n", await ca.CommandAsync("EXEC").ConfigureAwait(false), "EXEC aborts after a refused MOVE");

                    Check.Equal("$1\r\nv\r\n", await ca.CommandAsync("GET", "k").ConfigureAwait(false), "the key stayed in database 0");
                    Check.Equal(":0\r\n", await ca.CommandAsync("EXISTS", "k2").ConfigureAwait(false), "no copy in database 0");
                    Check.Equal(":1\r\n", await ca.CommandAsync("COPY", "k", "k3").ConfigureAwait(false), "COPY within the container is allowed");
                    Check.Equal("+OK\r\n", await ca.CommandAsync("SELECT", "1").ConfigureAwait(false), "A SELECT 1 again");
                    Check.Equal(":0\r\n", await ca.CommandAsync("DBSIZE").ConfigureAwait(false), "A's database 1 is still empty");
                }

                using (RespPushClient cb = await f.AuthenticatedAsync(await f.TokenAsync(b.Id, adminB.Email).ConfigureAwait(false)).ConfigureAwait(false))
                {
                    Check.Equal("+OK\r\n", await cb.CommandAsync("SELECT", "1").ConfigureAwait(false), "B SELECT 1");
                    Check.Equal("$4\r\nkept\r\n", await cb.CommandAsync("GET", "b").ConfigureAwait(false), "B's data survived A's FLUSHALL and SWAPDB attempts");
                }

                using (RespPushClient node = await f.NodeAsync().ConfigureAwait(false))
                {
                    Check.Equal("+OK\r\n", await node.CommandAsync("SELECT", "1").ConfigureAwait(false), "node SELECT 1");
                    Check.Equal(":0\r\n", await node.CommandAsync("EXISTS", "k").ConfigureAwait(false), "nothing reached the node's global database 1");
                }
            }
        }

        private static async Task AllocationBudgetAsync()
        {
            // W12.8: the hot path (parse, classify, the cached authorization check, relay) allocates nothing per command
            // beyond the parser's argument list. Measured as the process-wide bytes allocated per command through Warden
            // minus the same commands sent straight to the node, both in this process. The parser's share is about 150
            // bytes for GET and 210 for SET. Measured in Release on Switchboard 7.2.2: about 200 bytes per SET pipelined,
            // and about 180 one command per round trip (on 7.2.1, whose socket stream allocated on every read that
            // waited, about 470). A Debug build compiles every async method as a class, so each await allocates and the
            // same SET measures about 690 bytes; the Debug budget only catches gross growth.
#if DEBUG
            const int budget = 1024;
            const int pipeline = 100;
#else
            const int budget = 320;
            const int pipeline = 1;
#endif
            await using (WardenRespFixture f = await WardenRespFixture.StartAsync().ConfigureAwait(false))
            {
                Tenant tenant = await f.TenantAsync("Alloc").ConfigureAwait(false);
                User user = await f.UserAsync(tenant.Id, "alloc@example.com", BuiltInRoles.Editor).ConfigureAwait(false);
                string token = await f.TokenAsync(tenant.Id, user.Email).ConfigureAwait(false);
                byte[] set = RespCommand("SET", "alloc:key", new string('v', 32));
                byte[] get = RespCommand("GET", "alloc:key");
                int setReply = 5;
                int getReply = 39;

                using (Socket warden = await AllocationSocketAsync(f.Port, new[] { RespCommand("AUTH", token), RespCommand("SELECT", "0") }).ConfigureAwait(false))
                using (Socket node = await AllocationSocketAsync(f.Node.RespPort, new[] { RespCommand("PEPPERX.SELECT", FakeRespContainerResolver.Backend(tenant.Id, "resp0")) }).ConfigureAwait(false))
                {
                    // How many socket reads a pipelined batch takes depends on timing, and each read that waits allocates
                    // inside the socket layer, so a loaded machine inflates one measurement. The best of several rounds
                    // is the hot path's own cost.
                    double addedSet = Double.MaxValue;
                    double addedGet = Double.MaxValue;
                    for (int round = 0; round < 5; round++)
                    {
                        double directSet = await AllocatedPerCommandAsync(node, set, setReply, pipeline).ConfigureAwait(false);
                        double wardenSet = await AllocatedPerCommandAsync(warden, set, setReply, pipeline).ConfigureAwait(false);
                        double directGet = await AllocatedPerCommandAsync(node, get, getReply, pipeline).ConfigureAwait(false);
                        double wardenGet = await AllocatedPerCommandAsync(warden, get, getReply, pipeline).ConfigureAwait(false);
                        addedSet = Math.Min(addedSet, wardenSet - directSet);
                        addedGet = Math.Min(addedGet, wardenGet - directGet);
                        if (addedSet < budget && addedGet < budget) break;
                    }

                    Check.True(addedSet < budget, "SET: Warden adds " + addedSet.ToString("F0") + " bytes per command (budget " + budget + ", best of up to 5 rounds)");
                    Check.True(addedGet < budget, "GET: Warden adds " + addedGet.ToString("F0") + " bytes per command (budget " + budget + ", best of up to 5 rounds)");
                }
            }
        }

        private static byte[] RespCommand(params string[] parts)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append('*').Append(parts.Length).Append("\r\n");
            foreach (string part in parts) sb.Append('$').Append(Encoding.UTF8.GetByteCount(part)).Append("\r\n").Append(part).Append("\r\n");
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        private static async Task<Socket> AllocationSocketAsync(int port, byte[][] setup)
        {
            Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            socket.NoDelay = true;
            await socket.ConnectAsync("127.0.0.1", port).ConfigureAwait(false);
            byte[] buffer = new byte[4096];
            foreach (byte[] command in setup)
            {
                await socket.SendAsync(command, SocketFlags.None).ConfigureAwait(false);
                int read = await socket.ReceiveAsync(buffer, SocketFlags.None).ConfigureAwait(false);
                string reply = Encoding.ASCII.GetString(buffer, 0, read);
                if (!reply.StartsWith("+OK", StringComparison.Ordinal))
                {
                    socket.Dispose();
                    throw new Exception("Assertion failed: setup answered " + reply);
                }
            }

            return socket;
        }

        private static async Task<double> AllocatedPerCommandAsync(Socket socket, byte[] command, int replyBytes, int pipeline)
        {
            int commands = pipeline == 1 ? 4000 : 20000;
            byte[] batch = new byte[command.Length * pipeline];
            for (int i = 0; i < pipeline; i++) Buffer.BlockCopy(command, 0, batch, i * command.Length, command.Length);
            byte[] replies = new byte[replyBytes * pipeline * 2];
            await PipelineAsync(socket, batch, replies, 5000 / pipeline, replyBytes * pipeline).ConfigureAwait(false);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            long before = GC.GetTotalAllocatedBytes(true);
            await PipelineAsync(socket, batch, replies, commands / pipeline, replyBytes * pipeline).ConfigureAwait(false);
            long after = GC.GetTotalAllocatedBytes(true);
            return (after - before) / (double)commands;
        }

        private static async Task PipelineAsync(Socket socket, byte[] batch, byte[] replies, int rounds, int replyBytes)
        {
            for (int round = 0; round < rounds; round++)
            {
                await socket.SendAsync(batch, SocketFlags.None).ConfigureAwait(false);
                int received = 0;
                while (received < replyBytes)
                {
                    int read = await socket.ReceiveAsync(replies, SocketFlags.None).ConfigureAwait(false);
                    if (read == 0) throw new Exception("Assertion failed: the connection closed after " + received + " of " + replyBytes + " reply bytes");
                    received += read;
                }

                if (received != replyBytes) throw new Exception("Assertion failed: " + received + " reply bytes, expected " + replyBytes);
            }
        }

        private static async Task StackExchangeAsync()
        {
            await using (WardenRespFixture f = await WardenRespFixture.StartAsync().ConfigureAwait(false))
            {
                Tenant tenant = await f.TenantAsync("Ser").ConfigureAwait(false);
                User user = await f.UserAsync(tenant.Id, "ser@example.com", BuiltInRoles.Editor).ConfigureAwait(false);
                string token = await f.TokenAsync(tenant.Id, user.Email).ConfigureAwait(false);
                ConfigurationOptions options = new ConfigurationOptions();
                options.EndPoints.Add("127.0.0.1", f.Port);
                options.Password = token;
                options.AbortOnConnectFail = true;
                options.ConnectTimeout = 15000;
                options.SyncTimeout = 15000;
                options.AsyncTimeout = 15000;
                options.ConfigurationChannel = String.Empty;
                using (ConnectionMultiplexer mux = await ConnectionMultiplexer.ConnectAsync(options).ConfigureAwait(false))
                {
                    IDatabase db = mux.GetDatabase();
                    Check.True(await db.StringSetAsync("ser", "value").ConfigureAwait(false), "StringSet");
                    Check.Equal("value", (string?)await db.StringGetAsync("ser").ConfigureAwait(false), "StringGet");
                    Check.Equal(2L, await db.ListRightPushAsync("list", new RedisValue[] { "a", "b" }).ConfigureAwait(false), "ListRightPush");
                    IDatabase three = mux.GetDatabase(3);
                    Check.True((await three.StringGetAsync("ser").ConfigureAwait(false)).IsNull, "database 3 is separate");
                    Check.True(await three.StringSetAsync("ser", "three").ConfigureAwait(false), "StringSet in 3");
                    Check.Equal("value", (string?)await db.StringGetAsync("ser").ConfigureAwait(false), "database 0 unchanged");

                    ISubscriber sub = mux.GetSubscriber();
                    TaskCompletionSource<string> got = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                    await sub.SubscribeAsync(RedisChannel.Literal("ser-news"), (channel, message) => got.TrySetResult(channel + "=" + message)).ConfigureAwait(false);
                    await sub.PublishAsync(RedisChannel.Literal("ser-news"), "hi").ConfigureAwait(false);
                    Task done = await Task.WhenAny(got.Task, Task.Delay(10000)).ConfigureAwait(false);
                    Check.True(done == got.Task, "subscription message arrives");
                    Check.Equal("ser-news=hi", got.Task.Result, "channel and message are the frontend ones");
                }
            }
        }
    }
}
