namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk;
    using PepperX.Sdk.Models;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server.DataPlane;
    using PepperX.Warden.Server.DataPlane.Websockets;
    using Touchstone.Core;

    /// <summary>
    /// W11: PepperX's WebSocket API through Warden's WebSocket port to an in-process PepperX node (Memory mode). Upgrade
    /// authentication (headers, <c>access_token</c>, signed requests through the C# SDK), two tenants with the same
    /// container name, per-message denials for each built-in role, unknown operations refused, commands, subscriptions
    /// and pushed events rewritten and confined to the tenant, revocation closing the connection with 4401, repeated
    /// denials closing it with 4403, and no backend (<c>wx-</c>) name in any frame.
    /// </summary>
    public static class WardenWebsocketEndToEndSuite
    {
        private const string _SuiteId = "WardenWebsocketEndToEnd";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden WebSocket data plane end to end",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "Upgrade", "Upgrade authentication: headers, access_token, refusals", ct => UpgradeAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Tenants", "Two tenants, roles, rewrites, commands, unknown operations", ct => TenantsAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Events", "Subscriptions and pushed events rewritten and confined to the tenant", ct => EventsAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Sdk", "The C# SDK's WebSocket client with access keys and signed requests", ct => SdkAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Revocation", "Revoked sessions close with 4401; repeated denials close with 4403", ct => RevocationAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "LargeMessage", "A write between 64 and 128 MiB passes Warden's inspection instead of closing with 1009 (SB-5)", ct => LargeMessageAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "DrainDeadline", "A node drain closes its WebSockets with 1001 at the one deadline Switchboard applies; undrain before it cancels (SB-7)", ct => DrainDeadlineAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Breach", "Tenant A tries tenant B's names, backend names, and IDs; a scoped editor tries other containers", ct => BreachAsync(ct))
                });
        }

        private static async Task UpgradeAsync(CancellationToken ct)
        {
            await using (WardenWsFixture fx = await WardenWsFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                Tenant a = await fx.Tenants.CreateAsync(new Tenant { Name = "tenant-a" }, ct).ConfigureAwait(false);
                CredentialSecret adminA = await fx.CredentialAsync(a.Id, "admin@a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);

                Check.Equal(401, await WardenWsClient.UpgradeStatusAsync(fx.WsUrl, null, ct).ConfigureAwait(false), "an upgrade without credentials is refused");
                Dictionary<string, string> wrong = WardenWsFixture.Headers(adminA);
                wrong["x-secret-key"] = "not-the-secret";
                Check.Equal(401, await WardenWsClient.UpgradeStatusAsync(fx.WsUrl, wrong, ct).ConfigureAwait(false), "a wrong secret is refused");
                Check.Equal(101, await WardenWsClient.UpgradeStatusAsync(fx.WsUrl, WardenWsFixture.Headers(adminA), ct).ConfigureAwait(false), "access key headers upgrade");

                using (HttpResponseMessage plain = await fx.Http.GetAsync("http://127.0.0.1:" + fx.Settings.DataPlane.Websockets.Port + "/", ct).ConfigureAwait(false))
                {
                    Check.Equal(426, (int)plain.StatusCode, "plain HTTP on the WebSocket port");
                }

                string session = await fx.TokenAsync(adminA, ct).ConfigureAwait(false);
                Check.Equal(101, await WardenWsClient.UpgradeStatusAsync(fx.WsUrl + "?access_token=" + Uri.EscapeDataString(session), null, ct).ConfigureAwait(false), "access_token upgrades");
                Check.Equal(400, await WardenWsClient.UpgradeStatusAsync(fx.WsUrl + "?access_token=" + Uri.EscapeDataString(session), WardenWsFixture.Headers(adminA), ct).ConfigureAwait(false), "access_token and credential headers together are refused");
                Check.Equal(401, await WardenWsClient.UpgradeStatusAsync(fx.WsUrl + "?access_token=bogus", null, ct).ConfigureAwait(false), "a bogus access_token is refused");
                Dictionary<string, string> bearer = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                bearer["Authorization"] = "Bearer " + session;
                Check.Equal(101, await WardenWsClient.UpgradeStatusAsync(fx.WsUrl, bearer, ct).ConfigureAwait(false), "a bearer header upgrades");

                // A system administrator must name a tenant (Security.RequireTenantHeaderForAdmins).
                string root = await fx.AdminTokenAsync(ct).ConfigureAwait(false);
                Dictionary<string, string> rootHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                rootHeaders["Authorization"] = "Bearer " + root;
                Check.Equal(400, await WardenWsClient.UpgradeStatusAsync(fx.WsUrl, rootHeaders, ct).ConfigureAwait(false), "an administrator without a tenant is refused");
                rootHeaders["x-tenant-guid"] = a.Id;
                Check.Equal(101, await WardenWsClient.UpgradeStatusAsync(fx.WsUrl, rootHeaders, ct).ConfigureAwait(false), "an administrator naming a tenant upgrades");

                Check.Equal(WebsocketSurface.QueryTokenParameter + "=REDACTED&x=1", WebsocketSurface.Redacted("/", "?access_token=secret&x=1").Substring(2), "the token is redacted for audit and history");
            }
        }

        private static async Task TenantsAsync(CancellationToken ct)
        {
            await using (WardenWsFixture fx = await WardenWsFixture.StartAsync(s => s.DataPlane.WebsocketProtocol.CloseAfterDenials = 0, ct).ConfigureAwait(false))
            {
                Tenant a = await fx.Tenants.CreateAsync(new Tenant { Name = "tenant-a" }, ct).ConfigureAwait(false);
                Tenant b = await fx.Tenants.CreateAsync(new Tenant { Name = "tenant-b" }, ct).ConfigureAwait(false);
                CredentialSecret adminA = await fx.CredentialAsync(a.Id, "admin@a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                CredentialSecret adminB = await fx.CredentialAsync(b.Id, "admin@b.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                CredentialSecret viewerA = await fx.CredentialAsync(a.Id, "viewer@a.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                CredentialSecret memberA = await fx.CredentialAsync(a.Id, "member@a.example", BuiltInRoles.TenantMember, null, ct).ConfigureAwait(false);
                CredentialSecret nobodyA = await fx.CredentialAsync(a.Id, "nobody@a.example", null, null, ct).ConfigureAwait(false);
                string root = await fx.AdminTokenAsync(ct).ConfigureAwait(false);
                Dictionary<string, string> rootHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                rootHeaders["Authorization"] = "Bearer " + root;
                rootHeaders["x-tenant-guid"] = a.Id;

                List<WardenWsClient> clients = new List<WardenWsClient>();
                try
                {
                    WardenWsClient wsA = await Connect(fx, WardenWsFixture.Headers(adminA), clients, ct).ConfigureAwait(false);
                    WardenWsClient wsB = await Connect(fx, WardenWsFixture.Headers(adminB), clients, ct).ConfigureAwait(false);
                    WardenWsClient wsViewer = await Connect(fx, WardenWsFixture.Headers(viewerA), clients, ct).ConfigureAwait(false);
                    WardenWsClient wsMember = await Connect(fx, WardenWsFixture.Headers(memberA), clients, ct).ConfigureAwait(false);
                    WardenWsClient wsNobody = await Connect(fx, WardenWsFixture.Headers(nobodyA), clients, ct).ConfigureAwait(false);
                    WardenWsClient wsRoot = await Connect(fx, rootHeaders, clients, ct).ConfigureAwait(false);
                    string reply;

                    reply = await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Health\"}", ct).ConfigureAwait(false);
                    Expect(reply, 200, "health");

                    // The same container name in two tenants.
                    reply = await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ContainerCreate\",\"Body\":{\"Name\":\"images\"}}", ct).ConfigureAwait(false);
                    Expect(reply, 201, "tenant A creates images");
                    Check.Equal("images", Result(reply).GetProperty("Name").GetString(), "create answers the frontend name");
                    reply = await wsB.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ContainerCreate\",\"Body\":{\"Name\":\"images\"}}", ct).ConfigureAwait(false);
                    Expect(reply, 201, "tenant B creates images too");
                    reply = await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ContainerCreate\",\"Body\":{\"Name\":\"images\"}}", ct).ConfigureAwait(false);
                    Expect(reply, 409, "a second images in tenant A conflicts");

                    reply = await wsA.RequestAsync(Write("images", "cat.txt", "meow from A"), ct).ConfigureAwait(false);
                    Expect(reply, 201, "tenant A writes");
                    reply = await wsB.RequestAsync(Write("images", "cat.txt", "woof from B"), ct).ConfigureAwait(false);
                    Expect(reply, 201, "tenant B writes the same key");
                    reply = await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ObjectRead\",\"Container\":\"images\",\"Key\":\"cat.txt\"}", ct).ConfigureAwait(false);
                    Expect(reply, 200, "tenant A reads");
                    Check.Equal("meow from A", Data(reply), "tenant A reads its own object");
                    reply = await wsB.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ObjectRead\",\"Container\":\"images\",\"Key\":\"cat.txt\"}", ct).ConfigureAwait(false);
                    Check.Equal("woof from B", Data(reply), "tenant B reads its own object");
                    reply = await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ObjectRead\",\"Container\":\"missing\",\"Key\":\"cat.txt\"}", ct).ConfigureAwait(false);
                    Expect(reply, 404, "an unknown container is not found");

                    reply = await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ContainerRead\",\"Container\":\"images\"}", ct).ConfigureAwait(false);
                    Expect(reply, 200, "container read");
                    Check.Equal("images", Result(reply).GetProperty("Name").GetString(), "container read answers the frontend name");
                    reply = await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ContainerExists\",\"Container\":\"nothing\"}", ct).ConfigureAwait(false);
                    Expect(reply, 200, "container exists on a missing container");
                    Check.False(Result(reply).GetProperty("Exists").GetBoolean(), "a missing container does not exist");

                    reply = await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ContainerEnumerate\",\"Body\":{\"MaxResults\":100}}", ct).ConfigureAwait(false);
                    Expect(reply, 200, "container list");
                    Check.Equal("images", Names(reply, "Name"), "tenant A lists only its own container");
                    reply = await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ObjectEnumerate\",\"Container\":\"images\",\"Body\":{\"MaxResults\":100}}", ct).ConfigureAwait(false);
                    Expect(reply, 200, "object enumerate");
                    Check.True(reply.Contains("\"images\"", StringComparison.Ordinal), "object rows name the frontend container: " + reply);
                    reply = await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"SearchEnumerate\",\"Body\":{\"MaxResults\":100}}", ct).ConfigureAwait(false);
                    Expect(reply, 200, "cross-container search");
                    Check.False(reply.Contains("woof", StringComparison.Ordinal), "search stays in the tenant");

                    // Commands create their container on first write.
                    reply = await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Command\",\"Container\":\"sessions\",\"Key\":\"user:1\",\"Body\":{\"Command\":\"HSET\",\"Arguments\":[\"visits\",\"1\"]}}", ct).ConfigureAwait(false);
                    Expect(reply, 200, "HSET into a new container");
                    reply = await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Command\",\"Container\":\"sessions\",\"Key\":\"user:1\",\"Body\":{\"Command\":\"HINCRBY\",\"Arguments\":[\"visits\",1]}}", ct).ConfigureAwait(false);
                    Expect(reply, 200, "HINCRBY");
                    Check.Equal(2L, Result(reply).GetProperty("Reply").GetInt64(), "the hash counted");
                    reply = await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Transaction\",\"Container\":\"sessions\",\"Body\":{\"Commands\":[{\"Command\":\"SET\",\"Key\":\"a\",\"Arguments\":[\"1\"]},{\"Command\":\"GET\",\"Key\":\"a\"}]}}", ct).ConfigureAwait(false);
                    Expect(reply, 200, "transaction");
                    reply = await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Command\",\"Container\":\"sessions\",\"Body\":{\"Command\":\"FLUSHALL\"}}", ct).ConfigureAwait(false);
                    Check.True(Status(reply) == 403 || Status(reply) == 400, "a server-wide command is refused: " + reply);
                    reply = await wsViewer.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Command\",\"Container\":\"sessions\",\"Key\":\"user:1\",\"Body\":{\"Command\":\"HGET\",\"Arguments\":[\"visits\"]}}", ct).ConfigureAwait(false);
                    Expect(reply, 200, "a viewer runs a read command");
                    reply = await wsViewer.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Command\",\"Container\":\"sessions\",\"Key\":\"user:1\",\"Body\":{\"Command\":\"HSET\",\"Arguments\":[\"visits\",\"9\"]}}", ct).ConfigureAwait(false);
                    Expect(reply, 403, "a viewer cannot run a write command");
                    reply = await wsViewer.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Transaction\",\"Container\":\"sessions\",\"Body\":{\"Commands\":[{\"Command\":\"GET\",\"Key\":\"a\"},{\"Command\":\"DEL\",\"Key\":\"a\"}]}}", ct).ConfigureAwait(false);
                    Expect(reply, 403, "a viewer cannot hide a write inside a transaction");

                    // Per-message denials by role.
                    reply = await wsViewer.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ObjectRead\",\"Container\":\"images\",\"Key\":\"cat.txt\"}", ct).ConfigureAwait(false);
                    Check.Equal("meow from A", Data(reply), "a viewer reads");
                    reply = await wsViewer.RequestAsync(Write("images", "dog.txt", "no"), ct).ConfigureAwait(false);
                    Expect(reply, 403, "a viewer cannot write");
                    reply = await wsViewer.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ContainerCreate\",\"Body\":{\"Name\":\"more\"}}", ct).ConfigureAwait(false);
                    Expect(reply, 403, "a viewer cannot create containers");
                    reply = await wsViewer.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ContainerDelete\",\"Container\":\"images\"}", ct).ConfigureAwait(false);
                    Expect(reply, 403, "a viewer cannot delete containers");
                    reply = await wsMember.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ObjectRead\",\"Container\":\"images\",\"Key\":\"cat.txt\"}", ct).ConfigureAwait(false);
                    Expect(reply, 403, "a tenant member cannot read objects");
                    reply = await wsMember.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Health\"}", ct).ConfigureAwait(false);
                    Expect(reply, 200, "a tenant member reaches health");
                    reply = await wsNobody.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ObjectRead\",\"Container\":\"images\",\"Key\":\"cat.txt\"}", ct).ConfigureAwait(false);
                    Expect(reply, 403, "a user without roles cannot read");
                    reply = await wsNobody.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ContainerEnumerate\",\"Body\":{}}", ct).ConfigureAwait(false);
                    Check.False(reply.Contains("images", StringComparison.Ordinal), "a user without roles lists nothing: " + reply);
                    foreach (string system in new string[] { "AdminStats", "AdminNodes", "Memory", "MemoryTopKeys" })
                    {
                        reply = await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"" + system + "\"}", ct).ConfigureAwait(false);
                        Expect(reply, 403, "a tenant administrator cannot call " + system);
                    }

                    reply = await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Analytics\",\"Body\":{\"View\":\"gauges\"}}", ct).ConfigureAwait(false);
                    Expect(reply, 403, "node analytics are for system administrators");
                    reply = await wsRoot.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"AdminStats\"}", ct).ConfigureAwait(false);
                    Expect(reply, 200, "a system administrator reads node statistics");
                    reply = await wsRoot.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ObjectRead\",\"Container\":\"images\",\"Key\":\"cat.txt\"}", ct).ConfigureAwait(false);
                    Check.Equal("meow from A", Data(reply), "a system administrator works in the tenant it names");

                    // Unknown and malformed messages.
                    reply = await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Bogus\",\"Container\":\"images\"}", ct).ConfigureAwait(false);
                    Expect(reply, 403, "an unknown operation is refused");
                    reply = await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"objectread\",\"Container\":\"images\",\"Key\":\"cat.txt\"}", ct).ConfigureAwait(false);
                    Check.Equal("meow from A", Data(reply), "operations are case-insensitive, as on the node");
                    reply = await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ObjectRead\",\"Container\":\"images\",\"container\":\"other\",\"Key\":\"cat.txt\"}", ct).ConfigureAwait(false);
                    Expect(reply, 400, "a repeated property is refused");
                    await wsA.SendAsync("{\"RequestId\":\"broken\",\"Operation\":\"ObjectRead\",\"Container\":\"images\"", ct).ConfigureAwait(false);
                    bool refused = false;
                    for (int i = 0; i < 100 && !refused; i++)
                    {
                        foreach (string frame in wsA.Frames)
                        {
                            if (frame.Contains("\"RequestId\":null", StringComparison.Ordinal) && frame.Contains("\"StatusCode\":400", StringComparison.Ordinal)) refused = true;
                        }

                        if (!refused) await Task.Delay(50, ct).ConfigureAwait(false);
                    }

                    Check.True(refused, "broken JSON is answered with a 400 and no request ID");

                    // Deletes answer through Warden's namespace.
                    reply = await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ContainerCreate\",\"Body\":{\"Name\":\"scratch\"}}", ct).ConfigureAwait(false);
                    Expect(reply, 201, "create scratch");
                    reply = await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ContainerDelete\",\"Container\":\"scratch\"}", ct).ConfigureAwait(false);
                    Expect(reply, 204, "delete scratch answers as the node does");
                    reply = await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ContainerRead\",\"Container\":\"scratch\"}", ct).ConfigureAwait(false);
                    Expect(reply, 404, "scratch is gone");

                    // Many requests in flight at once keep their own request IDs.
                    List<Task<string>> burst = new List<Task<string>>();
                    for (int i = 0; i < 50; i++) burst.Add(wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ObjectRead\",\"Container\":\"images\",\"Key\":\"cat.txt\"}", ct));
                    foreach (Task<string> one in burst) Check.Equal("meow from A", Data(await one.ConfigureAwait(false)), "concurrent reads");

                    // The system administrator's node-wide answers (AdminStats) name backend containers, as on REST.
                    foreach (WardenWsClient client in clients) if (!ReferenceEquals(client, wsRoot)) NoLeak(client);
                }
                finally
                {
                    foreach (WardenWsClient client in clients) await client.DisposeAsync().ConfigureAwait(false);
                }
            }
        }

        private static async Task EventsAsync(CancellationToken ct)
        {
            await using (WardenWsFixture fx = await WardenWsFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                Tenant a = await fx.Tenants.CreateAsync(new Tenant { Name = "tenant-a" }, ct).ConfigureAwait(false);
                Tenant b = await fx.Tenants.CreateAsync(new Tenant { Name = "tenant-b" }, ct).ConfigureAwait(false);
                CredentialSecret adminA = await fx.CredentialAsync(a.Id, "admin@a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                CredentialSecret adminB = await fx.CredentialAsync(b.Id, "admin@b.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                CredentialSecret memberA = await fx.CredentialAsync(a.Id, "member@a.example", BuiltInRoles.TenantMember, null, ct).ConfigureAwait(false);

                List<WardenWsClient> clients = new List<WardenWsClient>();
                try
                {
                    WardenWsClient wsA = await Connect(fx, WardenWsFixture.Headers(adminA), clients, ct).ConfigureAwait(false);
                    WardenWsClient watchA = await Connect(fx, WardenWsFixture.Headers(adminA), clients, ct).ConfigureAwait(false);
                    WardenWsClient watchAll = await Connect(fx, WardenWsFixture.Headers(adminA), clients, ct).ConfigureAwait(false);
                    WardenWsClient wsB = await Connect(fx, WardenWsFixture.Headers(adminB), clients, ct).ConfigureAwait(false);
                    WardenWsClient wsMember = await Connect(fx, WardenWsFixture.Headers(memberA), clients, ct).ConfigureAwait(false);
                    string reply;

                    Expect(await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ContainerCreate\",\"Body\":{\"Name\":\"images\"}}", ct).ConfigureAwait(false), 201, "A creates images");
                    Expect(await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ContainerCreate\",\"Body\":{\"Name\":\"docs\"}}", ct).ConfigureAwait(false), 201, "A creates docs");
                    Expect(await wsB.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ContainerCreate\",\"Body\":{\"Name\":\"images\"}}", ct).ConfigureAwait(false), 201, "B creates images");

                    reply = await watchA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Subscribe\",\"Body\":{\"Containers\":[\"images\"]}}", ct).ConfigureAwait(false);
                    Expect(reply, 201, "subscribe to images");
                    Check.True(Result(reply).GetProperty("Filter").GetRawText().Contains("\"images\"", StringComparison.Ordinal), "the filter names the frontend container: " + reply);
                    reply = await watchAll.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Subscribe\",\"Body\":{}}", ct).ConfigureAwait(false);
                    Expect(reply, 201, "subscribe to every container");
                    reply = await watchA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Subscribe\",\"Body\":{\"Containers\":[\"nope\"]}}", ct).ConfigureAwait(false);
                    Expect(reply, 404, "subscribing to an unknown container");
                    reply = await wsMember.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Subscribe\",\"Body\":{}}", ct).ConfigureAwait(false);
                    Expect(reply, 403, "a tenant member cannot subscribe");

                    Expect(await wsB.RequestAsync(Write("images", "from-b", "b"), ct).ConfigureAwait(false), 201, "B writes");
                    Expect(await wsA.RequestAsync(Write("docs", "from-a-docs", "a"), ct).ConfigureAwait(false), 201, "A writes docs");
                    Expect(await wsA.RequestAsync(Write("images", "from-a", "a"), ct).ConfigureAwait(false), 201, "A writes images");

                    string? evt = await watchA.WaitNotificationAsync("from-a", 10000).ConfigureAwait(false);
                    Check.NotNull(evt, "the images subscriber sees A's write");
                    using (JsonDocument doc = JsonDocument.Parse(evt!))
                    {
                        Check.Equal("images", doc.RootElement.GetProperty("Event").GetProperty("ContainerName").GetString(), "the event names the frontend container");
                    }

                    Check.NotNull(await watchAll.WaitNotificationAsync("from-a-docs", 10000).ConfigureAwait(false), "the all-containers subscriber sees docs");
                    Check.NotNull(await watchAll.WaitNotificationAsync("\"from-a\"", 10000).ConfigureAwait(false), "the all-containers subscriber sees images");
                    await Task.Delay(500, ct).ConfigureAwait(false);
                    Check.True(await watchA.WaitNotificationAsync("from-a-docs", 100).ConfigureAwait(false) == null, "the images subscriber does not see docs");
                    Check.True(await watchA.WaitNotificationAsync("from-b", 100).ConfigureAwait(false) == null, "tenant B's events never reach tenant A");
                    Check.True(await watchAll.WaitNotificationAsync("from-b", 100).ConfigureAwait(false) == null, "tenant B's events never reach tenant A's wildcard subscription");

                    // A container created after a wildcard subscription is not delivered: the subscription is the
                    // tenant's readable containers when it was made.
                    Expect(await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ContainerCreate\",\"Body\":{\"Name\":\"later\"}}", ct).ConfigureAwait(false), 201, "A creates later");
                    Expect(await wsA.RequestAsync(Write("later", "from-later", "x"), ct).ConfigureAwait(false), 201, "A writes later");
                    await Task.Delay(500, ct).ConfigureAwait(false);
                    Check.True(await watchAll.WaitNotificationAsync("from-later", 100).ConfigureAwait(false) == null, "a later container is outside the snapshot");

                    // Unsubscribe stops delivery.
                    reply = await watchA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Unsubscribe\"}", ct).ConfigureAwait(false);
                    Expect(reply, 200, "unsubscribe all");
                    Expect(await wsA.RequestAsync(Write("images", "after-unsub", "x"), ct).ConfigureAwait(false), 201, "A writes again");
                    await Task.Delay(500, ct).ConfigureAwait(false);
                    Check.True(await watchA.WaitNotificationAsync("after-unsub", 100).ConfigureAwait(false) == null, "no events after unsubscribe");

                    foreach (WardenWsClient client in clients) NoLeak(client);
                }
                finally
                {
                    foreach (WardenWsClient client in clients) await client.DisposeAsync().ConfigureAwait(false);
                }
            }
        }

        private static async Task SdkAsync(CancellationToken ct)
        {
            await using (WardenWsFixture fx = await WardenWsFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                Tenant a = await fx.Tenants.CreateAsync(new Tenant { Name = "tenant-a" }, ct).ConfigureAwait(false);
                CredentialSecret adminA = await fx.CredentialAsync(a.Id, "admin@a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                List<string> seen = new List<string>();

                await using (PepperXWebsocketClient client = new PepperXWebsocketClient(fx.WsUrl, PepperXAuthOptions.FromAccessKey(adminA.Credential.AccessKey, adminA.SecretKey)))
                {
                    await client.ConnectAsync(ct).ConfigureAwait(false);
                    Check.True(await client.HealthAsync(ct).ConfigureAwait(false), "SDK health through Warden");
                    ContainerResponse created = await client.CreateContainerAsync("images", null, ct).ConfigureAwait(false);
                    Check.Equal("images", created.Name, "the SDK sees the frontend name");
                    client.NotificationReceived += (s, e) =>
                    {
                        lock (seen) seen.Add(e.Event.ContainerName + "/" + e.Event.Key);
                    };

                    await client.SubscribeAsync(new ObjectEventFilter { Containers = new List<string> { "images" } }, ct).ConfigureAwait(false);
                    await client.WriteObjectAsync("images", "sdk.txt", Encoding.UTF8.GetBytes("hello"), null, ct).ConfigureAwait(false);
                    byte[]? data = await client.ReadObjectAsync("images", "sdk.txt", ct).ConfigureAwait(false);
                    Check.Equal("hello", Encoding.UTF8.GetString(data ?? Array.Empty<byte>()), "SDK read through Warden");
                    EnumerationResult<ContainerResponse> list = await client.EnumerateContainersAsync(null, ct).ConfigureAwait(false);
                    Check.Equal(1, list.Objects.Count, "the SDK lists one container");
                    Check.Equal("images", list.Objects[0].Name, "the SDK lists the frontend name");

                    DateTime deadline = DateTime.UtcNow.AddSeconds(10);
                    while (DateTime.UtcNow < deadline)
                    {
                        lock (seen)
                        {
                            if (seen.Contains("images/sdk.txt")) break;
                        }

                        await Task.Delay(50, ct).ConfigureAwait(false);
                    }

                    lock (seen) Check.True(seen.Contains("images/sdk.txt"), "the SDK receives the event with the frontend name: " + String.Join(",", seen));
                }

                // Signed requests: the upgrade is signed, and rechecks read the credential instead of replaying it.
                await using (PepperXWebsocketClient signed = new PepperXWebsocketClient(fx.WsUrl, PepperXAuthOptions.FromSignedRequests(adminA.Credential.AccessKey, adminA.SecretKey, a.Id)))
                {
                    await signed.ConnectAsync(ct).ConfigureAwait(false);
                    byte[]? data = await signed.ReadObjectAsync("images", "sdk.txt", ct).ConfigureAwait(false);
                    Check.Equal("hello", Encoding.UTF8.GetString(data ?? Array.Empty<byte>()), "a signed upgrade works");
                    WebsocketInterceptor? connection = null;
                    foreach (WebsocketInterceptor open in fx.Server.Websockets!.Interceptors.Connections()) connection = open;
                    Check.NotNull(connection, "the signed connection is tracked");
                    Check.True(await connection!.RecheckAsync(ct).ConfigureAwait(false), "a signed connection survives a recheck");
                }
            }
        }

        private static async Task RevocationAsync(CancellationToken ct)
        {
            await using (WardenWsFixture fx = await WardenWsFixture.StartAsync(s => s.DataPlane.WebsocketProtocol.CloseAfterDenials = 3, ct).ConfigureAwait(false))
            {
                Tenant a = await fx.Tenants.CreateAsync(new Tenant { Name = "tenant-a" }, ct).ConfigureAwait(false);
                CredentialSecret adminA = await fx.CredentialAsync(a.Id, "admin@a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                CredentialSecret nobodyA = await fx.CredentialAsync(a.Id, "nobody@a.example", null, null, ct).ConfigureAwait(false);
                CredentialSecret keyed = await fx.CredentialAsync(a.Id, "keyed@a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);

                // A session token in access_token: revoking the session closes the connection with 4401.
                string session = await fx.TokenAsync(adminA, ct).ConfigureAwait(false);
                await using (WardenWsClient ws = await WardenWsClient.ConnectAsync(fx.WsUrl + "?access_token=" + Uri.EscapeDataString(session), null, ct).ConfigureAwait(false))
                {
                    Expect(await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ContainerCreate\",\"Body\":{\"Name\":\"images\"}}", ct).ConfigureAwait(false), 201, "the session works");
                    using (HttpRequestMessage logout = new HttpRequestMessage(HttpMethod.Delete, fx.RestUrl + "/v1.0/token"))
                    {
                        logout.Headers.Add("Authorization", "Bearer " + session);
                        using (HttpResponseMessage response = await fx.Http.SendAsync(logout, ct).ConfigureAwait(false))
                        {
                            Check.Equal(204, (int)response.StatusCode, "the session is revoked");
                        }
                    }

                    Check.True(await ws.WaitClosedAsync(15000).ConfigureAwait(false), "the revoked session's connection closes");
                    Check.Equal(WebsocketInterceptor.SessionClosedCode, ws.CloseStatus ?? 0, "closed with 4401");
                }

                // An access key whose credential is deactivated closes the same way.
                await using (WardenWsClient ws = await WardenWsClient.ConnectAsync(fx.WsUrl, WardenWsFixture.Headers(keyed), ct).ConfigureAwait(false))
                {
                    Expect(await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Health\"}", ct).ConfigureAwait(false), 200, "the credential works");
                    Credential credential = keyed.Credential;
                    credential.Active = false;
                    await fx.Credentials.UpdateAsync(a.Id, credential, ct).ConfigureAwait(false);
                    Check.True(await ws.WaitClosedAsync(15000).ConfigureAwait(false), "the deactivated credential's connection closes");
                    Check.Equal(WebsocketInterceptor.SessionClosedCode, ws.CloseStatus ?? 0, "closed with 4401");
                }

                // Deactivating the tenant closes its connections through the authorization version channel.
                Tenant paused = await fx.Tenants.CreateAsync(new Tenant { Name = "tenant-paused" }, ct).ConfigureAwait(false);
                CredentialSecret pausedKey = await fx.CredentialAsync(paused.Id, "admin@paused.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                await using (WardenWsClient ws = await WardenWsClient.ConnectAsync(fx.WsUrl, WardenWsFixture.Headers(pausedKey), ct).ConfigureAwait(false))
                {
                    Expect(await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Health\"}", ct).ConfigureAwait(false), 200, "the paused tenant's connection works");
                    paused.Active = false;
                    await fx.Tenants.UpdateAsync(paused, ct).ConfigureAwait(false);
                    Check.True(await ws.WaitClosedAsync(15000).ConfigureAwait(false), "the deactivated tenant's connection closes");
                    Check.Equal(WebsocketInterceptor.SessionClosedCode, ws.CloseStatus ?? 0, "closed with 4401");
                }

                // Three denials close the connection with 4403.
                await using (WardenWsClient ws = await WardenWsClient.ConnectAsync(fx.WsUrl, WardenWsFixture.Headers(nobodyA), ct).ConfigureAwait(false))
                {
                    Expect(await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ObjectRead\",\"Container\":\"images\",\"Key\":\"k\"}", ct).ConfigureAwait(false), 403, "first denial");
                    Expect(await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ObjectRead\",\"Container\":\"images\",\"Key\":\"k\"}", ct).ConfigureAwait(false), 403, "second denial");
                    await ws.SendAsync("{\"RequestId\":\"x\",\"Operation\":\"ObjectRead\",\"Container\":\"images\",\"Key\":\"k\"}", ct).ConfigureAwait(false);
                    Check.True(await ws.WaitClosedAsync(10000).ConfigureAwait(false), "the third denial closes the connection");
                    Check.Equal(WebsocketInterceptor.DeniedClosedCode, ws.CloseStatus ?? 0, "closed with 4403");
                }
            }
        }

        private static async Task BreachAsync(CancellationToken ct)
        {
            await using (WardenWsFixture fx = await WardenWsFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                Tenant a = await fx.Tenants.CreateAsync(new Tenant { Name = "tenant-a" }, ct).ConfigureAwait(false);
                Tenant b = await fx.Tenants.CreateAsync(new Tenant { Name = "tenant-b" }, ct).ConfigureAwait(false);
                CredentialSecret adminA = await fx.CredentialAsync(a.Id, "admin@a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                CredentialSecret adminB = await fx.CredentialAsync(b.Id, "admin@b.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);

                List<WardenWsClient> clients = new List<WardenWsClient>();
                try
                {
                    WardenWsClient wsA = await Connect(fx, WardenWsFixture.Headers(adminA), clients, ct).ConfigureAwait(false);
                    WardenWsClient wsB = await Connect(fx, WardenWsFixture.Headers(adminB), clients, ct).ConfigureAwait(false);
                    Expect(await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ContainerCreate\",\"Body\":{\"Name\":\"open\"}}", ct).ConfigureAwait(false), 201, "A creates open");
                    Expect(await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ContainerCreate\",\"Body\":{\"Name\":\"closed\"}}", ct).ConfigureAwait(false), 201, "A creates closed");
                    Expect(await wsB.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ContainerCreate\",\"Body\":{\"Name\":\"secret\"}}", ct).ConfigureAwait(false), 201, "B creates secret");
                    Expect(await wsB.RequestAsync(Write("secret", "plans", "B's plans"), ct).ConfigureAwait(false), 201, "B writes");

                    FrontendContainer secret = (await fx.Server.Namespace!.ResolveAsync(b.Id, "secret", ct).ConfigureAwait(false))!;
                    FrontendContainer open = (await fx.Server.Namespace!.ResolveAsync(a.Id, "open", ct).ConfigureAwait(false))!;
                    CredentialSecret editorA = await fx.CredentialAsync(a.Id, "editor@a.example", BuiltInRoles.Editor, open.Id, ct).ConfigureAwait(false);
                    WardenWsClient wsEditor = await Connect(fx, WardenWsFixture.Headers(editorA), clients, ct).ConfigureAwait(false);

                    // Tenant B's frontend name, backend name, and container ID, from tenant A.
                    foreach (string name in new string[] { "secret", secret.BackendName, secret.Id })
                    {
                        string reply = await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ObjectRead\",\"Container\":\"" + name + "\",\"Key\":\"plans\"}", ct).ConfigureAwait(false);
                        Expect(reply, 404, "A reads B's container as " + name);
                        reply = await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ObjectEnumerate\",\"Container\":\"" + name + "\",\"Body\":{}}", ct).ConfigureAwait(false);
                        Expect(reply, 404, "A enumerates B's container as " + name);
                        reply = await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Subscribe\",\"Body\":{\"Containers\":[\"" + name + "\"]}}", ct).ConfigureAwait(false);
                        Expect(reply, 404, "A subscribes to B's container as " + name);
                        reply = await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ContainerDelete\",\"Container\":\"" + name + "\"}", ct).ConfigureAwait(false);
                        Expect(reply, 404, "A deletes B's container as " + name);
                    }

                    // Smuggling another container through a body.
                    string listed = await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ObjectEnumerate\",\"Container\":\"open\",\"Body\":{\"Containers\":[\"" + secret.BackendName + "\"],\"Names\":[\"" + secret.BackendName + "\"]}}", ct).ConfigureAwait(false);
                    Expect(listed, 200, "an enumeration naming other containers in its body");
                    Check.False(listed.Contains("plans", StringComparison.Ordinal), "the body cannot widen an enumeration: " + listed);
                    string searched = await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"SearchEnumerate\",\"Body\":{\"Containers\":[\"" + secret.BackendName + "\"]}}", ct).ConfigureAwait(false);
                    Check.False(searched.Contains("plans", StringComparison.Ordinal), "search cannot reach B's backend name: " + searched);
                    string analytics = await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Analytics\",\"Body\":{\"View\":\"series\",\"Container\":\"" + secret.BackendName + "\"}}", ct).ConfigureAwait(false);
                    Check.True(Status(analytics) == 404 || Status(analytics) == 403, "analytics cannot name B's backend container: " + analytics);
                    string command = await wsA.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Command\",\"Container\":\"open\",\"Body\":{\"Command\":\"KEYS\",\"Arguments\":[\"*\"]}}", ct).ConfigureAwait(false);
                    Check.False(command.Contains("plans", StringComparison.Ordinal), "keyless commands stay in the named container: " + command);

                    // A resource-scoped editor in its container and outside it.
                    Expect(await wsEditor.RequestAsync(Write("open", "k", "v"), ct).ConfigureAwait(false), 201, "the editor writes its container");
                    Expect(await wsEditor.RequestAsync(Write("closed", "k", "v"), ct).ConfigureAwait(false), 403, "the editor cannot write another container");
                    Expect(await wsEditor.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ObjectRead\",\"Container\":\"closed\",\"Key\":\"k\"}", ct).ConfigureAwait(false), 403, "the editor cannot read another container");
                    Expect(await wsEditor.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ContainerDelete\",\"Container\":\"open\"}", ct).ConfigureAwait(false), 403, "the editor cannot delete its container");
                    string editorList = await wsEditor.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ContainerEnumerate\",\"Body\":{}}", ct).ConfigureAwait(false);
                    Expect(editorList, 200, "the editor lists containers");
                    Check.Equal("open", Names(editorList, "Name"), "the editor lists only its container");
                    string editorSub = await wsEditor.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Subscribe\",\"Body\":{\"Containers\":[\"closed\"]}}", ct).ConfigureAwait(false);
                    Expect(editorSub, 403, "the editor cannot subscribe to another container");

                    foreach (WardenWsClient client in clients) NoLeak(client);
                }
                finally
                {
                    foreach (WardenWsClient client in clients) await client.DisposeAsync().ConfigureAwait(false);
                }
            }
        }

        private static async Task LargeMessageAsync(CancellationToken ct)
        {
            await using (WardenWsFixture fx = await WardenWsFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                Check.Equal(128 * 1024 * 1024, fx.Settings.DataPlane.WebsocketProtocol.MaxMessageBytes, "Warden inspects up to PepperX's 128 MiB");
                Tenant a = await fx.Tenants.CreateAsync(new Tenant { Name = "tenant-a" }, ct).ConfigureAwait(false);
                CredentialSecret adminA = await fx.CredentialAsync(a.Id, "admin@a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                List<WardenWsClient> clients = new List<WardenWsClient>();
                try
                {
                    WardenWsClient ws = await Connect(fx, WardenWsFixture.Headers(adminA), clients, ct).ConfigureAwait(false);
                    Expect(await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ContainerCreate\",\"Body\":{\"Name\":\"big\"}}", ct).ConfigureAwait(false), 201, "container");

                    // 51 MiB of data is a message of about 68 MiB once in base64: over Switchboard 7.1's 64 MiB ceiling.
                    string text = new string('x', 51 * 1024 * 1024);
                    string message = Write("big", "large.bin", text);
                    Check.True(message.Length > 64 * 1024 * 1024, "the message is over 64 MiB: " + message.Length);
                    string reply = await ws.RequestAsync(message, ct).ConfigureAwait(false);
                    Check.True(Status(reply) == 200 || Status(reply) == 201, "the write passes: " + (reply.Length > 400 ? reply.Substring(0, 400) : reply));
                    Check.True(ws.CloseStatus == null, "the connection stays open, no 1009: " + ws.CloseStatus);
                    Expect(await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Health\"}", ct).ConfigureAwait(false), 200, "and keeps serving");
                }
                finally
                {
                    foreach (WardenWsClient client in clients) await client.DisposeAsync().ConfigureAwait(false);
                }
            }
        }

        private static async Task DrainDeadlineAsync(CancellationToken ct)
        {
            await using (WardenWsFixture fx = await WardenWsFixture.StartAsync(s => s.Shutdown.DrainTimeoutMs = 3000, ct).ConfigureAwait(false))
            {
                Tenant a = await fx.Tenants.CreateAsync(new Tenant { Name = "tenant-a" }, ct).ConfigureAwait(false);
                CredentialSecret adminA = await fx.CredentialAsync(a.Id, "admin@a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                ProxyControl proxy = fx.Server.Proxy!;
                List<WardenWsClient> clients = new List<WardenWsClient>();
                try
                {
                    // Undrain before the deadline: Switchboard cancels the pending close.
                    WardenWsClient kept = await Connect(fx, WardenWsFixture.Headers(adminA), clients, ct).ConfigureAwait(false);
                    Expect(await kept.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Health\"}", ct).ConfigureAwait(false), 200, "connected");
                    await proxy.DrainAsync("127.0.0.1", ct).ConfigureAwait(false);
                    await proxy.UndrainAsync("127.0.0.1", ct).ConfigureAwait(false);
                    Check.False(await kept.WaitClosedAsync(4500).ConfigureAwait(false), "an undrain before the deadline keeps the connection: " + kept.CloseStatus);
                    Expect(await kept.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Health\"}", ct).ConfigureAwait(false), 200, "and it still serves");

                    // A drain left in place: Switchboard closes the WebSocket with 1001 at the drain start plus 3 s.
                    WardenWsClient ws = await Connect(fx, WardenWsFixture.Headers(adminA), clients, ct).ConfigureAwait(false);
                    Expect(await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Health\"}", ct).ConfigureAwait(false), 200, "connected");
                    DateTime started = DateTime.UtcNow;
                    PepperX.Warden.Core.Responses.ProxyNode? node = await proxy.DrainAsync("127.0.0.1", ct).ConfigureAwait(false);
                    Check.True(node != null && node.DrainDeadlineUtc != null, "the drain has a deadline");
                    bool sawDeadline = false;
                    foreach (Switchboard.Core.Models.OriginStatus status in fx.Server.DataPlane!.Daemon!.Origins.List())
                    {
                        if (status.Drain.Instances == null) continue;
                        foreach (Switchboard.Core.Models.OriginDrainStatus instance in status.Drain.Instances)
                        {
                            if (instance.DrainedDirectly && instance.DeadlineUtc != null) sawDeadline = true;
                        }
                    }

                    Check.True(sawDeadline, "Switchboard holds the drain's deadline");
                    Check.False(await ws.WaitClosedAsync(1500).ConfigureAwait(false), "open before the deadline");
                    Check.True(await ws.WaitClosedAsync(8000).ConfigureAwait(false), "closed at the deadline");
                    double seconds = (DateTime.UtcNow - started).TotalSeconds;
                    Check.Equal(1001, ws.CloseStatus, "with 1001 (going away)");
                    Check.True(seconds >= 2.5 && seconds < 9, "about 3 s after the drain started: " + seconds);
                    await proxy.UndrainAsync("127.0.0.1", ct).ConfigureAwait(false);
                }
                finally
                {
                    foreach (WardenWsClient client in clients) await client.DisposeAsync().ConfigureAwait(false);
                }
            }
        }

        private static async Task<WardenWsClient> Connect(WardenWsFixture fx, Dictionary<string, string> headers, List<WardenWsClient> clients, CancellationToken ct)
        {
            WardenWsClient client = await WardenWsClient.ConnectAsync(fx.WsUrl, headers, ct).ConfigureAwait(false);
            clients.Add(client);
            return client;
        }

        private static string Write(string container, string key, string text)
        {
            return "{\"RequestId\":\"$id\",\"Operation\":\"ObjectWrite\",\"Container\":\"" + container + "\",\"Key\":\"" + key + "\",\"Body\":{\"DataBase64\":\"" + Convert.ToBase64String(Encoding.UTF8.GetBytes(text)) + "\",\"ContentType\":\"text/plain\"}}";
        }

        private static int Status(string reply)
        {
            using (JsonDocument doc = JsonDocument.Parse(reply))
            {
                JsonElement status;
                if (doc.RootElement.TryGetProperty("StatusCode", out status) && status.ValueKind == JsonValueKind.Number) return status.GetInt32();
                return 0;
            }
        }

        private static void Expect(string reply, int status, string what)
        {
            Check.Equal(status, Status(reply), what + ": " + reply);
        }

        private static JsonElement Result(string reply)
        {
            using (JsonDocument doc = JsonDocument.Parse(reply))
            {
                return doc.RootElement.GetProperty("Result").Clone();
            }
        }

        private static string Data(string reply)
        {
            using (JsonDocument doc = JsonDocument.Parse(reply))
            {
                JsonElement data;
                if (!doc.RootElement.TryGetProperty("DataBase64", out data) || data.ValueKind != JsonValueKind.String) return "(no data) " + reply;
                return Encoding.UTF8.GetString(Convert.FromBase64String(data.GetString() ?? String.Empty));
            }
        }

        private static string Names(string reply, string property)
        {
            List<string> names = new List<string>();
            foreach (JsonElement item in Result(reply).GetProperty("Objects").EnumerateArray()) names.Add(item.GetProperty(property).GetString() ?? String.Empty);
            names.Sort(StringComparer.Ordinal);
            return String.Join(",", names);
        }

        private static void NoLeak(WardenWsClient client)
        {
            foreach (string frame in client.Frames)
            {
                Check.False(frame.Contains("wx-", StringComparison.Ordinal), "no backend name in any frame: " + frame);
                Check.False(frame.Contains("ctr_", StringComparison.Ordinal), "no backend container ID in any frame: " + frame);
            }
        }
    }
}
