namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server.DataPlane.Rest;
    using Touchstone.Core;

    /// <summary>
    /// Protection policies published to tenants, and what a tenant may change about the protection of its containers.
    /// </summary>
    public static class WardenProtectionSuite
    {
        private const string _SuiteId = "WardenProtection";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>The suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden protection policies: publication, choice, refusals, and audit",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "Publish", "Policies are published to none, all, or named tenants, and a tenant lists, pages, and chooses only those", ct => PublishAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "HideCluster", "An error about too few hosts loses its counts", ct => { HideCluster(); return Task.CompletedTask; })
                });
        }

        private static async Task PublishAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = new WardenHarnessOptions { NodeCount = 1, NodeTarget = TestTargetEnum.Durable, S3 = false, McpHttp = false, McpTcp = false, Resp = false };
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                Tenant a = await h.TenantAsync("tenant-a", ct).ConfigureAwait(false);
                Tenant b = await h.TenantAsync("tenant-b", ct).ConfigureAwait(false);
                Dictionary<string, string> adminA = WardenHarness.Headers(await h.CredentialAsync(a.Id, "admin@a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false));
                Dictionary<string, string> adminB = WardenHarness.Headers(await h.CredentialAsync(b.Id, "admin@b.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false));
                string token = await h.AdminTokenAsync(ct).ConfigureAwait(false);
                Dictionary<string, string> root = WardenHarness.Bearer(token, null);
                Dictionary<string, string> rootInA = WardenHarness.Bearer(token, a.Id);
                Dictionary<string, string> ids = new Dictionary<string, string>();
                foreach (string name in new string[] { "bronze", "silver", "gold" })
                    ids[name] = Text(await DataAsync(h, HttpMethod.Post, "/v1.0/admin/storage/policies", root, new { Name = name, Copies = 1 }, 201, ct).ConfigureAwait(false), "Id");

                // Publication: nobody at first, then named tenants, then everyone.
                string silver = "/v1.0/protection-policies/" + ids["silver"] + "/publication";
                Check.Equal("none silver", Scope(await ManageAsync(h, HttpMethod.Get, silver, root, null, 200, ct).ConfigureAwait(false)), "a new policy is not published");
                Check.Equal(String.Empty, await OfferedAsync(h, a, adminA, String.Empty, ct).ConfigureAwait(false), "nothing offered");
                JsonElement named = await ManageAsync(h, HttpMethod.Put, silver, root, new { Scope = "Tenants", TenantIds = new string[] { a.Id, a.Id } }, 200, ct).ConfigureAwait(false);
                Check.Equal(1, Member(named, "TenantIds")!.Value.GetArrayLength(), "a tenant named twice counts once");
                Check.Equal("silver", await OfferedAsync(h, a, adminA, String.Empty, ct).ConfigureAwait(false), "offered to A");
                Check.Equal(String.Empty, await OfferedAsync(h, b, adminB, String.Empty, ct).ConfigureAwait(false), "not to B");
                foreach (string name in new string[] { "bronze", "gold" }) await ManageAsync(h, HttpMethod.Put, "/v1.0/protection-policies/" + ids[name] + "/publication", root, new { Scope = "All" }, 200, ct).ConfigureAwait(false);
                Check.Equal("bronze gold", await OfferedAsync(h, b, adminB, String.Empty, ct).ConfigureAwait(false), "all tenants");
                Check.Equal("bronze gold silver", await OfferedAsync(h, a, adminA, String.Empty, ct).ConfigureAwait(false), "by name");
                Check.Equal("gold", await OfferedAsync(h, a, adminA, "?maxResults=1&skip=1", ct).ConfigureAwait(false), "second page");
                Check.Equal("silver", await OfferedAsync(h, a, adminA, "?search=IL", ct).ConfigureAwait(false), "search");
                JsonElement first = await ManageAsync(h, HttpMethod.Post, "/v1.0/tenants/" + a.Id + "/protection-policies/enumerate", adminA, new { MaxResults = 2 }, 200, ct).ConfigureAwait(false);
                JsonElement second = await ManageAsync(h, HttpMethod.Post, "/v1.0/tenants/" + a.Id + "/protection-policies/enumerate", adminA, new { MaxResults = 2, ContinuationToken = Text(first, "ContinuationToken") }, 200, ct).ConfigureAwait(false);
                Check.Equal("bronze gold|silver", Names(first) + "|" + Names(second), "pages by token");
                JsonElement entry = Member(first, "Objects")!.Value[0];
                Check.True(Member(entry, "StorageOverhead") != null && Text(entry, "Available") == "True", "what a tenant sees: " + entry);
                Check.False(Member(entry, "ExtentCount") != null || Member(entry, "ContainerCount") != null, "nothing about other tenants: " + entry);

                // What cannot be published.
                await ManageAsync(h, HttpMethod.Put, silver, root, new { Scope = "Tenants" }, 400, ct).ConfigureAwait(false);
                await ManageAsync(h, HttpMethod.Put, silver, root, new { Scope = "Tenants", TenantIds = new string[] { "ten_none" } }, 400, ct).ConfigureAwait(false);
                await ManageAsync(h, HttpMethod.Put, silver, root, new { Scope = "All", TenantIds = new string[] { a.Id } }, 400, ct).ConfigureAwait(false);
                await ManageAsync(h, HttpMethod.Put, silver, root, new { }, 400, ct).ConfigureAwait(false);
                await ManageAsync(h, HttpMethod.Get, "/v1.0/protection-policies/pol_none/publication", root, null, 404, ct).ConfigureAwait(false);
                await ManageAsync(h, HttpMethod.Put, silver, adminA, new { Scope = "All" }, 403, ct).ConfigureAwait(false);

                // Choosing, when a container is created and later.
                await ManageAsync(h, HttpMethod.Put, "/v1.0/protection-policies/" + ids["gold"] + "/publication", root, new { Scope = "None" }, 200, ct).ConfigureAwait(false);
                await DataAsync(h, HttpMethod.Put, "/v1.0/containers", adminA, new { Name = "photos", ProtectionPolicyId = ids["silver"] }, 201, ct).ConfigureAwait(false);
                await RefusedAsync(h, HttpMethod.Put, "/v1.0/containers", adminA, new { Name = "wrong", ProtectionPolicyId = ids["gold"] }, ct).ConfigureAwait(false);
                await RefusedAsync(h, HttpMethod.Put, "/v1.0/containers", adminB, new { Name = "wrong", ProtectionPolicyId = ids["silver"] }, ct).ConfigureAwait(false);
                await RefusedAsync(h, HttpMethod.Put, "/v1.0/containers", adminA, new { Name = "wrong", Volatile = true }, ct).ConfigureAwait(false);
                const string path = "/v1.0/containers/photos/protection";
                Check.Equal("silver", Text(await DataAsync(h, HttpMethod.Get, path, adminA, null, 200, ct).ConfigureAwait(false), "PolicyName"), "the policy it was created with");
                Check.Equal("bronze", Text(await DataAsync(h, HttpMethod.Put, path, adminA, new { PolicyId = ids["bronze"] }, 200, ct).ConfigureAwait(false), "PolicyName"), "moved");
                await RefusedAsync(h, HttpMethod.Put, path, adminA, new { PolicyId = ids["gold"] }, ct).ConfigureAwait(false);
                await RefusedAsync(h, HttpMethod.Put, path, adminA, new { PolicyId = "pol_none" }, ct).ConfigureAwait(false);
                await RefusedAsync(h, HttpMethod.Put, path, adminA, new { PolicyId = ids["bronze"], Reprotect = true }, ct).ConfigureAwait(false);
                await RefusedAsync(h, HttpMethod.Put, path, adminA, new { PolicyId = ids["bronze"], @volatile = true }, ct).ConfigureAwait(false);
                Check.Equal("True", Text(await DataAsync(h, HttpMethod.Put, path, adminA, new { PolicyId = (string?)null }, 200, ct).ConfigureAwait(false), "IsInherited"), "back to the default");

                // The default is named only where it is published.
                string standard = Text(await DataAsync(h, HttpMethod.Get, path, rootInA, null, 200, ct).ConfigureAwait(false), "PolicyId");
                Check.True(standard.Length > 0, "an administrator sees the default");
                JsonElement inherited = await DataAsync(h, HttpMethod.Get, path, adminA, null, 200, ct).ConfigureAwait(false);
                Check.Equal("||True", Text(inherited, "PolicyId") + "|" + Text(inherited, "PolicyName") + "|" + Text(inherited, "IsInherited"), "not for a tenant: " + inherited);
                await using (WardenWsClient ws = await h.WebsocketAsync(adminA, ct).ConfigureAwait(false))
                {
                    JsonElement read = Parse(await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ContainerProtectionRead\",\"Container\":\"photos\"}", ct).ConfigureAwait(false));
                    Check.Equal("200||True", Text(read, "StatusCode") + "|" + Text(Member(read, "Result")!.Value, "PolicyName") + "|" + Text(Member(read, "Result")!.Value, "IsInherited"), "nor over WebSockets: " + read);
                }
                await ManageAsync(h, HttpMethod.Put, "/v1.0/protection-policies/" + standard + "/publication", root, new { Scope = "Tenants", TenantIds = new string[] { a.Id } }, 200, ct).ConfigureAwait(false);
                Check.Equal(standard, Text(await DataAsync(h, HttpMethod.Get, path, adminA, null, 200, ct).ConfigureAwait(false), "PolicyId"), "a published default is named");
                await ManageAsync(h, HttpMethod.Put, "/v1.0/protection-policies/" + standard + "/publication", root, new { Scope = "None" }, 200, ct).ConfigureAwait(false);

                // A system administrator may set anything; a tenant keeps it, and does not undo what it may not set.
                JsonElement gold = await DataAsync(h, HttpMethod.Put, path, rootInA, new { PolicyId = ids["gold"], Volatile = true }, 200, ct).ConfigureAwait(false);
                Check.Equal("gold True", Text(gold, "PolicyName") + " " + Text(gold, "Volatile"), "set by the administrator");
                Check.Equal("gold", Text(await DataAsync(h, HttpMethod.Put, path, adminA, new { PolicyId = ids["gold"] }, 200, ct).ConfigureAwait(false), "PolicyName"), "a policy no longer offered is kept");
                await RefusedAsync(h, HttpMethod.Put, path, adminA, new { PolicyId = ids["gold"], Volatile = false }, ct).ConfigureAwait(false);
                await using (WardenWsClient ws = await h.WebsocketAsync(adminA, ct).ConfigureAwait(false))
                {
                    JsonElement moved = Parse(await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ContainerProtectionUpdate\",\"Container\":\"photos\",\"Body\":{\"PolicyId\":\"" + ids["silver"] + "\"}}", ct).ConfigureAwait(false));
                    Check.Equal("200", Text(moved, "StatusCode"), "over WebSockets: " + moved);
                    Check.Equal("silver True", Text(Member(moved, "Result")!.Value, "PolicyName") + " " + Text(Member(moved, "Result")!.Value, "Volatile"), "moved, and still volatile");
                    JsonElement refused = Parse(await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ContainerProtectionUpdate\",\"Container\":\"photos\",\"Body\":{\"PolicyId\":\"" + ids["gold"] + "\"}}", ct).ConfigureAwait(false));
                    Check.Equal("403", Text(refused, "StatusCode"), "refused over WebSockets: " + refused);
                }

                // Audit.
                string node = Text(Member((await DataAsync(h, HttpMethod.Get, "/v1.0/admin/storage/nodes", root, null, 200, ct).ConfigureAwait(false)), "Objects")!.Value[0], "Id");
                await DataAsync(h, HttpMethod.Post, "/v1.0/admin/storage/nodes/" + node + "/retire", root, new { }, 409, ct).ConfigureAwait(false);
                await DataAsync(h, HttpMethod.Post, "/v1.0/admin/storage/nodes/" + node + "/drain", root, new { }, 409, ct).ConfigureAwait(false);
                await DataAsync(h, HttpMethod.Post, "/v1.0/admin/storage/nodes/" + node + "/undrain", root, new { }, 200, ct).ConfigureAwait(false);
                FrontendContainer photos = (await h.Server.Namespace!.ResolveAsync(a.Id, "photos", ct).ConfigureAwait(false))!;
                await ExpectAuditAsync(h, AuditEventTypeEnum.ContainerPolicyChanged, photos.Id, 5, ct).ConfigureAwait(false);
                await ExpectAuditAsync(h, AuditEventTypeEnum.ProtectionPolicyPublished, ids["gold"], 2, ct).ConfigureAwait(false);
                await ExpectAuditAsync(h, AuditEventTypeEnum.StorageNodeStateChanged, node, 1, ct).ConfigureAwait(false);

                // A tenant that is gone leaves no record behind.
                await h.Server.Database!.Tenants.PurgeAuxiliaryAsync(a.Id, ct).ConfigureAwait(false);
                Check.Equal(0, (await h.Server.Database!.ProtectionPolicyPublications.ListByPolicyAsync(ids["silver"], ct).ConfigureAwait(false)).Count, "records of the tenant");
            }
        }

        private static void HideCluster()
        {
            JsonObject error = new JsonObject { ["Error"] = "PolicyUnsatisfiable", ["Message"] = "Policy 'wide' needs 6 hosts, but only 4 are healthy and active.", ["Context"] = new JsonObject { ["AvailableDomains"] = 4 } };
            StorageChanges.HideCluster(error);
            Check.False(error.ToJsonString().Contains('4') || error.ToJsonString().Contains('6'), "no counts: " + error.ToJsonString());
            JsonObject other = new JsonObject { ["Error"] = "NotFound", ["Message"] = "4" };
            StorageChanges.HideCluster(other);
            Check.Equal("4", other["Message"]!.GetValue<string>(), "other errors stay");
        }

        private static async Task ExpectAuditAsync(WardenHarness h, AuditEventTypeEnum type, string resourceId, int count, CancellationToken ct)
        {
            int found = 0;
            for (int i = 0; i < 50; i++)
            {
                found = 0;
                EnumerationResult<AuditRecord> page = await h.Server.Database!.AuditRecords.EnumerateAsync(null, new EnumerationQuery { MaxResults = 1000 }, ct).ConfigureAwait(false);
                foreach (AuditRecord record in page.Objects)
                {
                    if (record.EventType == type && record.ResourceId == resourceId) found++;
                }

                if (found >= count) break;
                await Task.Delay(100, ct).ConfigureAwait(false);
            }

            Check.Equal(count, found, type + " records of " + resourceId);
        }

        private static async Task<string> OfferedAsync(WardenHarness h, Tenant tenant, Dictionary<string, string> headers, string query, CancellationToken ct)
        {
            return Names(await ManageAsync(h, HttpMethod.Get, "/v1.0/tenants/" + tenant.Id + "/protection-policies" + query, headers, null, 200, ct).ConfigureAwait(false));
        }

        private static async Task RefusedAsync(WardenHarness h, HttpMethod method, string path, Dictionary<string, string> headers, object body, CancellationToken ct)
        {
            Check.Equal("ProtectionNotAllowed", Text(await DataAsync(h, method, path, headers, body, 403, ct).ConfigureAwait(false), "Error"), path + " " + JsonSerializer.Serialize(body));
        }

        private static Task<JsonElement> DataAsync(WardenHarness h, HttpMethod method, string path, Dictionary<string, string> headers, object? body, int status, CancellationToken ct)
        {
            return CallAsync(h, method, h.RestUrl + path, headers, body, status, ct);
        }

        private static Task<JsonElement> ManageAsync(WardenHarness h, HttpMethod method, string path, Dictionary<string, string> headers, object? body, int status, CancellationToken ct)
        {
            return CallAsync(h, method, h.ManagementUrl + path, headers, body, status, ct);
        }

        private static async Task<JsonElement> CallAsync(WardenHarness h, HttpMethod method, string url, Dictionary<string, string> headers, object? body, int status, CancellationToken ct)
        {
            HttpContent? content = body == null ? null : new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json");
            WardenRestReply reply = await h.HttpAsync(method, url, headers, content, ct).ConfigureAwait(false);
            Check.Equal(status, reply.Status, method + " " + url + ": " + reply);
            return Parse(reply.Body);
        }

        private static JsonElement Parse(string json)
        {
            using (JsonDocument document = JsonDocument.Parse(String.IsNullOrEmpty(json) ? "{}" : json)) return document.RootElement.Clone();
        }

        private static string Names(JsonElement page)
        {
            List<string> names = new List<string>();
            foreach (JsonElement item in Member(page, "Objects")!.Value.EnumerateArray()) names.Add(Text(item, "Name"));
            return String.Join(" ", names);
        }

        private static string Scope(JsonElement publication)
        {
            return Text(publication, "Scope") + " " + Text(publication, "PolicyName");
        }

        // The management API answers in camel case, the data plane in Pascal case.
        private static JsonElement? Member(JsonElement element, string name)
        {
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (String.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) return property.Value;
            }

            return null;
        }

        private static string Text(JsonElement element, string name)
        {
            return Member(element, name)?.ToString() ?? String.Empty;
        }
    }
}
