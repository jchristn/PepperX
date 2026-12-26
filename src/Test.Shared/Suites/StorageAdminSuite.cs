namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Net.WebSockets;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage.Distributed;
    using PepperX.StorageNode.Core.Models;
    using Touchstone.Core;

    /// <summary>
    /// Storage administration over REST, with a controller and storage nodes that talk HTTP (archive/STORAGE_BACKEND_PLAN.md, ST4, ST8 to ST11, ST16).
    /// </summary>
    public static class StorageAdminSuite
    {
        private const string _Suite = "StorageAdmin";
        private const string _Base = "/v1.0/admin/storage/";
        private const string _Jobs = "/v1.0/admin/jobs";
        private const int _FailedAttempts = 10;
        private const int _NewInterval = 300;
        private const int _McpInterval = 120;
        private const int _WaitSeconds = 30;
        private const int _PollMs = 100;

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestSuiteDescriptor(_Suite, "Storage administration over REST (ST4, ST8 to ST11, ST16)", new List<TestCaseDescriptor>
            {
                Case("Lists", "Members, storage nodes, and volumes are listed, paged, and filtered, and what does not apply is refused", skip, 4, ListsAsync),
                Case("Policies", "Policies are checked, changed field by field, and deleted only when unused", skip, 4, PoliciesAsync),
                Case("Protection", "A container moves from copies to erasure coding and back, and its data stays", skip, 4, ProtectionAsync),
                Case("Create", "A container is created with a policy, and only with one that exists and fits", skip, 3, CreateAsync),
                Case("Drain", "A storage node is drained and retired, and not more of them than policies allow", skip, 4, DrainAsync),
                Case("Undrain", "A drain can be stopped, and volumes drain like storage nodes", skip, 4, UndrainAsync),
                Case("Retire", "A storage node that is down is retired only with a confirmation, and its data is rebuilt", skip, 4, RetireDownAsync),
                Case("Rebalance", "A rebalance plan is worked out, executed once, and cannot be executed again", skip, 3, RebalanceAsync),
                Case("Orphans", "Files without a row are purged only with an age and a confirmation", skip, 3, OrphansAsync),
                Case("Unreadable", "Objects that cannot be read are listed, and the repair of those that are lost ends", skip, 4, UnreadableAsync),
                new TestCaseDescriptor(_Suite, "Protocols", "WebSocket and MCP answer what REST answers", ProtocolsAsync, skipReason: skip),
                new TestCaseDescriptor(_Suite, "Memory", "Memory mode shows one storage node, and refuses every change", MemoryAsync),
                Case("Misspelled", "Names and values that are not known are refused, and what is there is named", skip, 3, MisspelledAsync),
                new TestCaseDescriptor(_Suite, "Ram", "A policy that needs storage nodes in RAM can be created, and given only to a container marked Volatile", RamAsync, skipReason: skip),
                new TestCaseDescriptor(_Suite, "ReadError", "A failed read names the object on every protocol, and the container where the client knows it by that name", ReadErrorAsync, skipReason: skip),
                Case("OpenApi", "Every schema that the document refers to is in it", skip, 1, OpenApiAsync),
                new TestCaseDescriptor(_Suite, "Jobs", "Jobs of every kind are listed, filtered, summed up, read, cancelled only when their kind allows it, and retried only when Failed; schedules are changed, reset, and run now; liveness loops are listed; over REST, WebSocket, and MCP (F27)", JobsAsync, skipReason: skip),
                new TestCaseDescriptor(_Suite, "JobsMemory", "Memory mode answers every job route from its own store", JobsMemoryAsync)
            });
        }

        private static TestCaseDescriptor Case(string id, string name, string? skip, int nodes, Func<RestTestServer, List<StorageNodeHarness>, CancellationToken, Task> run)
        {
            return new TestCaseDescriptor(_Suite, id, name, async (CancellationToken ct) =>
            {
                List<StorageNodeHarness> storage = new List<StorageNodeHarness>();
                try
                {
                    for (int i = 0; i < nodes; i++) storage.Add(await StorageNodeHarness.StartAsync("Http", ct, 1, "host" + i, "zone" + i % 2).ConfigureAwait(false));
                    await using (RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Durable, false, false, false, false, settings => Configure(settings, storage), ct).ConfigureAwait(false))
                        await run(server, storage, ct).ConfigureAwait(false);
                }
                finally
                {
                    foreach (StorageNodeHarness node in storage) node.Dispose();
                }
            }, skipReason: skip);
        }

        private static void Configure(PepperXSettings settings, List<StorageNodeHarness> storage)
        {
            DistributedStorageSettings distributed = settings.Storage.Distributed;
            distributed.ClusterKey = StorageNodeHarness.ClusterKey;
            distributed.Seeds = storage.Select(node => "http://127.0.0.1:" + node.Settings.Rest.Port).ToList();
            distributed.StorageNodeHealthIntervalSeconds = 1;
            distributed.StorageNodeSuspectAfterSeconds = 5;
            distributed.StorageNodeDownAfterSeconds = 10;
        }

        private static async Task<JsonElement> SendAsync(RestTestServer server, string method, string path, object? body, int status, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(new HttpMethod(method), path))
            {
                if (body != null) request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
                using (HttpResponseMessage response = await server.Client.SendAsync(request, ct).ConfigureAwait(false))
                {
                    string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.Equal(status, (int)response.StatusCode, method + " " + path + " answered: " + text);
                    if (text.Length == 0) return default;
                    using (JsonDocument document = JsonDocument.Parse(text)) return document.RootElement.Clone();
                }
            }
        }

        private static Task<JsonElement> GetAsync(RestTestServer server, string path, CancellationToken ct)
        {
            return SendAsync(server, "GET", path, null, 200, ct);
        }

        private static async Task RefusedAsync(RestTestServer server, string method, string path, object? body, int status, string error, string message, CancellationToken ct)
        {
            JsonElement answer = await SendAsync(server, method, path, body, status, ct).ConfigureAwait(false);
            Check.Equal(error, Text(answer, "Error"), "error of " + method + " " + path);
            Check.True(Text(answer, "Message").Contains(message, StringComparison.Ordinal), "message of " + method + " " + path + ": " + Text(answer, "Message"));
        }

        private static string Text(JsonElement element, string name)
        {
            return element.TryGetProperty(name, out JsonElement value) ? value.ToString() : String.Empty;
        }

        private static List<string> Ids(JsonElement page)
        {
            return page.GetProperty("Objects").EnumerateArray().Select(item => Text(item, "Id")).ToList();
        }

        private static async Task<JsonElement> WaitAsync(RestTestServer server, string path, string property, string wanted, CancellationToken ct)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(60);
            while (true)
            {
                JsonElement answer = await GetAsync(server, path, ct).ConfigureAwait(false);
                if (Text(answer, property) == wanted) return answer;
                Check.True(DateTime.UtcNow < deadline, path + " never had " + property + " " + wanted + ": " + answer);
                await Task.Delay(200, ct).ConfigureAwait(false);
            }
        }

        private static async Task<Dictionary<string, byte[]>> FillAsync(RestTestServer server, string container, int count, CancellationToken ct)
        {
            await SendAsync(server, "PUT", "/v1.0/containers", new { Name = container }, 201, ct).ConfigureAwait(false);
            return await WriteAsync(server, container, count, ct).ConfigureAwait(false);
        }

        private static async Task<Dictionary<string, byte[]>> WriteAsync(RestTestServer server, string container, int count, CancellationToken ct)
        {
            Dictionary<string, byte[]> objects = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            for (int i = 0; i < count; i++)
            {
                byte[] body = RandomNumberGenerator.GetBytes(1 + i * 50000);
                objects["k" + i] = body;
                using (ByteArrayContent content = new ByteArrayContent(body))
                using (HttpResponseMessage response = await server.Client.PutAsync("/v1.0/containers/" + container + "/object?key=k" + i, content, ct).ConfigureAwait(false))
                    Check.Equal(201, (int)response.StatusCode, "write: " + await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            }
            return objects;
        }

        private static async Task CheckAsync(RestTestServer server, string container, Dictionary<string, byte[]> objects, CancellationToken ct)
        {
            foreach (KeyValuePair<string, byte[]> item in objects)
            {
                byte[] read = await server.Client.GetByteArrayAsync("/v1.0/containers/" + container + "/object?key=" + item.Key, ct).ConfigureAwait(false);
                Check.True(item.Value.AsSpan().SequenceEqual(read), "bytes of " + item.Key);
            }
        }

        private static async Task ListsAsync(RestTestServer server, List<StorageNodeHarness> storage, CancellationToken ct)
        {
            JsonElement members = await GetAsync(server, "/v1.0/admin/cluster", ct).ConfigureAwait(false);
            Check.Equal("5", Text(members, "TotalRecords"), "members");
            JsonElement controllers = await GetAsync(server, "/v1.0/admin/cluster?role=Controller", ct).ConfigureAwait(false);
            JsonElement controller = controllers.GetProperty("Objects")[0];
            Check.Equal("True", Text(controller, "IsHealthy"), "the controller is healthy");
            Check.Equal("[\"REST\"]", controller.GetProperty("Controller").GetProperty("Protocols").GetRawText().Replace(" ", String.Empty, StringComparison.Ordinal).Replace("\n", String.Empty, StringComparison.Ordinal), "protocols");
            Check.Equal("True", Text(controller.GetProperty("Controller"), "RunBackgroundJobs"), "background jobs");
            Check.Equal("10", Text(controller.GetProperty("Controller").GetProperty("StorageSettings"), "StorageNodeDownAfterSeconds"), "settings of the controller");

            List<string> seen = new List<string>();
            string path = _Base + "nodes?maxResults=3";
            JsonElement page = await GetAsync(server, path, ct).ConfigureAwait(false);
            seen.AddRange(Ids(page));
            Check.Equal("1", Text(page, "RecordsRemaining"), "remaining after the first page");
            page = await GetAsync(server, path + "&continuationToken=" + Text(page, "ContinuationToken"), ct).ConfigureAwait(false);
            seen.AddRange(Ids(page));
            Check.Equal("True", Text(page, "EndOfResults"), "end");
            Check.Equal(String.Join(",", storage.Select(node => node.Service.StorageNodeId).Order(StringComparer.Ordinal)), String.Join(",", seen.Order(StringComparer.Ordinal)), "storage nodes over two pages");
            Check.Equal("2", Text(await GetAsync(server, _Base + "nodes?zone=zone1", ct).ConfigureAwait(false), "TotalRecords"), "storage nodes of a zone");
            Check.Equal("0", Text(await GetAsync(server, _Base + "nodes?state=Down", ct).ConfigureAwait(false), "TotalRecords"), "storage nodes that are down");
            JsonElement posted = await SendAsync(server, "POST", _Base + "nodes/enumerate", new { Zone = "zone1", Ordering = "KeyAscending" }, 200, ct).ConfigureAwait(false);
            Check.Equal("host1,host3", String.Join(",", posted.GetProperty("Objects").EnumerateArray().Select(node => Text(node.GetProperty("FailureDomain"), "Host"))), "a query in the body");

            string id = storage[0].Service.StorageNodeId;
            JsonElement volumes = await GetAsync(server, _Base + "volumes?storageNodeId=" + id, ct).ConfigureAwait(false);
            Check.Equal("1", Text(volumes, "TotalRecords"), "volumes of a storage node");
            JsonElement disk = volumes.GetProperty("Objects")[0];
            Check.True(Math.Abs(100.0 * (1 - disk.GetProperty("FreeBytes").GetDouble() / disk.GetProperty("TotalBytes").GetDouble()) - disk.GetProperty("FillPercent").GetDouble()) < 1, "files of others count as used too: " + disk);
            Check.Equal("0", Text(await GetAsync(server, _Base + "volumes?minFillPercent=100", ct).ConfigureAwait(false), "TotalRecords"), "full volumes");
            Check.Equal("4", Text(await GetAsync(server, _Base + "volumes?fullestFirst=true", ct).ConfigureAwait(false), "TotalRecords"), "fullest first");
            Check.Equal(Ids(volumes)[0], Text(await GetAsync(server, _Base + "volumes/" + Ids(volumes)[0], ct).ConfigureAwait(false), "Id"), "volume by id");
            Check.Equal("host0", Text((await GetAsync(server, _Base + "nodes/" + id, ct).ConfigureAwait(false)).GetProperty("FailureDomain"), "Host"), "storage node by id");

            JsonElement health = await GetAsync(server, _Base + "health", ct).ConfigureAwait(false);
            Check.Equal("Healthy", Text(health, "Status"), "status: " + health);
            Check.Equal("All data is readable.", Text(health, "Summary"), "summary");
            Check.Equal("4", Text(health.GetProperty("StorageNodes"), "Healthy"), "healthy storage nodes");

            await RefusedAsync(server, "GET", _Base + "nodes/stn_none", null, 404, "NotFound", "GET /v1.0/admin/storage/nodes lists them", ct).ConfigureAwait(false);
            await RefusedAsync(server, "GET", _Base + "volumes/vol_none", null, 404, "NotFound", "GET /v1.0/admin/storage/volumes lists them", ct).ConfigureAwait(false);
            await RefusedAsync(server, "GET", _Base + "jobs/job_none", null, 404, "NotFound", "was not found", ct).ConfigureAwait(false);
            await RefusedAsync(server, "GET", _Base + "rebalance/plans/rbp_none/moves", null, 404, "NotFound", "was not found", ct).ConfigureAwait(false);
            await RefusedAsync(server, "GET", _Base + "nodes?state=Broken", null, 400, "BadRequest", "state must be one of", ct).ConfigureAwait(false);
            await RefusedAsync(server, "GET", _Base + "nodes?continuationToken=x", null, 400, "BadRequest", "ContinuationToken is not one", ct).ConfigureAwait(false);
            await RefusedAsync(server, "GET", _Base + "jobs?prefix=x", null, 400, "BadRequest", "Prefix does not apply to storage jobs; remove it.", ct).ConfigureAwait(false);
            await RefusedAsync(server, "GET", _Base + "jobs?ordering=KeyAscending", null, 400, "BadRequest", "use CreatedAscending or CreatedDescending", ct).ConfigureAwait(false);
        }

        private static async Task PoliciesAsync(RestTestServer server, List<StorageNodeHarness> storage, CancellationToken ct)
        {
            JsonElement first = (await GetAsync(server, _Base + "policies?isDefault=true", ct).ConfigureAwait(false)).GetProperty("Objects")[0];
            Check.Equal("3", Text(first, "Copies"), "copies of the first policy");
            string path = _Base + "policies";
            await RefusedAsync(server, "POST", path, new { Copies = 2 }, 400, "BadRequest", "Name is required", ct).ConfigureAwait(false);
            await RefusedAsync(server, "POST", path, new { Name = "x", Copies = 9 }, 400, "BadRequest", "Copies: 9 is out of range; use 1 to 8.", ct).ConfigureAwait(false);
            await RefusedAsync(server, "POST", path, new { Name = "x", Scheme = "ErasureCoding" }, 400, "BadRequest", "DataShards and ParityShards are required", ct).ConfigureAwait(false);
            await RefusedAsync(server, "POST", path, new { Name = "x", DataShards = 2 }, 400, "BadRequest", "DataShards applies only to ErasureCoding policies", ct).ConfigureAwait(false);
            JsonElement refused = await SendAsync(server, "POST", path, new { Name = "wide", Scheme = "ErasureCoding", DataShards = 4, ParityShards = 2 }, 409, ct).ConfigureAwait(false);
            Check.Equal("PolicyUnsatisfiable", Text(refused, "Error"), "error");
            Check.Equal("Policy 'wide' needs 6 hosts, but only 4 are healthy and active. Add 2 storage nodes on other hosts, or choose a policy that needs at most 4.", Text(refused, "Message"), "message");
            Check.Equal("6", Text(refused.GetProperty("Context"), "RequiredDomains"), "hosts needed");
            Check.Equal("4", Text(refused.GetProperty("Context"), "AvailableDomains"), "hosts there");
            await RefusedAsync(server, "POST", path, new { Name = "zones", Copies = 3, FailureDomainLevel = "Zone" }, 409, "PolicyUnsatisfiable", "needs 3 zones, but only 2", ct).ConfigureAwait(false);

            JsonElement coded = await SendAsync(server, "POST", path, new { Name = "coded", Scheme = "ErasureCoding", DataShards = 2, ParityShards = 2 }, 201, ct).ConfigureAwait(false);
            Check.Equal("3", Text(coded, "MinWriteShards"), "shards that a write needs");
            Check.Equal("2", Text(coded, "StorageOverhead"), "overhead");
            Check.Equal("True", Text(coded, "IsSatisfiable"), "it fits");
            string one = path + "/" + Text(coded, "Id");
            await RefusedAsync(server, "POST", path, new { Name = "coded" }, 409, "Conflict", "already exists", ct).ConfigureAwait(false);
            JsonElement changed = await SendAsync(server, "PUT", one, new { ParityShards = 1 }, 200, ct).ConfigureAwait(false);
            Check.Equal("2+1 coded 3", Text(changed, "DataShards") + "+" + Text(changed, "ParityShards") + " " + Text(changed, "Name") + " " + Text(changed, "MinWriteShards"), "only the field that was given changes");
            changed = await SendAsync(server, "PUT", one, new { Scheme = "Replication", Copies = 2 }, 200, ct).ConfigureAwait(false);
            Check.Equal(String.Empty, Text(changed, "DataShards"), "fields of the other scheme go");
            await RefusedAsync(server, "PUT", one, new { Name = "default" }, 409, "Conflict", "already exists", ct).ConfigureAwait(false);
            await RefusedAsync(server, "PUT", path + "/" + Text(first, "Id"), new { IsDefault = false }, 400, "BadRequest", "set it to true on another policy", ct).ConfigureAwait(false);
            await RefusedAsync(server, "DELETE", path + "/" + Text(first, "Id"), null, 409, "Conflict", "is the default", ct).ConfigureAwait(false);

            changed = await SendAsync(server, "PUT", one, new { IsDefault = true }, 200, ct).ConfigureAwait(false);
            Check.Equal("True", Text(changed, "IsDefault"), "new default");
            Check.Equal("False", Text(await GetAsync(server, path + "/" + Text(first, "Id"), ct).ConfigureAwait(false), "IsDefault"), "old default");
            await SendAsync(server, "DELETE", path + "/" + Text(first, "Id"), null, 204, ct).ConfigureAwait(false);
            await RefusedAsync(server, "GET", path + "/" + Text(first, "Id"), null, 404, "NotFound", "lists them", ct).ConfigureAwait(false);
        }

        private static async Task ProtectionAsync(RestTestServer server, List<StorageNodeHarness> storage, CancellationToken ct)
        {
            Dictionary<string, byte[]> objects = await FillAsync(server, "data", 6, ct).ConfigureAwait(false);
            string path = "/v1.0/containers/data/protection";
            JsonElement before = await GetAsync(server, path, ct).ConfigureAwait(false);
            Check.Equal("True", Text(before, "IsInherited"), "it follows the default");
            Check.Equal("6", Text(before, "ExtentCount"), "extents");
            string id = Text(await SendAsync(server, "POST", _Base + "policies", new { Name = "coded", Scheme = "ErasureCoding", DataShards = 2, ParityShards = 2, SmallObjectReplicationBelowBytes = 0 }, 201, ct).ConfigureAwait(false), "Id");

            JsonElement set = await SendAsync(server, "PUT", path, new { PolicyId = id }, 200, ct).ConfigureAwait(false);
            Check.Equal("6", Text(set, "OutdatedExtentCount"), "what is there keeps its copies");
            Check.Equal(String.Empty, Text(set, "ReprotectJobId"), "no job");
            set = await SendAsync(server, "PUT", path, new { PolicyId = id, Reprotect = true }, 200, ct).ConfigureAwait(false);
            string job = Text(set, "ReprotectJobId");
            if (job.Length > 0)
            {
                JsonElement done = await WaitAsync(server, _Base + "jobs/" + job, "State", "Completed", ct).ConfigureAwait(false);
                Check.Equal("6", Text(done, "CompletedExtents"), "extents rewritten");
            }
            set = await WaitAsync(server, path, "OutdatedExtentCount", "0", ct).ConfigureAwait(false);
            Check.Equal("coded", Text(set, "PolicyName"), "policy");
            await CheckAsync(server, "data", objects, ct).ConfigureAwait(false);

            await RefusedAsync(server, "DELETE", _Base + "policies/" + id, null, 409, "Conflict", "is used by 1 container(s) and 6 extent(s)", ct).ConfigureAwait(false);
            await SendAsync(server, "PUT", path, new { PolicyId = (string?)null, Reprotect = true }, 200, ct).ConfigureAwait(false);
            await WaitAsync(server, path, "OutdatedExtentCount", "0", ct).ConfigureAwait(false);
            await WaitAsync(server, path, "ReprotectJobId", String.Empty, ct).ConfigureAwait(false);
            await CheckAsync(server, "data", objects, ct).ConfigureAwait(false);
            await SendAsync(server, "DELETE", _Base + "policies/" + id, null, 204, ct).ConfigureAwait(false);
            await RefusedAsync(server, "PUT", path, new { PolicyId = id }, 404, "NotFound", "lists them", ct).ConfigureAwait(false);
            await RefusedAsync(server, "GET", "/v1.0/containers/none/protection", null, 404, "NotFound", "none", ct).ConfigureAwait(false);
        }

        private static async Task CreateAsync(RestTestServer server, List<StorageNodeHarness> storage, CancellationToken ct)
        {
            string id = Text(await SendAsync(server, "POST", _Base + "policies", new { Name = "two", Copies = 2 }, 201, ct).ConfigureAwait(false), "Id");
            await SendAsync(server, "PUT", "/v1.0/containers", new { Name = "data", ProtectionPolicyId = id }, 201, ct).ConfigureAwait(false);
            await WriteAsync(server, "data", 4, ct).ConfigureAwait(false);
            JsonElement protection = await GetAsync(server, "/v1.0/containers/data/protection", ct).ConfigureAwait(false);
            Check.Equal("two 4 0", Text(protection, "PolicyName") + " " + Text(protection, "ExtentCount") + " " + Text(protection, "OutdatedExtentCount"), "protection");
            await RefusedAsync(server, "PUT", "/v1.0/containers", new { Name = "other", ProtectionPolicyId = "pol_none" }, 404, "NotFound", "lists them", ct).ConfigureAwait(false);
            await SendAsync(server, "GET", "/v1.0/containers/other", null, 404, ct).ConfigureAwait(false);
        }

        private static async Task DrainAsync(RestTestServer server, List<StorageNodeHarness> storage, CancellationToken ct)
        {
            Dictionary<string, byte[]> objects = await FillAsync(server, "data", 12, ct).ConfigureAwait(false);
            string first = _Base + "nodes/" + storage[0].Service.StorageNodeId;
            string second = _Base + "nodes/" + storage[1].Service.StorageNodeId;
            await RefusedAsync(server, "POST", first + "/retire", null, 409, "Conflict", "is Healthy. Drain it and wait for Drained", ct).ConfigureAwait(false);
            JsonElement job = await SendAsync(server, "POST", first + "/drain", null, 202, ct).ConfigureAwait(false);
            Check.Equal("Drain OperatorRequest", Text(job, "Kind") + " " + Text(job, "Reason"), "job");
            Check.Equal(Text(job, "Id"), Text(await SendAsync(server, "POST", first + "/drain", null, 202, ct).ConfigureAwait(false), "Id"), "a second request gets the same job");
            await RefusedAsync(server, "POST", second + "/drain", null, 409, "PolicyUnsatisfiable", "would leave 2 hosts, and policy 'default' needs 3", ct).ConfigureAwait(false);
            await RefusedAsync(server, "POST", _Base + "jobs/" + Text(job, "Id") + "/cancel", null, 409, "Conflict", "/undrain", ct).ConfigureAwait(false);

            await WaitAsync(server, first, "State", "Drained", ct).ConfigureAwait(false);
            job = await WaitAsync(server, _Base + "jobs/" + Text(job, "Id"), "State", "Completed", ct).ConfigureAwait(false);
            Check.Equal("100", Text(job, "Progress"), "progress");
            await RefusedAsync(server, "POST", _Base + "jobs/" + Text(job, "Id") + "/retry", null, 409, "Conflict", "is Completed; only a Failed or Cancelled job", ct).ConfigureAwait(false);
            Check.Equal("Retired", Text(await SendAsync(server, "POST", first + "/retire", null, 200, ct).ConfigureAwait(false), "State"), "state");
            await RefusedAsync(server, "POST", first + "/undrain", null, 409, "Conflict", "is Retired and cannot return", ct).ConfigureAwait(false);
            Check.Equal("3", Text(await GetAsync(server, _Base + "nodes", ct).ConfigureAwait(false), "TotalRecords"), "storage nodes in the list");
            Check.Equal("1", Text(await GetAsync(server, _Base + "nodes?state=Retired", ct).ConfigureAwait(false), "TotalRecords"), "retired storage nodes");
            storage[0].Stop();
            await CheckAsync(server, "data", objects, ct).ConfigureAwait(false);
        }

        private static async Task UndrainAsync(RestTestServer server, List<StorageNodeHarness> storage, CancellationToken ct)
        {
            Dictionary<string, byte[]> objects = await FillAsync(server, "data", 8, ct).ConfigureAwait(false);
            string node = _Base + "nodes/" + storage[0].Service.StorageNodeId;
            string job = Text(await SendAsync(server, "POST", node + "/drain", null, 202, ct).ConfigureAwait(false), "Id");
            Check.Equal("Healthy", Text(await SendAsync(server, "POST", node + "/undrain", null, 200, ct).ConfigureAwait(false), "State"), "state");
            string state = Text(await GetAsync(server, _Base + "jobs/" + job, ct).ConfigureAwait(false), "State");
            Check.True(state == "Cancelled" || state == "Completed", "state of the drain: " + state);

            string volume = _Base + "volumes/" + Ids(await GetAsync(server, _Base + "volumes?storageNodeId=" + storage[1].Service.StorageNodeId, ct).ConfigureAwait(false))[0];
            await SendAsync(server, "POST", volume + "/drain", null, 202, ct).ConfigureAwait(false);
            await WaitAsync(server, volume, "State", "Drained", ct).ConfigureAwait(false);
            Check.Equal("Active", Text(await SendAsync(server, "POST", volume + "/undrain", null, 200, ct).ConfigureAwait(false), "State"), "state of the volume");
            await CheckAsync(server, "data", objects, ct).ConfigureAwait(false);
        }

        private static async Task RetireDownAsync(RestTestServer server, List<StorageNodeHarness> storage, CancellationToken ct)
        {
            Dictionary<string, byte[]> objects = await FillAsync(server, "data", 12, ct).ConfigureAwait(false);
            string node = _Base + "nodes/" + storage[0].Service.StorageNodeId;
            long shards = (await storage[0].Client.GetStatusAsync(ct).ConfigureAwait(false)).Volumes.Sum(volume => volume.ShardCount);
            storage[0].Stop();
            await WaitAsync(server, node, "State", "Down", ct).ConfigureAwait(false);
            await WaitAsync(server, _Base + "health", "Status", "Degraded", ct).ConfigureAwait(false);
            await CheckAsync(server, "data", objects, ct).ConfigureAwait(false);

            JsonElement refused = await SendAsync(server, "POST", node + "/retire", null, 409, ct).ConfigureAwait(false);
            Check.Equal("DataLossConfirmationRequired", Text(refused, "Error"), "error");
            Check.Equal(shards.ToString(), Text(refused.GetProperty("Context"), "UnrebuiltShards"), "shards");
            Check.Equal("0", Text(refused.GetProperty("Context"), "LostExtents"), "every extent has other copies");
            Check.Equal("Retired", Text(await SendAsync(server, "POST", node + "/retire?confirmDataLoss=true", null, 200, ct).ConfigureAwait(false), "State"), "state");
            // Nobody waits for a retired storage node, so what it had is rebuilt at once.
            JsonElement health = await WaitAsync(server, _Base + "health", "Status", "Healthy", ct).ConfigureAwait(false);
            Check.Equal(Text(health.GetProperty("Extents"), "Total"), Text(health.GetProperty("Extents"), "FullyProtected"), "protected extents");
            JsonElement jobs = await GetAsync(server, _Base + "jobs?kind=Repair", ct).ConfigureAwait(false);
            Check.True(Ids(jobs).Count > 0, "a repair job");
            await RefusedAsync(server, "POST", _Base + "jobs/" + Ids(jobs)[0] + "/cancel", null, 409, "Conflict", "is a repair and cannot be cancelled", ct).ConfigureAwait(false);
            await CheckAsync(server, "data", objects, ct).ConfigureAwait(false);
        }

        private static async Task RebalanceAsync(RestTestServer server, List<StorageNodeHarness> storage, CancellationToken ct)
        {
            await FillAsync(server, "data", 4, ct).ConfigureAwait(false);
            await RefusedAsync(server, "POST", _Base + "rebalance/plans", new { TolerancePercent = 51 }, 400, "BadRequest", "TolerancePercent: 51 is out of range; use 1 to 50.", ct).ConfigureAwait(false);
            JsonElement plan = await SendAsync(server, "POST", _Base + "rebalance/plans", new { TolerancePercent = 5 }, 202, ct).ConfigureAwait(false);
            string path = _Base + "rebalance/plans/" + Text(plan, "Id");
            await WaitAsync(server, path, "State", "Ready", ct).ConfigureAwait(false);
            await RefusedAsync(server, "POST", path + "/pause", null, 409, "Conflict", "is Ready; pause needs it to be Running.", ct).ConfigureAwait(false);
            string job = Text(await SendAsync(server, "POST", path + "/execute", null, 202, ct).ConfigureAwait(false), "JobId");
            Check.True(job.StartsWith("job_", StringComparison.Ordinal), "job: " + job);
            await WaitAsync(server, path, "State", "Completed", ct).ConfigureAwait(false);
            await WaitAsync(server, _Base + "jobs/" + job, "State", "Completed", ct).ConfigureAwait(false);
            await RefusedAsync(server, "POST", path + "/execute", null, 409, "Conflict", "is Completed; execute needs it to be Ready.", ct).ConfigureAwait(false);
            await RefusedAsync(server, "POST", path + "/retry", null, 409, "Conflict", "has no failed moves", ct).ConfigureAwait(false);
            await GetAsync(server, path + "/moves?state=Failed", ct).ConfigureAwait(false);

            plan = await SendAsync(server, "POST", _Base + "rebalance/plans", new { }, 202, ct).ConfigureAwait(false);
            Check.Equal("Cancelled", Text(await SendAsync(server, "POST", _Base + "rebalance/plans/" + Text(plan, "Id") + "/cancel", null, 200, ct).ConfigureAwait(false), "State"), "state");
            Check.Equal("1", Text(await GetAsync(server, _Base + "rebalance/plans?state=Cancelled", ct).ConfigureAwait(false), "TotalRecords"), "cancelled plans");
        }

        private static async Task OrphansAsync(RestTestServer server, List<StorageNodeHarness> storage, CancellationToken ct)
        {
            string purge = _Base + "orphans/purge";
            Check.Equal("0", Text(await GetAsync(server, _Base + "orphans", ct).ConfigureAwait(false), "TotalRecords"), "orphans");
            await RefusedAsync(server, "POST", purge, new { Confirm = true }, 400, "BadRequest", "OlderThanHours is required", ct).ConfigureAwait(false);
            await RefusedAsync(server, "POST", purge, new { OlderThanHours = 0, Confirm = true }, 400, "BadRequest", "OlderThanHours: 0 is out of range", ct).ConfigureAwait(false);
            await RefusedAsync(server, "POST", purge, new { OlderThanHours = 48, StorageNodeId = "stn_none" }, 404, "NotFound", "stn_none", ct).ConfigureAwait(false);
            JsonElement refused = await SendAsync(server, "POST", purge, new { OlderThanHours = 48 }, 409, ct).ConfigureAwait(false);
            Check.Equal("DataLossConfirmationRequired 0", Text(refused, "Error") + " " + Text(refused.GetProperty("Context"), "Files"), "refusal");
            string job = Text(await SendAsync(server, "POST", purge, new { OlderThanHours = 48, Confirm = true }, 202, ct).ConfigureAwait(false), "Id");
            await WaitAsync(server, _Base + "jobs/" + job, "State", "Completed", ct).ConfigureAwait(false);
        }

        private static async Task ReadErrorAsync(CancellationToken ct)
        {
            List<StorageNodeHarness> storage = new List<StorageNodeHarness>();
            try
            {
                for (int i = 0; i < 2; i++) storage.Add(await StorageNodeHarness.StartAsync("Http", ct, 1, "host" + i, "zone" + i).ConfigureAwait(false));
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Durable, false, true, true, false, settings => Configure(settings, storage), ct).ConfigureAwait(false))
                {
                    string policy = Text(await SendAsync(server, "POST", _Base + "policies", new { Name = "single", Copies = 1 }, 201, ct).ConfigureAwait(false), "Id");
                    await SendAsync(server, "PUT", "/v1.0/containers", new { Name = "photos", RespDatabaseIndex = 5, ProtectionPolicyId = policy, Cache = new { Enabled = false } }, 201, ct).ConfigureAwait(false);
                    string path = "/v1.0/containers/photos/object?key=" + Uri.EscapeDataString("caf\u00e9.jpg");
                    using (ByteArrayContent content = new ByteArrayContent(RandomNumberGenerator.GetBytes(100000)))
                    using (HttpResponseMessage written = await server.Client.PutAsync(path, content, ct).ConfigureAwait(false))
                        Check.True(written.IsSuccessStatusCode, "write: " + await written.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                    // A storage node that is stopped in this process goes on with connections that are open, so the shard goes instead.
                    using (HttpResponseMessage head = await server.Client.SendAsync(new HttpRequestMessage(HttpMethod.Head, path), ct).ConfigureAwait(false))
                    {
                        ShardId shard = new ShardId(head.Headers.GetValues("x-pepperx-extent-id").First(), 0, 1);
                        Check.Equal(1, storage.Count(node => node.Service.Delete(shard)), "storage nodes with the shard");
                    }

                    const string named = "Cannot read object 'caf\u00e9.jpg' in container 'photos': 0 of the 1 shards it needs are readable.";
                    using (HttpResponseMessage read = await server.Client.GetAsync(path, ct).ConfigureAwait(false))
                    {
                        string text = await read.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.Equal(503, (int)read.StatusCode, "REST status");
                        Check.True(text.Contains(named, StringComparison.Ordinal), "REST, with nothing escaped: " + text);
                        Check.False(text.Contains("ext_", StringComparison.Ordinal), "no extent: " + text);
                    }

                    using (ClientWebSocket socket = new ClientWebSocket())
                    {
                        await socket.ConnectAsync(new Uri("ws://127.0.0.1:" + server.WsPort + "/"), ct).ConfigureAwait(false);
                        await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { RequestId = "r", Operation = "ObjectRead", Container = "photos", Key = "caf\u00e9.jpg" }), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
                        byte[] buffer = new byte[65536];
                        WebSocketReceiveResult received = await socket.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                        string text = Encoding.UTF8.GetString(buffer, 0, received.Count);
                        Check.True(text.Contains(named, StringComparison.Ordinal), "WebSocket: " + text);
                    }

                    using (RespPushClient resp = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                    {
                        string selected = await resp.CommandAsync("SELECT", "5").ConfigureAwait(false);
                        Check.True(selected.Contains("OK", StringComparison.Ordinal), "SELECT: " + selected);
                        // The client shows bytes as Latin-1.
                        string text = Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(await resp.CommandAsync("GET", "caf\u00e9.jpg").ConfigureAwait(false)));
                        Check.True(text.Contains("ERR Cannot read object 'caf\u00e9.jpg': 0 of the 1 shards", StringComparison.Ordinal), "RESP, where a container can have another name for the client: " + text);
                    }
                }
            }
            finally
            {
                foreach (StorageNodeHarness node in storage) node.Dispose();
            }
        }

        private static async Task UnreadableAsync(RestTestServer server, List<StorageNodeHarness> storage, CancellationToken ct)
        {
            string policy = Text(await SendAsync(server, "POST", _Base + "policies", new { Name = "single", Copies = 1 }, 201, ct).ConfigureAwait(false), "Id");
            await SendAsync(server, "PUT", "/v1.0/containers", new { Name = "data", ProtectionPolicyId = policy }, 201, ct).ConfigureAwait(false);
            Dictionary<string, byte[]> objects = await WriteAsync(server, "data", 40, ct).ConfigureAwait(false);
            Check.Equal("0", Text(await GetAsync(server, _Base + "unreadable", ct).ConfigureAwait(false), "TotalRecords"), "nothing is unreadable");
            long unreadable = 0;
            foreach (string key in objects.Keys)
                using (HttpResponseMessage response = await server.Client.GetAsync("/v1.0/containers/data/object?key=" + key, ct).ConfigureAwait(false))
                    if (storage[0].FileOf(new ShardId(response.Headers.GetValues("x-pepperx-extent-id").First(), 0, 1)) != null) unreadable++;
            Check.True(unreadable > 1 && unreadable < 40, "objects on the storage node: " + unreadable);
            string node = _Base + "nodes/" + storage[0].Service.StorageNodeId;
            storage[0].Stop();

            // Nobody is told that all data can be read while a storage node does not answer.
            await WaitAsync(server, node, "State", "Suspect", ct).ConfigureAwait(false);
            await WaitAsync(server, _Base + "health", "Status", "Unavailable", ct).ConfigureAwait(false);
            await WaitAsync(server, node, "State", "Down", ct).ConfigureAwait(false);
            JsonElement first = await GetAsync(server, _Base + "unreadable?maxResults=1", ct).ConfigureAwait(false);
            Check.Equal(unreadable + " " + (unreadable - 1), Text(first, "TotalRecords") + " " + Text(first, "RecordsRemaining"), "unreadable objects");
            JsonElement second = await GetAsync(server, _Base + "unreadable?maxResults=1000&continuationToken=" + Text(first, "ContinuationToken"), ct).ConfigureAwait(false);
            Check.Equal("True", Text(second, "EndOfResults"), "end");
            List<JsonElement> all = first.GetProperty("Objects").EnumerateArray().Concat(second.GetProperty("Objects").EnumerateArray()).ToList();
            Check.Equal(unreadable, (long)all.Select(item => Text(item, "Key")).Distinct().Count(), "each object once");
            foreach (JsonElement item in all)
            {
                Check.Equal("Object data True False 0 1", Text(item, "Kind") + " " + Text(item, "Container") + " " + Text(item, "IsCurrent") + " " + Text(item, "IsLost") + " " + Text(item, "ReadableShards") + " " + Text(item, "NeededShards"), "an unreadable object: " + item);
                Check.Equal(objects[Text(item, "Key")].Length.ToString(), Text(item, "SizeBytes"), "size of " + item);
            }
            Check.Equal("0", Text(await GetAsync(server, _Base + "unreadable?isLost=true", ct).ConfigureAwait(false), "TotalRecords"), "nothing is lost yet");
            Check.Equal("0", Text(await GetAsync(server, _Base + "unreadable?container=other", ct).ConfigureAwait(false), "TotalRecords"), "another container");
            await RefusedAsync(server, "GET", _Base + "unreadable?prefix=k", null, 400, "BadRequest", "Prefix does not apply to unreadable objects", ct).ConfigureAwait(false);

            await SendAsync(server, "POST", node + "/retire?confirmDataLoss=true", null, 200, ct).ConfigureAwait(false);
            Check.Equal(unreadable.ToString(), Text(await SendAsync(server, "POST", _Base + "unreadable/enumerate", new { IsLost = true, Container = "data" }, 200, ct).ConfigureAwait(false), "TotalRecords"), "lost objects");
            // No repair waits for what cannot be repaired. The planner looks every few seconds: its first pass after the loss may make one
            // repair, which finds nothing to do and ends. Once it has, further passes leave no job open and make no other one.
            await WaitAsync(server, _Base + "jobs?state=Queued", "TotalRecords", "0", ct).ConfigureAwait(false);
            DateTime planned = DateTime.UtcNow + StorageMaintenance.PassInterval * 1.5;
            while (DateTime.UtcNow < planned && Text(await GetAsync(server, _Base + "jobs", ct).ConfigureAwait(false), "TotalRecords") == "0") await Task.Delay(100, ct).ConfigureAwait(false);
            foreach (string open in new string[] { "Queued", "Running" }) await WaitAsync(server, _Base + "jobs?state=" + open, "TotalRecords", "0", ct).ConfigureAwait(false);
            string made = Text(await GetAsync(server, _Base + "jobs", ct).ConfigureAwait(false), "TotalRecords");
            Check.True(long.Parse(made) <= 1, "one repair at most: " + made);
            DateTime passed = DateTime.UtcNow + StorageMaintenance.PassInterval * 2.5;
            while (DateTime.UtcNow < passed)
            {
                foreach (string open in new string[] { "Queued", "Running" }) Check.Equal("0", Text(await GetAsync(server, _Base + "jobs?state=" + open, ct).ConfigureAwait(false), "TotalRecords"), open + " jobs");
                await Task.Delay(250, ct).ConfigureAwait(false);
            }
            Check.Equal(made, Text(await GetAsync(server, _Base + "jobs", ct).ConfigureAwait(false), "TotalRecords"), "no job is made over and over");

            foreach (JsonElement item in all) await SendAsync(server, "DELETE", "/v1.0/containers/data/object?key=" + Text(item, "Key"), null, 204, ct).ConfigureAwait(false);
            Check.Equal("0", Text(await GetAsync(server, _Base + "unreadable", ct).ConfigureAwait(false), "TotalRecords"), "deleted objects are no longer listed");
            await WaitAsync(server, _Base + "health", "Status", "Healthy", ct).ConfigureAwait(false);
        }

        private static async Task MisspelledAsync(RestTestServer server, List<StorageNodeHarness> storage, CancellationToken ct)
        {
            await FillAsync(server, "data", 1, ct).ConfigureAwait(false);
            string protection = "/v1.0/containers/data/protection";
            await RefusedAsync(server, "POST", _Base + "orphans/purge", new { StorageNode = "stn_x", OlderThanHours = 48, Confirm = true }, 400, "BadRequest", "StorageNode: unknown member; use StorageNodeId, OlderThanHours, Confirm.", ct).ConfigureAwait(false);
            await RefusedAsync(server, "POST", _Base + "policies", new { Name = "x", Copys = 2 }, 400, "BadRequest", "Copys: unknown member", ct).ConfigureAwait(false);
            await RefusedAsync(server, "POST", _Base + "policies", new { Name = "x", Scheme = "Raid" }, 400, "BadRequest", "Scheme must be one of Replication, ErasureCoding.", ct).ConfigureAwait(false);
            await RefusedAsync(server, "POST", _Base + "policies", new { Name = "x", Copies = "two" }, 400, "BadRequest", "Copies must be a whole number.", ct).ConfigureAwait(false);
            await RefusedAsync(server, "PUT", protection, new { Policy = "pol_x" }, 400, "BadRequest", "use PolicyId, Volatile, Reprotect", ct).ConfigureAwait(false);
            await RefusedAsync(server, "PUT", protection, new { policyId = "pol_x" }, 400, "BadRequest", "policyId: unknown member", ct).ConfigureAwait(false);
            await RefusedAsync(server, "PUT", protection, null, 400, "BadRequest", "A body is required", ct).ConfigureAwait(false);
            await RefusedAsync(server, "GET", _Base + "nodes?zoen=a", null, 400, "BadRequest", "zoen: unknown parameter; use ", ct).ConfigureAwait(false);
            await RefusedAsync(server, "POST", _Base + "nodes/enumerate", new { Zoen = "a" }, 400, "BadRequest", "Zoen: unknown member", ct).ConfigureAwait(false);
            await RefusedAsync(server, "GET", _Base + "jobs?continuationToken=x", null, 400, "BadRequest", "ContinuationToken is not one", ct).ConfigureAwait(false);

            string settings = "/v1.0/admin/settings";
            await RefusedAsync(server, "PUT", settings, new { DistributedRepairConcurency = 2 }, 400, "BadRequest", "DistributedRepairConcurency: unknown setting", ct).ConfigureAwait(false);
            await RefusedAsync(server, "PUT", settings, new { DistributedSeeds = new string[0] }, 400, "BadRequest", "cannot be emptied", ct).ConfigureAwait(false);
            await SendAsync(server, "PUT", settings, await GetAsync(server, settings, ct).ConfigureAwait(false), 200, ct).ConfigureAwait(false);
        }

        private static async Task RamAsync(CancellationToken ct)
        {
            List<StorageNodeHarness> storage = new List<StorageNodeHarness>();
            try
            {
                for (int i = 0; i < 3; i++) storage.Add(await StorageNodeHarness.StartAsync(i == 0 ? "Http" : "HttpMemory", ct, 1, "host" + i).ConfigureAwait(false));
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Durable, false, false, false, false, settings => Configure(settings, storage), ct).ConfigureAwait(false))
                {
                    string policies = _Base + "policies";
                    JsonElement first = (await GetAsync(server, policies + "?isDefault=true", ct).ConfigureAwait(false)).GetProperty("Objects")[0];
                    if (Text(first, "Copies") != "1") await SendAsync(server, "PUT", policies + "/" + Text(first, "Id"), new { Copies = 1 }, 200, ct).ConfigureAwait(false);
                    await SendAsync(server, "PUT", "/v1.0/containers", new { Name = "scratch" }, 201, ct).ConfigureAwait(false);
                    string policy = Text(await SendAsync(server, "POST", policies, new { Name = "two", Copies = 2 }, 201, ct).ConfigureAwait(false), "Id");
                    string protection = "/v1.0/containers/scratch/protection";
                    await RefusedAsync(server, "PUT", protection, new { PolicyId = policy }, 409, "PolicyUnsatisfiable", "Volatile set to true", ct).ConfigureAwait(false);
                    await RefusedAsync(server, "PUT", policies + "/" + policy, new { IsDefault = true }, 409, "PolicyUnsatisfiable", "keeps its shards on disks", ct).ConfigureAwait(false);
                    JsonElement set = await SendAsync(server, "PUT", protection, new { PolicyId = policy, Volatile = true }, 200, ct).ConfigureAwait(false);
                    Check.Equal("two True", Text(set, "PolicyName") + " " + Text(set, "Volatile"), "protection");
                    await RefusedAsync(server, "PUT", protection, new { PolicyId = policy }, 409, "PolicyUnsatisfiable", "Volatile set to true", ct).ConfigureAwait(false);
                }
            }
            finally
            {
                foreach (StorageNodeHarness node in storage) node.Dispose();
            }
        }

        private static async Task ProtocolsAsync(CancellationToken ct)
        {
            List<StorageNodeHarness> storage = new List<StorageNodeHarness>();
            try
            {
                for (int i = 0; i < 4; i++) storage.Add(await StorageNodeHarness.StartAsync("Http", ct, 1, "host" + i).ConfigureAwait(false));
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Durable, false, false, true, true, settings => Configure(settings, storage), ct).ConfigureAwait(false))
                {
                    await FillAsync(server, "data", 3, ct).ConfigureAwait(false);
                    string node = storage[0].Service.StorageNodeId;
                    string volume = Ids(await GetAsync(server, _Base + "volumes?storageNodeId=" + storage[1].Service.StorageNodeId, ct).ConfigureAwait(false))[0];
                    using (ClientWebSocket ws = await AnalyticsTestApi.WebsocketAsync(server, ct).ConfigureAwait(false))
                    {
                        JsonElement nameless = await AnalyticsTestApi.WsCallAsync(ws, "{\"RequestId\":\"n\",\"Operatoin\":\"StorageHealth\"}", ct).ConfigureAwait(false);
                        Check.Equal("400 Operation is required.", Text(nameless, "StatusCode") + " " + Text(nameless.GetProperty("Error"), "Message"), "no operation");
                        await OperateAsync(ws, "StorageNodeList", null, new { Zoen = "a" }, 400, ct).ConfigureAwait(false);
                        Check.Equal("5", Text(await OperateAsync(ws, "AdminCluster", null, null, 200, ct).ConfigureAwait(false), "TotalRecords"), "members");
                        Check.Equal("Healthy", Text(await OperateAsync(ws, "StorageHealth", null, null, 200, ct).ConfigureAwait(false), "Status"), "health");
                        Check.Equal("4", Text(await OperateAsync(ws, "StorageNodeList", null, new { State = "Healthy" }, 200, ct).ConfigureAwait(false), "TotalRecords"), "storage nodes");
                        Check.Equal(node, Text(await OperateAsync(ws, "StorageNodeRead", node, null, 200, ct).ConfigureAwait(false), "Id"), "storage node");
                        string job = Text(await OperateAsync(ws, "StorageNodeDrain", node, null, 202, ct).ConfigureAwait(false), "Id");
                        Check.Equal(job, Text(await OperateAsync(ws, "StorageJobRead", job, null, 200, ct).ConfigureAwait(false), "Id"), "job");
                        Check.Equal("1", Text(await OperateAsync(ws, "StorageJobList", null, new { Kind = "Drain" }, 200, ct).ConfigureAwait(false), "TotalRecords"), "drains");
                        await OperateAsync(ws, "StorageJobCancel", job, null, 409, ct).ConfigureAwait(false);
                        await OperateAsync(ws, "StorageNodeUndrain", node, null, 200, ct).ConfigureAwait(false);
                        await OperateAsync(ws, "StorageNodeRetire", node, new { ConfirmDataLoss = true }, 409, ct).ConfigureAwait(false);
                        Check.Equal("4", Text(await OperateAsync(ws, "StorageVolumeList", null, null, 200, ct).ConfigureAwait(false), "TotalRecords"), "volumes");
                        Check.Equal(volume, Text(await OperateAsync(ws, "StorageVolumeRead", volume, null, 200, ct).ConfigureAwait(false), "Id"), "volume");
                        await OperateAsync(ws, "StorageVolumeDrain", volume, null, 202, ct).ConfigureAwait(false);
                        await OperateAsync(ws, "StorageVolumeUndrain", volume, null, 200, ct).ConfigureAwait(false);
                        await OperateAsync(ws, "StorageVolumeRetire", volume, null, 409, ct).ConfigureAwait(false);
                        JsonElement wide = await AnalyticsTestApi.WsCallAsync(ws, "{\"RequestId\":\"w\",\"Operation\":\"ProtectionPolicyCreate\",\"Body\":{\"Name\":\"wide\",\"Scheme\":\"ErasureCoding\",\"DataShards\":4,\"ParityShards\":2}}", ct).ConfigureAwait(false);
                        Check.Equal("6", Text(wide.GetProperty("Error").GetProperty("Context"), "RequiredDomains"), "an error carries its context");
                        string policy = Text(await OperateAsync(ws, "ProtectionPolicyCreate", null, new { Name = "two", Copies = 2 }, 201, ct).ConfigureAwait(false), "Id");
                        Check.Equal("two", Text(await OperateAsync(ws, "ProtectionPolicyRead", policy, null, 200, ct).ConfigureAwait(false), "Name"), "policy");
                        Check.Equal("4", Text(await OperateAsync(ws, "ProtectionPolicyUpdate", policy, new { Copies = 4 }, 200, ct).ConfigureAwait(false), "Copies"), "copies");
                        Check.Equal("2", Text(await OperateAsync(ws, "ProtectionPolicyList", null, null, 200, ct).ConfigureAwait(false), "TotalRecords"), "policies");
                        Check.Equal("two", Text(await OperateAsync(ws, "ContainerProtectionUpdate", null, new { PolicyId = policy }, 200, ct).ConfigureAwait(false), "PolicyName"), "policy of the container");
                        Check.Equal("False", Text(await OperateAsync(ws, "ContainerProtectionRead", null, null, 200, ct).ConfigureAwait(false), "IsInherited"), "inherited");
                        await OperateAsync(ws, "ProtectionPolicyDelete", policy, null, 409, ct).ConfigureAwait(false);
                        await OperateAsync(ws, "StorageJobRetry", "job_none", null, 404, ct).ConfigureAwait(false);
                        Check.Equal("0", Text(await OperateAsync(ws, "OrphanShardList", null, null, 200, ct).ConfigureAwait(false), "TotalRecords"), "orphans");
                        Check.Equal("0", Text(await OperateAsync(ws, "UnreadableObjectList", null, new { IsLost = true }, 200, ct).ConfigureAwait(false), "TotalRecords"), "unreadable objects");
                        await OperateAsync(ws, "OrphanShardPurge", null, new { OlderThanHours = 48 }, 409, ct).ConfigureAwait(false);
                        string plan = Text(await OperateAsync(ws, "RebalancePlanCreate", null, null, 202, ct).ConfigureAwait(false), "Id");
                        await WaitAsync(server, _Base + "rebalance/plans/" + plan, "State", "Ready", ct).ConfigureAwait(false);
                        Check.Equal("Ready", Text(await OperateAsync(ws, "RebalancePlanRead", plan, null, 200, ct).ConfigureAwait(false), "State"), "plan");
                        Check.Equal("1", Text(await OperateAsync(ws, "RebalancePlanList", null, null, 200, ct).ConfigureAwait(false), "TotalRecords"), "plans");
                        await OperateAsync(ws, "RebalanceMoveList", plan, null, 200, ct).ConfigureAwait(false);
                        foreach (string refused in new string[] { "RebalancePlanPause", "RebalancePlanResume", "RebalancePlanRetry" }) await OperateAsync(ws, refused, plan, null, 409, ct).ConfigureAwait(false);
                        await OperateAsync(ws, "RebalancePlanCancel", plan, null, 200, ct).ConfigureAwait(false);
                        await OperateAsync(ws, "RebalancePlanExecute", plan, null, 409, ct).ConfigureAwait(false);
                        await OperateAsync(ws, "StorageNodeRead", null, null, 400, ct).ConfigureAwait(false);
                    }

                    Check.Equal("Durable", Text(AnalyticsTestApi.McpResult(await AnalyticsTestApi.McpHttpAsync(server, "pepperx_storage_health", "{}", ct).ConfigureAwait(false)), "Mode"), "health over MCP");
                    Check.Equal("4", Text(AnalyticsTestApi.McpResult(await AnalyticsTestApi.McpHttpAsync(server, "pepperx_cluster", "{\"role\":\"StorageNode\",\"maxResults\":2}", ct).ConfigureAwait(false)), "TotalRecords"), "cluster over MCP");
                    Check.Equal("2", Text(AnalyticsTestApi.McpResult(await AnalyticsTestApi.McpTcpAsync(server, "pepperx_storage_policy_list", "{}", ct).ConfigureAwait(false)), "TotalRecords"), "policies over MCP");
                    Check.Equal("2", Text(AnalyticsTestApi.McpResult(await AnalyticsTestApi.McpTcpAsync(server, "pepperx_storage_job_list", "{\"kind\":\"Drain\",\"skip\":1}", ct).ConfigureAwait(false)), "TotalRecords"), "jobs over MCP");
                    string wrong = await AnalyticsTestApi.McpTcpAsync(server, "pepperx_storage_job_list", "{\"kind\":\"Scrub\"}", ct).ConfigureAwait(false);
                    Check.True(wrong.Contains("kind must be one of", StringComparison.Ordinal), "a kind that does not exist: " + wrong);
                }
            }
            finally
            {
                foreach (StorageNodeHarness node in storage) node.Dispose();
            }
        }

        private static async Task<JsonElement> OperateAsync(ClientWebSocket ws, string operation, string? key, object? body, int status, CancellationToken ct)
        {
            JsonElement answer = await AnalyticsTestApi.WsCallAsync(ws, JsonSerializer.Serialize(new { RequestId = operation, Operation = operation, Container = "data", Key = key, Body = body }), ct).ConfigureAwait(false);
            Check.Equal(status.ToString(), Text(answer, "StatusCode"), operation + " answered: " + answer);
            return answer.TryGetProperty("Result", out JsonElement result) ? result : default;
        }

        private static async Task MemoryAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Memory, false, false, false, false, null, ct).ConfigureAwait(false))
            {
                await FillAsync(server, "data", 3, ct).ConfigureAwait(false);
                Check.Equal("2", Text(await GetAsync(server, "/v1.0/admin/cluster", ct).ConfigureAwait(false), "TotalRecords"), "members");
                JsonElement node = (await GetAsync(server, _Base + "nodes", ct).ConfigureAwait(false)).GetProperty("Objects")[0];
                JsonElement capacity = (await GetAsync(server, _Base + "health", ct).ConfigureAwait(false)).GetProperty("Capacity");
                Check.True(capacity.GetProperty("UsableFreeBytes").GetInt64() > 0, "space left: " + capacity);
                Check.Equal("Memory True Healthy", Text(node, "Backend") + " " + Text(node, "IsInProcess") + " " + Text(node, "State"), "storage node");
                Check.True(node.GetProperty("UsedBytes").GetInt64() > 150000, "bytes used");
                string volume = Ids(await GetAsync(server, _Base + "volumes", ct).ConfigureAwait(false))[0];
                JsonElement health = await GetAsync(server, _Base + "health", ct).ConfigureAwait(false);
                Check.Equal("Memory Healthy 3", Text(health, "Mode") + " " + Text(health, "Status") + " " + Text(health.GetProperty("Extents"), "Total"), "health");
                string policy = Ids(await GetAsync(server, _Base + "policies", ct).ConfigureAwait(false))[0];
                Check.Equal("3", Text(await GetAsync(server, "/v1.0/containers/data/protection", ct).ConfigureAwait(false), "ExtentCount"), "protection of a container");
                foreach (string empty in new string[] { "jobs", "orphans", "unreadable", "rebalance/plans" }) Check.Equal("0", Text(await GetAsync(server, _Base + empty, ct).ConfigureAwait(false), "TotalRecords"), empty);

                foreach (string path in new string[] { "nodes/" + Text(node, "Id") + "/drain", "nodes/" + Text(node, "Id") + "/undrain", "nodes/" + Text(node, "Id") + "/retire", "volumes/" + volume + "/drain", "volumes/" + volume + "/undrain", "volumes/" + volume + "/retire",
                    "jobs/job_x/retry", "jobs/job_x/cancel", "rebalance/plans/rbp_x/execute", "rebalance/plans/rbp_x/pause", "rebalance/plans/rbp_x/resume", "rebalance/plans/rbp_x/cancel", "rebalance/plans/rbp_x/retry" })
                    await RefusedAsync(server, "POST", _Base + path, null, 409, "NotSupportedInMode", "Changes need Durable mode", ct).ConfigureAwait(false);
                await RefusedAsync(server, "POST", _Base + "policies", new { Name = "x" }, 409, "NotSupportedInMode", "Changes need Durable mode", ct).ConfigureAwait(false);
                await RefusedAsync(server, "PUT", _Base + "policies/" + policy, new { Copies = 2 }, 409, "NotSupportedInMode", "Changes need Durable mode", ct).ConfigureAwait(false);
                await RefusedAsync(server, "DELETE", _Base + "policies/" + policy, null, 409, "NotSupportedInMode", "Changes need Durable mode", ct).ConfigureAwait(false);
                await RefusedAsync(server, "POST", _Base + "rebalance/plans", new { }, 409, "NotSupportedInMode", "Changes need Durable mode", ct).ConfigureAwait(false);
                await RefusedAsync(server, "POST", _Base + "orphans/purge", new { OlderThanHours = 48, Confirm = true }, 409, "NotSupportedInMode", "Changes need Durable mode", ct).ConfigureAwait(false);
                await RefusedAsync(server, "PUT", "/v1.0/containers/data/protection", new { PolicyId = policy }, 409, "NotSupportedInMode", "Changes need Durable mode", ct).ConfigureAwait(false);
                await RefusedAsync(server, "PUT", "/v1.0/containers", new { Name = "other", ProtectionPolicyId = policy }, 409, "NotSupportedInMode", "Changes need Durable mode", ct).ConfigureAwait(false);
            }
        }

        private static async Task JobsAsync(CancellationToken ct)
        {
            // No rename worker on this controller, so the Rename job stays open until the test runs it.
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Durable, false, false, true, true, settings => settings.Files.RenameWorkers = 0, ct).ConfigureAwait(false))
            {
                await SendAsync(server, "PUT", "/v1.0/containers", new { Name = "moves" }, 201, ct).ConfigureAwait(false);
                await SendAsync(server, "PUT", "/v1.0/containers", new { Name = "still" }, 201, ct).ConfigureAwait(false);
                foreach (string key in new string[] { "a/x", "a/y" })
                {
                    using (ByteArrayContent content = new ByteArrayContent(Encoding.UTF8.GetBytes(key)))
                    using (HttpResponseMessage response = await server.Client.PutAsync("/v1.0/containers/moves/object?key=" + Uri.EscapeDataString(key), content, ct).ConfigureAwait(false))
                        Check.Equal(201, (int)response.StatusCode, "write " + key);
                }

                NpgsqlDataSource database = server.Server.DurableEngine!.Pg.DataSource;
                string containerId = (string)(await ScalarAsync(database, "SELECT id FROM containers WHERE name = 'moves';", ct).ConfigureAwait(false))!;
                await ScalarAsync(database, "SELECT pepperx_fs_rename('" + containerId + "', convert_to('a', 'UTF8'), convert_to('b', 'UTF8'), false);", ct).ConfigureAwait(false);

                // The list, its filters, and what is refused.
                JsonElement page = await GetAsync(server, _Jobs + "?kind=Rename", ct).ConfigureAwait(false);
                Check.Equal("1", Text(page, "TotalRecords"), "one Rename job: " + page);
                JsonElement job = page.GetProperty("Objects")[0];
                string id = Text(job, "Id");
                Check.True(id.StartsWith("job_", StringComparison.Ordinal), "identifier " + id);
                Check.Equal("Rename moves Queued keys False", Text(job, "Kind") + " " + Text(job, "ContainerName") + " " + Text(job, "State") + " " + Text(job, "Unit") + " " + Text(job, "Cancellable"), "the job");
                Check.True(Ids(await GetAsync(server, _Jobs, ct).ConfigureAwait(false)).Contains(id), "listed without a filter");
                Check.Equal("1", Text(await GetAsync(server, _Jobs + "?kind=Rename&state=Queued&container=moves", ct).ConfigureAwait(false), "TotalRecords"), "filtered by kind, state, and container");
                Check.Equal("0", Text(await GetAsync(server, _Jobs + "?container=still", ct).ConfigureAwait(false), "TotalRecords"), "another container");
                Check.Equal("0", Text(await GetAsync(server, _Jobs + "?container=nowhere", ct).ConfigureAwait(false), "TotalRecords"), "a container that does not exist");
                Check.Equal("0", Text(await GetAsync(server, _Jobs + "?kind=Rename&state=Failed", ct).ConfigureAwait(false), "TotalRecords"), "another state");
                Check.Equal("0", Text(await GetAsync(server, _Jobs + "?kind=DeferredDelete", ct).ConfigureAwait(false), "TotalRecords"), "another kind");
                Check.Equal("0", Text(await GetAsync(server, _Jobs + "?parentJobId=job_none", ct).ConfigureAwait(false), "TotalRecords"), "another parent");
                Check.Equal("1", Text(await SendAsync(server, "POST", _Jobs + "/enumerate", new { Kind = "Rename", State = "Queued", Container = "moves" }, 200, ct).ConfigureAwait(false), "TotalRecords"), "enumerated with a body");
                await RefusedAsync(server, "GET", _Jobs + "?state=Sleeping", null, 400, "BadRequest", "state must be one of", ct).ConfigureAwait(false);
                await RefusedAsync(server, "GET", _Jobs + "?colour=blue", null, 400, "BadRequest", "colour: unknown parameter", ct).ConfigureAwait(false);
                await SendAsync(server, "POST", _Jobs + "/enumerate", new { Stat = "Queued" }, 400, ct).ConfigureAwait(false);

                // The kinds and the summary: the fixed segments are not taken as an identifier.
                JsonElement kinds = await GetAsync(server, _Jobs + "/kinds", ct).ConfigureAwait(false);
                Dictionary<string, JsonElement> byKind = kinds.EnumerateArray().ToDictionary(kind => Text(kind, "Kind"), kind => kind, StringComparer.Ordinal);
                Check.Equal("False keys", Text(byKind["Rename"], "Cancellable") + " " + Text(byKind["Rename"], "Unit"), "the Rename kind");
                Check.Equal("False", Text(byKind["DeferredDelete"], "Cancellable"), "the DeferredDelete kind");
                Check.Equal("True False", Text(byKind["ExpirySweep"], "Cancellable") + " " + Text(byKind["ExpirySweep"], "Storage"), "the ExpirySweep kind");
                Check.Equal("False True", Text(byKind["Repair"], "Cancellable") + " " + Text(byKind["Repair"], "Storage"), "a storage kind");
                JsonElement summary = await GetAsync(server, _Jobs + "/summary", ct).ConfigureAwait(false);
                JsonElement renames = KindOf(summary, "Rename");
                Check.Equal("1 0 0", Text(renames, "Queued") + " " + Text(renames, "Running") + " " + Text(renames, "Failed"), "summary: " + summary);
                Check.True(summary.GetProperty("Pending").GetInt64() >= 1, "pending: " + summary);

                // Read, 404, and the actions that do not apply.
                Check.Equal(id, Text(await GetAsync(server, _Jobs + "/" + id, ct).ConfigureAwait(false), "Id"), "read");
                await RefusedAsync(server, "GET", _Jobs + "/job_none", null, 404, "NotFound", "job_none", ct).ConfigureAwait(false);
                await RefusedAsync(server, "POST", _Jobs + "/job_none/cancel", null, 404, "NotFound", "job_none", ct).ConfigureAwait(false);
                await RefusedAsync(server, "POST", _Jobs + "/job_none/retry", null, 404, "NotFound", "job_none", ct).ConfigureAwait(false);
                await RefusedAsync(server, "POST", _Jobs + "/" + id + "/cancel", null, 409, "Conflict", "cannot be cancelled", ct).ConfigureAwait(false);
                await RefusedAsync(server, "POST", _Jobs + "/" + id + "/retry", null, 409, "Conflict", "only a Failed job is retried", ct).ConfigureAwait(false);

                await ScalarAsync(database, "UPDATE storage_jobs SET state = 'Failed', attempts = " + _FailedAttempts + ", error = 'disk full', node_id = NULL, claimed_until_utc = NULL WHERE id = '" + id + "' AND kind = 'Rename';", ct).ConfigureAwait(false);
                JsonElement failed = await GetAsync(server, _Jobs + "/" + id, ct).ConfigureAwait(false);
                Check.Equal("Failed " + _FailedAttempts + " disk full", Text(failed, "State") + " " + Text(failed, "Attempts") + " " + Text(failed, "Error"), "a failed job");
                Check.Equal("1", Text(KindOf(await GetAsync(server, _Jobs + "/summary", ct).ConfigureAwait(false), "Rename"), "Failed"), "failed in the summary");
                Check.Equal("1", Text(await GetAsync(server, _Jobs + "?state=Failed&kind=Rename", ct).ConfigureAwait(false), "TotalRecords"), "listed as Failed");

                using (ClientWebSocket ws = await AnalyticsTestApi.WebsocketAsync(server, ct).ConfigureAwait(false))
                {
                    Check.Equal("1", Text(await OperateAsync(ws, "JobList", null, new { Kind = "Rename", State = "Failed" }, 200, ct).ConfigureAwait(false), "TotalRecords"), "listed over WebSocket");
                    await OperateAsync(ws, "JobList", null, new { Stat = "Failed" }, 400, ct).ConfigureAwait(false);
                    Check.Equal("Failed", Text(await OperateAsync(ws, "JobRead", id, null, 200, ct).ConfigureAwait(false), "State"), "read over WebSocket");
                    Check.Equal("1", Text(KindOf(await OperateAsync(ws, "JobSummary", null, null, 200, ct).ConfigureAwait(false), "Rename"), "Failed"), "summary over WebSocket");
                    Check.True((await OperateAsync(ws, "JobKindList", null, null, 200, ct).ConfigureAwait(false)).EnumerateArray().Any(kind => Text(kind, "Kind") == "Rename"), "kinds over WebSocket");
                    await OperateAsync(ws, "JobRead", "job_none", null, 404, ct).ConfigureAwait(false);
                    await OperateAsync(ws, "JobRead", null, null, 400, ct).ConfigureAwait(false);
                    await OperateAsync(ws, "JobCancel", id, null, 409, ct).ConfigureAwait(false);
                    JsonElement retried = await OperateAsync(ws, "JobRetry", id, null, 202, ct).ConfigureAwait(false);
                    Check.Equal("Queued", Text(retried, "State"), "queued again over WebSocket");
                    await OperateAsync(ws, "JobRetry", id, null, 409, ct).ConfigureAwait(false);
                }

                Check.Equal("1", Text(AnalyticsTestApi.McpResult(await AnalyticsTestApi.McpHttpAsync(server, "pepperx_job_list", "{\"kind\":\"Rename\",\"state\":\"Queued\",\"container\":\"moves\"}", ct).ConfigureAwait(false)), "TotalRecords"), "listed over MCP");
                Check.Equal(id, Text(AnalyticsTestApi.McpResult(await AnalyticsTestApi.McpTcpAsync(server, "pepperx_job_get", "{\"id\":\"" + id + "\"}", ct).ConfigureAwait(false)), "Id"), "read over MCP");
                Check.Equal("1", Text(KindOf(AnalyticsTestApi.McpResult(await AnalyticsTestApi.McpTcpAsync(server, "pepperx_job_summary", "{}", ct).ConfigureAwait(false)), "Rename"), "Queued"), "summary over MCP");
                Check.True(AnalyticsTestApi.McpResult(await AnalyticsTestApi.McpTcpAsync(server, "pepperx_job_kinds", "{}", ct).ConfigureAwait(false)).EnumerateArray().Any(kind => Text(kind, "Kind") == "ExpirySweep"), "kinds over MCP");
                string wrong = await AnalyticsTestApi.McpTcpAsync(server, "pepperx_job_list", "{\"state\":\"Sleeping\"}", ct).ConfigureAwait(false);
                Check.True(wrong.Contains("state must be one of", StringComparison.Ordinal), "a state that does not exist: " + wrong);
                string refused = await AnalyticsTestApi.McpTcpAsync(server, "pepperx_job_cancel", "{\"id\":\"" + id + "\"}", ct).ConfigureAwait(false);
                Check.True(refused.Contains("cannot be cancelled", StringComparison.Ordinal), "a Rename job is not cancelled over MCP: " + refused);
                string again = await AnalyticsTestApi.McpTcpAsync(server, "pepperx_job_retry", "{\"id\":\"" + id + "\"}", ct).ConfigureAwait(false);
                Check.True(again.Contains("only a Failed job is retried", StringComparison.Ordinal), "a Queued job is not retried over MCP: " + again);

                // The job runs to the end and stays listed as Completed; reads see the new names.
                Check.True(await server.Server.StorageAdmin!.JobHost.RunPendingAsync(PepperX.Core.Jobs.JobKinds.Rename, ct).ConfigureAwait(false) >= 1, "the job ran");
                JsonElement done = await GetAsync(server, _Jobs + "/" + id, ct).ConfigureAwait(false);
                Check.Equal("Completed False", Text(done, "State") + " " + Text(done, "Cancellable"), "completed: " + done);
                Check.Equal("a/x", Encoding.UTF8.GetString(await server.Client.GetByteArrayAsync("/v1.0/containers/moves/object?key=b/x", ct).ConfigureAwait(false)), "the object written as a/x reads as b/x");

                await ScheduleChecksAsync(server, ct).ConfigureAwait(false);

                // Liveness loops of this controller.
                JsonElement loops = await WaitForNameAsync(server, _Jobs + "/liveness", "jobs.monitor", ct).ConfigureAwait(false);
                List<string> names = loops.EnumerateArray().Select(loop => Text(loop, "Name")).ToList();
                foreach (string name in new string[] { "jobs.scheduler", "jobs.monitor", "files.handle-lease" }) Check.True(names.Contains(name), name + " is listed: " + loops);
                Check.True(loops.EnumerateArray().All(loop => Enum.TryParse(Text(loop, "State"), out PepperX.Core.Enums.LivenessStateEnum _)), "every loop has a state: " + loops);
                using (ClientWebSocket ws = await AnalyticsTestApi.WebsocketAsync(server, ct).ConfigureAwait(false))
                    Check.Equal(names.Count, (await OperateAsync(ws, "LivenessList", null, null, 200, ct).ConfigureAwait(false)).GetArrayLength(), "liveness over WebSocket");
                Check.True(AnalyticsTestApi.McpResult(await AnalyticsTestApi.McpTcpAsync(server, "pepperx_liveness_list", "{}", ct).ConfigureAwait(false)).EnumerateArray().Any(loop => Text(loop, "Name") == "jobs.scheduler"), "liveness over MCP");
            }
        }

        private static async Task ScheduleChecksAsync(RestTestServer server, CancellationToken ct)
        {
            // The job host creates the schedules of its kinds once it started.
            JsonElement schedules = await WaitForNameAsync(server, _Jobs + "/schedules", "expiry-sweep", ct).ConfigureAwait(false);
            Check.True(schedules.EnumerateArray().Any(schedule => Text(schedule, "Name") == "expiry-sweep"), "the expiry-sweep schedule is listed: " + schedules);
            JsonElement sweep = schedules.EnumerateArray().First(schedule => Text(schedule, "Name") == "expiry-sweep");
            string scheduleId = Text(sweep, "Id");
            Check.Equal("ExpirySweep False", Text(sweep, "Kind") + " " + Text(sweep, "Overridden"), "the expiry-sweep schedule: " + sweep);
            string defaultEnabled = Text(sweep, "Enabled");
            string defaultInterval = Text(sweep, "IntervalSeconds");
            Check.Equal(scheduleId, Text(await GetAsync(server, _Jobs + "/schedules/expiry-sweep", ct).ConfigureAwait(false), "Id"), "read by name");
            Check.Equal("expiry-sweep", Text(await GetAsync(server, _Jobs + "/schedules/" + scheduleId, ct).ConfigureAwait(false), "Name"), "read by identifier");
            await RefusedAsync(server, "GET", _Jobs + "/schedules/nothing", null, 404, "NotFound", "nothing", ct).ConfigureAwait(false);
            await RefusedAsync(server, "PUT", _Jobs + "/schedules/nothing", new { Enabled = true }, 404, "NotFound", "nothing", ct).ConfigureAwait(false);
            await RefusedAsync(server, "POST", _Jobs + "/schedules/nothing/run", null, 404, "NotFound", "nothing", ct).ConfigureAwait(false);

            JsonElement changed = await SendAsync(server, "PUT", _Jobs + "/schedules/expiry-sweep", new { IntervalSeconds = _NewInterval }, 200, ct).ConfigureAwait(false);
            Check.Equal(_NewInterval + "  True", Text(changed, "IntervalSeconds") + " " + Text(changed, "Cron") + " " + Text(changed, "Overridden"), "a new interval: " + changed);
            await RefusedAsync(server, "PUT", _Jobs + "/schedules/expiry-sweep", new { Cron = "every minute" }, 400, "BadRequest", String.Empty, ct).ConfigureAwait(false);
            await RefusedAsync(server, "PUT", _Jobs + "/schedules/expiry-sweep", new { Cron = "61 * * * *" }, 400, "BadRequest", String.Empty, ct).ConfigureAwait(false);
            await RefusedAsync(server, "PUT", _Jobs + "/schedules/expiry-sweep", new { IntervalSeconds = 0 }, 400, "BadRequest", "IntervalSeconds must be", ct).ConfigureAwait(false);
            await RefusedAsync(server, "PUT", _Jobs + "/schedules/expiry-sweep", new { IntervalSeconds = 60, Cron = "* * * * *" }, 400, "BadRequest", "not both", ct).ConfigureAwait(false);
            await RefusedAsync(server, "PUT", _Jobs + "/schedules/expiry-sweep", new { Reset = true, Enabled = false }, 400, "BadRequest", "Reset", ct).ConfigureAwait(false);
            await RefusedAsync(server, "PUT", _Jobs + "/schedules/expiry-sweep", new { }, 400, "BadRequest", "Give Enabled", ct).ConfigureAwait(false);
            await SendAsync(server, "PUT", _Jobs + "/schedules/expiry-sweep", new { Interval = 60 }, 400, ct).ConfigureAwait(false);
            JsonElement cron = await SendAsync(server, "PUT", _Jobs + "/schedules/expiry-sweep", new { Cron = "*/5 * * * *" }, 200, ct).ConfigureAwait(false);
            Check.Equal(" */5 * * * *", Text(cron, "IntervalSeconds") + " " + Text(cron, "Cron"), "a cron expression replaces the interval: " + cron);
            Check.Equal("False", Text(await SendAsync(server, "PUT", _Jobs + "/schedules/expiry-sweep", new { Enabled = false }, 200, ct).ConfigureAwait(false), "Enabled"), "disabled");
            JsonElement reset = await SendAsync(server, "PUT", _Jobs + "/schedules/expiry-sweep", new { Reset = true }, 200, ct).ConfigureAwait(false);
            Check.Equal(defaultEnabled + " " + defaultInterval + "  False", Text(reset, "Enabled") + " " + Text(reset, "IntervalSeconds") + " " + Text(reset, "Cron") + " " + Text(reset, "Overridden"), "reset to the defaults: " + reset);

            JsonElement run = await SendAsync(server, "POST", _Jobs + "/schedules/expiry-sweep/run", null, 202, ct).ConfigureAwait(false);
            string runId = Text(run, "Id");
            Check.Equal("ExpirySweep " + scheduleId, Text(run, "Kind") + " " + Text(run, "ScheduleId"), "run now: " + run);
            Check.True(Ids(await GetAsync(server, _Jobs + "?scheduleId=" + scheduleId, ct).ConfigureAwait(false)).Contains(runId), "the run is listed by its schedule");
            Check.True(Ids(await SendAsync(server, "POST", _Jobs + "/enumerate", new { Kind = "ExpirySweep", ScheduleId = scheduleId }, 200, ct).ConfigureAwait(false)).Contains(runId), "the run is enumerated by kind and schedule");

            using (ClientWebSocket ws = await AnalyticsTestApi.WebsocketAsync(server, ct).ConfigureAwait(false))
            {
                Check.True((await OperateAsync(ws, "JobScheduleList", null, null, 200, ct).ConfigureAwait(false)).EnumerateArray().Any(schedule => Text(schedule, "Id") == scheduleId), "schedules over WebSocket");
                Check.Equal(scheduleId, Text(await OperateAsync(ws, "JobScheduleRead", "expiry-sweep", null, 200, ct).ConfigureAwait(false), "Id"), "a schedule over WebSocket");
                await OperateAsync(ws, "JobScheduleRead", "nothing", null, 404, ct).ConfigureAwait(false);
                Check.Equal(_NewInterval.ToString(), Text(await OperateAsync(ws, "JobScheduleUpdate", "expiry-sweep", new { IntervalSeconds = _NewInterval }, 200, ct).ConfigureAwait(false), "IntervalSeconds"), "changed over WebSocket");
                await OperateAsync(ws, "JobScheduleUpdate", "expiry-sweep", null, 400, ct).ConfigureAwait(false);
                await OperateAsync(ws, "JobScheduleUpdate", "expiry-sweep", new { Cron = "nonsense" }, 400, ct).ConfigureAwait(false);
                Check.Equal(scheduleId, Text(await OperateAsync(ws, "JobScheduleRun", "expiry-sweep", null, 202, ct).ConfigureAwait(false), "ScheduleId"), "run over WebSocket");
            }

            Check.True(AnalyticsTestApi.McpResult(await AnalyticsTestApi.McpTcpAsync(server, "pepperx_job_schedule_list", "{}", ct).ConfigureAwait(false)).EnumerateArray().Any(schedule => Text(schedule, "Name") == "expiry-sweep"), "schedules over MCP");
            Check.Equal(_McpInterval.ToString(), Text(AnalyticsTestApi.McpResult(await AnalyticsTestApi.McpTcpAsync(server, "pepperx_job_schedule_update", "{\"schedule\":\"expiry-sweep\",\"intervalSeconds\":" + _McpInterval + "}", ct).ConfigureAwait(false)), "IntervalSeconds"), "changed over MCP");
            Check.Equal(scheduleId, Text(AnalyticsTestApi.McpResult(await AnalyticsTestApi.McpHttpAsync(server, "pepperx_job_schedule_run", "{\"schedule\":\"" + scheduleId + "\"}", ct).ConfigureAwait(false)), "ScheduleId"), "run over MCP");
        }

        private static async Task<JsonElement> WaitForNameAsync(RestTestServer server, string path, string name, CancellationToken ct)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(_WaitSeconds);
            while (true)
            {
                JsonElement answer = await GetAsync(server, path, ct).ConfigureAwait(false);
                if (answer.EnumerateArray().Any(item => Text(item, "Name") == name)) return answer;
                Check.True(DateTime.UtcNow < deadline, path + " never listed " + name + ": " + answer);
                await Task.Delay(_PollMs, ct).ConfigureAwait(false);
            }
        }

        private static JsonElement KindOf(JsonElement summary, string kind)
        {
            Check.True(summary.GetProperty("Kinds").EnumerateArray().Any(item => Text(item, "Kind") == kind), kind + " is in the summary: " + summary);
            return summary.GetProperty("Kinds").EnumerateArray().First(item => Text(item, "Kind") == kind);
        }

        private static async Task JobsMemoryAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Memory, false, false, true, true, null, ct).ConfigureAwait(false))
            {
                Check.Equal("0", Text(await GetAsync(server, _Jobs, ct).ConfigureAwait(false), "TotalRecords"), "no job");
                Check.Equal("0", Text(await SendAsync(server, "POST", _Jobs + "/enumerate", new { Kind = "Rename" }, 200, ct).ConfigureAwait(false), "TotalRecords"), "no job enumerated");
                Check.Equal("0", Text(await GetAsync(server, _Jobs + "/summary", ct).ConfigureAwait(false), "Pending"), "nothing pending");
                Check.Equal(JsonValueKind.Array, (await GetAsync(server, _Jobs + "/kinds", ct).ConfigureAwait(false)).ValueKind, "kinds");
                Check.Equal(JsonValueKind.Array, (await GetAsync(server, _Jobs + "/schedules", ct).ConfigureAwait(false)).ValueKind, "schedules");
                await WaitForNameAsync(server, _Jobs + "/liveness", "jobs.scheduler", ct).ConfigureAwait(false);
                await RefusedAsync(server, "GET", _Jobs + "/job_x", null, 404, "NotFound", "job_x", ct).ConfigureAwait(false);
                await RefusedAsync(server, "POST", _Jobs + "/job_x/cancel", null, 404, "NotFound", "job_x", ct).ConfigureAwait(false);
                await RefusedAsync(server, "POST", _Jobs + "/job_x/retry", null, 404, "NotFound", "job_x", ct).ConfigureAwait(false);
                await RefusedAsync(server, "GET", _Jobs + "/schedules/nothing", null, 404, "NotFound", "nothing", ct).ConfigureAwait(false);
                using (ClientWebSocket ws = await AnalyticsTestApi.WebsocketAsync(server, ct).ConfigureAwait(false))
                {
                    Check.Equal("0", Text(await OperateAsync(ws, "JobList", null, null, 200, ct).ConfigureAwait(false), "TotalRecords"), "no job over WebSocket");
                    await OperateAsync(ws, "JobSummary", null, null, 200, ct).ConfigureAwait(false);
                    await OperateAsync(ws, "LivenessList", null, null, 200, ct).ConfigureAwait(false);
                }
                Check.Equal("0", Text(AnalyticsTestApi.McpResult(await AnalyticsTestApi.McpTcpAsync(server, "pepperx_job_list", "{}", ct).ConfigureAwait(false)), "TotalRecords"), "no job over MCP");
            }
        }

        private static async Task<object?> ScalarAsync(NpgsqlDataSource database, string sql, CancellationToken ct)
        {
            await using (NpgsqlCommand command = database.CreateCommand(sql))
                return await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        }

        private static async Task OpenApiAsync(RestTestServer server, List<StorageNodeHarness> storage, CancellationToken ct)
        {
            JsonElement document = await GetAsync(server, "/openapi.json", ct).ConfigureAwait(false);
            HashSet<string> schemas = document.GetProperty("components").GetProperty("schemas").EnumerateObject().Select(schema => schema.Name).ToHashSet(StringComparer.Ordinal);
            List<string> missing = new List<string>();
            Collect(document, schemas, missing);
            Check.Equal(String.Empty, String.Join(", ", missing.Distinct()), "schemas that are not there");
            int routes = document.GetProperty("paths").EnumerateObject().Count(path => path.Name.StartsWith(_Base, StringComparison.Ordinal));
            Check.Equal(36, routes, "storage paths");
            int jobs = document.GetProperty("paths").EnumerateObject().Count(path => path.Name == _Jobs || path.Name.StartsWith(_Jobs + "/", StringComparison.Ordinal));
            Check.Equal(11, jobs, "job paths");
        }

        private static void Collect(JsonElement element, HashSet<string> schemas, List<string> missing)
        {
            if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in element.EnumerateArray()) Collect(item, schemas, missing);
            }
            else if (element.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    if (property.Name == "$ref" && property.Value.ValueKind == JsonValueKind.String)
                    {
                        string name = property.Value.GetString()!.Split('/').Last();
                        if (!schemas.Contains(name)) missing.Add(name);
                    }
                    else Collect(property.Value, schemas, missing);
                }
            }
        }
    }
}
