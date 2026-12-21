namespace PepperX.Sdk.Test.Automated
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Reflection;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Text.Json.Serialization;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk;
    using PepperX.Sdk.Models;
    using Touchstone.Core;

    /// <summary>
    /// Container snapshots and clones: unit tests that run every call of <c>sdk/fixtures/snapshots/snapshots.json</c>
    /// through a fake HTTP handler (and, for the five WebSocket operations, an in-process WebSocket server), and a live
    /// lifecycle test against a node.
    /// </summary>
    public static class SnapshotSuites
    {
        #region Private-Members

        private const string U = "SdkSnapshotUnit";
        private const string L = "SdkSnapshot";
        private const string NotFoundJson = "{\"Error\":\"SnapshotNotFound\",\"Message\":\"No such snapshot.\",\"StatusCode\":404}";

        private static readonly JsonObject _Fixture = LoadFixture();
        private static readonly JsonSerializerOptions _Json = CreateOptions();
        private static ServerModeEnum? _Mode = null;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the unit suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor UnitSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            foreach (JsonNode? node in _Fixture["Calls"]!.AsArray())
            {
                JsonObject call = node!.AsObject();
                string name = call["Name"]!.GetValue<string>();
                cases.Add(Unit(name, name + " sends its REST request (and envelope) and maps every field", () => CallAsync(call)));
            }

            cases.Add(Unit("Missing", "Reads give null and deletes false for a 404; every other call throws", MissingAsync));
            cases.Add(Unit("ObjectRead", "ReadSnapshotObject returns the payload and its headers over REST and WebSockets, and null for a 404", ObjectReadAsync));
            cases.Add(Unit("Errors", "Each snapshot error code maps to its ApiErrorEnum value over REST and WebSockets", ErrorsAsync));
            cases.Add(Unit("Defaults", "Requests send their defaults; empty names are refused before sending", DefaultsAsync));
            cases.Add(Unit("Statistics", "Statistics carry ContainerSnapshots, and a server without it gives null", StatisticsAsync));
            return new TestSuiteDescriptor(U, "SDK: snapshots and clones (unit)", cases);
        }

        /// <summary>
        /// Build the live suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor LiveSuite()
        {
            return new TestSuiteDescriptor(L, "SDK: snapshots and clones", new List<TestCaseDescriptor>
            {
                SdkSuites.Case(L, "Lifecycle", "Snapshots: lifecycle, rollback, restore, clone, and schedules in Durable mode, NotSupportedInMode in Memory mode", LiveLifecycleAsync),
                SdkSuites.Case(L, "Websocket", "Snapshots over WebSockets: create, list, read, list objects, read an object", LiveWebsocketAsync)
            });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Unit(string caseId, string displayName, Func<Task> body)
        {
            return new TestCaseDescriptor(U, caseId, displayName, _ => body());
        }

        private static JsonObject LoadFixture()
        {
            DirectoryInfo? directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null)
            {
                string candidate = Path.Combine(directory.FullName, "sdk", "fixtures", "snapshots", "snapshots.json");
                if (!File.Exists(candidate)) candidate = Path.Combine(directory.FullName, "fixtures", "snapshots", "snapshots.json");
                if (File.Exists(candidate)) return JsonNode.Parse(File.ReadAllText(candidate))!.AsObject();
                directory = directory.Parent;
            }
            throw new FileNotFoundException("Snapshot fixture not found.");
        }

        private static JsonSerializerOptions CreateOptions()
        {
            JsonSerializerOptions options = new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
            options.Converters.Add(new JsonStringEnumConverter());
            return options;
        }

        private static PepperXRestClient FakeRest(HttpMessageHandler handler)
        {
            return new PepperXRestClient("http://127.0.0.1:1", new HttpClient(handler));
        }

        private static JsonObject? Answer(JsonObject call)
        {
            if (call["Returns"] == null) return null;
            JsonObject record = _Fixture["Records"]![call["Returns"]!.GetValue<string>()]!.DeepClone().AsObject();
            if (!call["Page"]!.GetValue<bool>()) return record;
            return new JsonObject { ["Success"] = true, ["MaxResults"] = 25, ["EndOfResults"] = true, ["TotalRecords"] = 1, ["Objects"] = new JsonArray { record } };
        }

        private static async Task<object?> InvokeAsync(object client, JsonObject call)
        {
            string name = call["Name"]!.GetValue<string>() + "Async";
            MethodInfo method = client.GetType().GetMethod(name) ?? throw new MissingMethodException(client.GetType().Name, name);
            List<object?> arguments = new List<object?>();
            foreach (ParameterInfo parameter in method.GetParameters())
            {
                switch (parameter.Name)
                {
                    case "container": arguments.Add(call["Container"]!.GetValue<string>()); break;
                    case "snapshot": arguments.Add(call["Snapshot"]!.GetValue<string>()); break;
                    case "schedule": arguments.Add(call["Schedule"]!.GetValue<string>()); break;
                    case "id": arguments.Add(call["Id"]!.GetValue<string>()); break;
                    case "key": arguments.Add(call["Key"]!.GetValue<string>()); break;
                    case "versionId": arguments.Add(call["VersionId"]?.GetValue<string>()); break;
                    case "containers": arguments.Add(call["Containers"].Deserialize<List<string>>()); break;
                    case "token": arguments.Add(CancellationToken.None); break;
                    default: arguments.Add(call["Request"].Deserialize(parameter.ParameterType, _Json)); break;
                }
            }
            Task task = (Task)method.Invoke(client, arguments.ToArray())!;
            await task.ConfigureAwait(false);
            return task.GetType().GetProperty("Result")!.GetValue(task);
        }

        private static void CheckContains(JsonNode? expected, JsonNode? actual, string what)
        {
            if (expected == null) return;
            foreach (KeyValuePair<string, JsonNode?> field in expected.AsObject())
            {
                SdkSuites.Assert(JsonNode.DeepEquals(field.Value, actual?[field.Key]), what + " " + field.Key + ": expected " + field.Value + ", got " + actual?[field.Key]);
            }
        }

        private static void CheckResult(JsonObject call, object? result)
        {
            if (call["Returns"] == null)
            {
                SdkSuites.AssertEqual(true, (bool)result!, "deleted");
                return;
            }
            JsonNode wire = JsonSerializer.SerializeToNode(result, result!.GetType(), _Json)!;
            if (call["Page"]!.GetValue<bool>()) wire = wire["Objects"]![0]!;
            JsonObject record = _Fixture["Records"]![call["Returns"]!.GetValue<string>()]!.AsObject();
            CheckContains(record, wire, "result");
            SdkSuites.AssertEqual(record.Count, wire.AsObject().Count, "fields of the result");
        }

        private static async Task CallAsync(JsonObject call)
        {
            int status = call["Status"]!.GetValue<int>();
            bool query = call["Query"]?.GetValue<bool>() == true;
            FakeHandler handler = new FakeHandler(_ => status, _ => Answer(call)?.ToJsonString() ?? String.Empty);
            using (PepperXRestClient client = FakeRest(handler))
            {
                CheckResult(call, await InvokeAsync(client, call).ConfigureAwait(false));
                SdkSuites.AssertEqual(call["Rest"]!["Method"] + " " + call["Rest"]!["Path"], handler.Lines[0], "request line");
                SdkSuites.AssertEqual(call["Request"] == null || query, handler.Bodies[0] == null, "has a body");
                if (!query) CheckContains(call["Request"], handler.Bodies[0], "body");
            }

            if (call["Websocket"] == null) return;
            using (VersioningSuites.FakeWebsocketServer server = new VersioningSuites.FakeWebsocketServer(request => new JsonObject
            {
                ["RequestId"] = request["RequestId"]!.DeepClone(),
                ["Type"] = "Response",
                ["Success"] = true,
                ["StatusCode"] = status,
                ["Result"] = Answer(call) ?? new JsonObject { ["Deleted"] = true }
            }))
            await using (PepperXWebsocketClient client = new PepperXWebsocketClient(server.Url))
            {
                await client.ConnectAsync(CancellationToken.None).ConfigureAwait(false);
                CheckResult(call, await InvokeAsync(client, call).ConfigureAwait(false));
                JsonObject sent = server.Last!;
                SdkSuites.AssertEqual(call["Websocket"]!["Operation"]!.GetValue<string>(), sent["Operation"]!.GetValue<string>(), "operation");
                SdkSuites.AssertEqual(call["Container"]?.GetValue<string>(), sent["Container"]?.GetValue<string>(), "container");
                SdkSuites.AssertEqual(call["Snapshot"]?.GetValue<string>(), sent["Snapshot"]?.GetValue<string>(), "snapshot");
                CheckContains(call["Request"], sent["Body"], "envelope body");
            }
        }

        private static JsonObject Failure(JsonObject request, JsonNode error)
        {
            return new JsonObject
            {
                ["RequestId"] = request["RequestId"]!.DeepClone(),
                ["Type"] = "Response",
                ["Success"] = false,
                ["StatusCode"] = error["StatusCode"]!.DeepClone(),
                ["Error"] = error.DeepClone()
            };
        }

        private static async Task MissingAsync()
        {
            JsonNode error = JsonNode.Parse(NotFoundJson)!;
            using (PepperXRestClient rest = FakeRest(new FakeHandler(_ => 404, _ => NotFoundJson)))
            using (VersioningSuites.FakeWebsocketServer server = new VersioningSuites.FakeWebsocketServer(request => Failure(request, error)))
            await using (PepperXWebsocketClient websocket = new PepperXWebsocketClient(server.Url))
            {
                await websocket.ConnectAsync(CancellationToken.None).ConfigureAwait(false);
                foreach (object client in new object[] { rest, websocket })
                {
                    foreach (JsonNode? node in _Fixture["Calls"]!.AsArray())
                    {
                        JsonObject call = node!.AsObject();
                        if (client is PepperXWebsocketClient && call["Websocket"] == null) continue;
                        string name = client.GetType().Name + "." + call["Name"];
                        if (call["MissingIsNull"] != null) SdkSuites.Assert(await InvokeAsync(client, call).ConfigureAwait(false) == null, name);
                        else if (call["MissingIsFalse"] != null) SdkSuites.AssertEqual(false, (bool)(await InvokeAsync(client, call).ConfigureAwait(false))!, name);
                        else
                        {
                            PepperXException thrown = await ExpectAsync<PepperXException>(() => InvokeAsync(client, call), name).ConfigureAwait(false);
                            SdkSuites.AssertEqual(404, thrown.StatusCode, name);
                            SdkSuites.AssertEqual(ApiErrorEnum.SnapshotNotFound, thrown.ErrorType, name + " error");
                        }
                    }
                }
                SdkSuites.Assert(await rest.ReadSnapshotObjectAsync("reports", "x", "k").ConfigureAwait(false) == null, "REST object read");
                SdkSuites.Assert(await websocket.ReadSnapshotObjectAsync("reports", "x", "k").ConfigureAwait(false) == null, "WebSocket object read");
            }
        }

        private static async Task ObjectReadAsync()
        {
            JsonObject read = _Fixture["ObjectRead"]!.AsObject();
            JsonObject rest = read["Rest"]!.AsObject();
            string container = read["Container"]!.GetValue<string>();
            string snapshot = read["Snapshot"]!.GetValue<string>();
            string key = read["Key"]!.GetValue<string>();
            string versionId = read["VersionId"]!.GetValue<string>();
            FakeHandler handler = new FakeHandler(_ => rest["Status"]!.GetValue<int>(), _ => rest["Body"]!.GetValue<string>(), rest["Headers"]!.AsObject());
            using (PepperXRestClient client = FakeRest(handler))
            {
                ObjectReadResult result = (await client.ReadSnapshotObjectAsync(container, snapshot, key, versionId).ConfigureAwait(false))!;
                SdkSuites.AssertEqual(rest["Method"] + " " + rest["Path"], handler.Lines[0], "request line");
                SdkSuites.AssertEqual(rest["Body"]!.GetValue<string>(), Encoding.UTF8.GetString(result.Data), "payload");
                SdkSuites.AssertEqual(versionId, result.VersionId, "version ID");
                SdkSuites.AssertEqual(rest["Headers"]!["ETag"]!.GetValue<string>(), result.ETag, "ETag");
                SdkSuites.Assert(result.ContentType!.StartsWith("text/plain", StringComparison.Ordinal), "content type: " + result.ContentType);
            }

            JsonObject ws = read["Websocket"]!.AsObject();
            using (VersioningSuites.FakeWebsocketServer server = new VersioningSuites.FakeWebsocketServer(request => new JsonObject
            {
                ["RequestId"] = request["RequestId"]!.DeepClone(),
                ["Type"] = "Response",
                ["Success"] = true,
                ["StatusCode"] = 200,
                ["Result"] = ws["Result"]!.DeepClone(),
                ["DataBase64"] = ws["DataBase64"]!.DeepClone()
            }))
            await using (PepperXWebsocketClient client = new PepperXWebsocketClient(server.Url))
            {
                await client.ConnectAsync(CancellationToken.None).ConfigureAwait(false);
                ObjectReadResult result = (await client.ReadSnapshotObjectAsync(container, snapshot, key, versionId).ConfigureAwait(false))!;
                JsonObject sent = server.Last!;
                SdkSuites.AssertEqual(ws["Operation"]!.GetValue<string>(), sent["Operation"]!.GetValue<string>(), "operation");
                SdkSuites.AssertEqual(container, sent["Container"]!.GetValue<string>(), "container");
                SdkSuites.AssertEqual(snapshot, sent["Snapshot"]!.GetValue<string>(), "snapshot");
                SdkSuites.AssertEqual(key, sent["Key"]!.GetValue<string>(), "key");
                SdkSuites.AssertEqual(versionId, sent["VersionId"]!.GetValue<string>(), "version ID sent");
                SdkSuites.AssertEqual("hello", Encoding.UTF8.GetString(result.Data), "payload");
                SdkSuites.AssertEqual(versionId, result.VersionId, "version ID");
                SdkSuites.AssertEqual(ws["Result"]!["Sha256"]!.GetValue<string>(), result.Sha256, "SHA-256");
                SdkSuites.AssertEqual(3L, result.Version, "version");
            }
        }

        private static async Task ErrorsAsync()
        {
            foreach (JsonNode? node in _Fixture["Errors"]!.AsArray())
            {
                JsonNode error = node!;
                ApiErrorEnum expected = Enum.Parse<ApiErrorEnum>(error["Error"]!.GetValue<string>());
                int status = error["StatusCode"]!.GetValue<int>();
                using (PepperXRestClient rest = FakeRest(new FakeHandler(_ => status, _ => error.ToJsonString())))
                using (VersioningSuites.FakeWebsocketServer server = new VersioningSuites.FakeWebsocketServer(request => Failure(request, error)))
                await using (PepperXWebsocketClient websocket = new PepperXWebsocketClient(server.Url))
                {
                    await websocket.ConnectAsync(CancellationToken.None).ConfigureAwait(false);
                    foreach (PepperXException thrown in new PepperXException[]
                    {
                        await ExpectAsync<PepperXException>(() => rest.CreateSnapshotAsync("reports"), "REST " + expected).ConfigureAwait(false),
                        await ExpectAsync<PepperXException>(() => websocket.CreateSnapshotAsync("reports"), "WebSocket " + expected).ConfigureAwait(false)
                    })
                    {
                        SdkSuites.AssertEqual(expected, thrown.ErrorType, "error type");
                        SdkSuites.AssertEqual(status, thrown.StatusCode, "status");
                        SdkSuites.AssertEqual(error["Message"]!.GetValue<string>(), thrown.Message, "message");
                    }
                }
                SdkSuites.AssertEqual(expected, PepperXErrorMap.Classify(error["Error"]!.GetValue<string>(), status), "classified");
            }
        }

        private static async Task DefaultsAsync()
        {
            JsonObject snapshot = _Fixture["Records"]!["Snapshot"]!.AsObject();
            JsonObject page = new JsonObject { ["Objects"] = new JsonArray(), ["EndOfResults"] = true };
            FakeHandler handler = new FakeHandler(index => index == 0 ? 201 : 200, index => index == 0 ? snapshot.ToJsonString() : page.ToJsonString());
            using (PepperXRestClient client = FakeRest(handler))
            {
                await client.CreateSnapshotAsync("reports").ConfigureAwait(false);
                SdkSuites.AssertEqual("{}", handler.Bodies[0]!.ToJsonString(), "empty create body");
                await client.ListSnapshotsAsync("reports").ConfigureAwait(false);
                SdkSuites.AssertEqual("GET /v1.0/containers/reports/snapshots?maxResults=100", handler.Lines[1], "default list");
                await client.ListAllSnapshotsAsync().ConfigureAwait(false);
                SdkSuites.AssertEqual("GET /v1.0/snapshots?maxResults=100", handler.Lines[2], "default node-wide list");
                await client.ListSnapshotObjectsAsync("reports", "s").ConfigureAwait(false);
                SdkSuites.AssertEqual("GET /v1.0/containers/reports/snapshots/s/objects?maxResults=100", handler.Lines[3], "default object list");
                await client.RollbackSnapshotAsync("reports", "s").ConfigureAwait(false);
                SdkSuites.AssertEqual(true, handler.Bodies[4]!["PreserveCurrent"]!.GetValue<bool>(), "rollback keeps a safety snapshot by default");
                await client.RestoreSnapshotAsync("reports", "s").ConfigureAwait(false);
                SdkSuites.AssertEqual(true, handler.Bodies[5]!["Overwrite"]!.GetValue<bool>(), "restore overwrites by default");
                await client.ListSnapshotSchedulesAsync("reports").ConfigureAwait(false);
                SdkSuites.AssertEqual("GET /v1.0/containers/reports/snapshot-schedules?maxResults=100", handler.Lines[6], "default schedule list");

                await ExpectAsync<ArgumentException>(() => client.ReadSnapshotAsync("reports", String.Empty), "empty snapshot").ConfigureAwait(false);
                await ExpectAsync<ArgumentException>(() => client.ReadSnapshotByIdAsync(String.Empty), "empty id").ConfigureAwait(false);
                await ExpectAsync<ArgumentException>(() => client.ListSnapshotsAsync(String.Empty), "empty container").ConfigureAwait(false);
                await ExpectAsync<ArgumentNullException>(() => client.CloneContainerAsync("reports", null!), "no clone request").ConfigureAwait(false);
                SdkSuites.AssertEqual(7, handler.Lines.Count, "nothing sent for a refused call");
            }
        }

        private static Task StatisticsAsync()
        {
            JsonSerializerOptions options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            options.Converters.Add(new JsonStringEnumConverter());
            StatisticsResponse stats = JsonSerializer.Deserialize<StatisticsResponse>("{\"Mode\":\"Durable\",\"ContainerSnapshots\":{\"Applicable\":true,\"SnapshotCount\":4,\"ReadySnapshots\":3,\"ExclusiveBytes\":1024,\"ReferencedExtents\":9,\"ClonesCopying\":1,\"EnabledSchedules\":2},\"ContainerCount\":1}", options)!;
            SdkSuites.Assert(stats.ContainerSnapshots!.Applicable, "applicable");
            SdkSuites.AssertEqual(4L, stats.ContainerSnapshots.SnapshotCount, "SnapshotCount");
            SdkSuites.AssertEqual(3L, stats.ContainerSnapshots.ReadySnapshots, "ReadySnapshots");
            SdkSuites.AssertEqual(1024L, stats.ContainerSnapshots.ExclusiveBytes, "ExclusiveBytes");
            SdkSuites.AssertEqual(9L, stats.ContainerSnapshots.ReferencedExtents, "ReferencedExtents");
            SdkSuites.AssertEqual(1L, stats.ContainerSnapshots.ClonesCopying, "ClonesCopying");
            SdkSuites.AssertEqual(2L, stats.ContainerSnapshots.EnabledSchedules, "EnabledSchedules");
            SdkSuites.Assert(JsonSerializer.Deserialize<StatisticsResponse>("{\"Mode\":\"Memory\"}", options)!.ContainerSnapshots == null, "older server");
            return Task.CompletedTask;
        }

        private static ServerModeEnum Mode()
        {
            if (_Mode.HasValue) return _Mode.Value;
            using (PepperXRestClient client = SdkSuites.Rest(TimeSpan.FromSeconds(60)))
            {
                _Mode = client.ServerModeAsync(CancellationToken.None).GetAwaiter().GetResult();
            }
            return _Mode.Value;
        }

        private static async Task LiveLifecycleAsync(CancellationToken ct)
        {
            using (PepperXRestClient client = SdkSuites.Rest(TimeSpan.FromSeconds(60)))
            {
                string c = SdkSuites.NewContainerName();
                string copy = c + "c";
                string target = c + "r";
                await client.CreateContainerAsync(c, null, ct).ConfigureAwait(false);
                try
                {
                    await client.WriteObjectAsync(c, "doc", Encoding.UTF8.GetBytes("first"), null, ct).ConfigureAwait(false);
                    await client.HashSetAsync(c, "h", new Dictionary<string, string> { { "a", "1" } }, ct).ConfigureAwait(false);

                    if (Mode() == ServerModeEnum.Memory)
                    {
                        await ExpectAsync<NotSupportedInModeException>(() => client.CreateSnapshotAsync(c, null, ct), "create").ConfigureAwait(false);
                        await ExpectAsync<NotSupportedInModeException>(() => client.ListSnapshotsAsync(c, null, ct), "list").ConfigureAwait(false);
                        return;
                    }

                    Snapshot snap = await client.CreateSnapshotAsync(c, new SnapshotCreateRequest { Name = "v1", Description = "sdk" }, ct).ConfigureAwait(false);
                    SdkSuites.AssertEqual(SnapshotStateEnum.Ready, snap.State, "ready");
                    SdkSuites.AssertEqual(2L, snap.ObjectCount, "objects");
                    SdkSuites.Assert(snap.Id.StartsWith("snp_", StringComparison.Ordinal), "identifier");

                    await client.WriteObjectAsync(c, "doc", Encoding.UTF8.GetBytes("second"), null, ct).ConfigureAwait(false);
                    await client.WriteObjectAsync(c, "extra", Encoding.UTF8.GetBytes("x"), null, ct).ConfigureAwait(false);

                    SdkSuites.AssertEqual(snap.Id, (await client.ReadSnapshotAsync(c, "v1", ct).ConfigureAwait(false))!.Id, "read by name");
                    SdkSuites.AssertEqual("v1", (await client.ReadSnapshotByIdAsync(snap.Id, ct).ConfigureAwait(false))!.Name, "read by id");
                    SdkSuites.AssertEqual(1, (await client.ListSnapshotsAsync(c, null, ct).ConfigureAwait(false)).Objects.Count, "listed");
                    SdkSuites.AssertEqual(1, (await client.ListAllSnapshotsAsync(null, new[] { c }, ct).ConfigureAwait(false)).Objects.Count, "listed node-wide");

                    EnumerationResult<SnapshotObjectRecord> objects = await client.ListSnapshotObjectsAsync(c, "v1", null, ct).ConfigureAwait(false);
                    SdkSuites.AssertEqual("doc,h", String.Join(",", objects.Objects.ConvertAll(o => o.Key)), "objects as of the snapshot");
                    ObjectReadResult? doc = await client.ReadSnapshotObjectAsync(c, "v1", "doc", null, ct).ConfigureAwait(false);
                    SdkSuites.AssertEqual("first", Encoding.UTF8.GetString(doc!.Data), "old payload");
                    SdkSuites.AssertEqual(5L, (await client.ReadSnapshotObjectMetadataAsync(c, "v1", "doc", null, ct).ConfigureAwait(false))!.SizeBytes, "record");
                    SdkSuites.Assert(await client.ReadSnapshotObjectAsync(c, "v1", "extra", null, ct).ConfigureAwait(false) == null, "later key absent");
                    SdkSuites.AssertEqual(1L, (await client.ReadSnapshotSpaceAsync(c, ct).ConfigureAwait(false))!.SnapshotCount, "space");

                    SnapshotRollbackResult rolled = await client.RollbackSnapshotAsync(c, "v1", null, ct).ConfigureAwait(false);
                    SdkSuites.AssertEqual(1L, rolled.KeysRestored, "doc restored");
                    SdkSuites.AssertEqual(1L, rolled.KeysDeleted, "extra deleted");
                    SdkSuites.Assert(rolled.SafetySnapshotId != null, "safety snapshot");
                    SdkSuites.AssertEqual("first", Encoding.UTF8.GetString((await client.ReadObjectAsync(c, "doc", ct).ConfigureAwait(false))!.Data), "rolled back");

                    SnapshotRestoreResult restored = await client.RestoreSnapshotAsync(c, "v1", new SnapshotRestoreRequest { Keys = new List<string> { "doc" }, TargetContainer = target }, ct).ConfigureAwait(false);
                    SdkSuites.AssertEqual(1L, restored.KeysRestored, "restored one");

                    CloneRecord clone = await client.CloneSnapshotAsync(c, "v1", new CloneCreateRequest { Name = copy, Wait = true }, ct).ConfigureAwait(false);
                    SdkSuites.AssertEqual(CloneStateEnum.Ready, clone.State, "clone ready");
                    SdkSuites.AssertEqual(CloneStateEnum.Ready, (await client.ReadCloneAsync(copy, ct).ConfigureAwait(false))!.State, "clone record");
                    SdkSuites.Assert((await client.ReadLineageAsync(c, ct).ConfigureAwait(false))!.Clones.Exists(r => r.ContainerName == copy), "lineage");
                    SdkSuites.Assert(await client.ReadCloneAsync(c, ct).ConfigureAwait(false) == null, "the source is not a clone");

                    SnapshotSchedule schedule = await client.PutSnapshotScheduleAsync(c, "nightly", new SnapshotScheduleRequest { Cron = "0 2 * * *", KeepDaily = 7 }, ct).ConfigureAwait(false);
                    SdkSuites.AssertEqual("nightly", schedule.Name, "schedule name");
                    SdkSuites.Assert(schedule.NextRunUtc.HasValue, "next run");
                    SdkSuites.AssertEqual(1, (await client.ListSnapshotSchedulesAsync(c, null, ct).ConfigureAwait(false)).Objects.Count, "schedules listed");
                    SdkSuites.AssertEqual(7, (await client.ReadSnapshotScheduleAsync(c, "nightly", ct).ConfigureAwait(false))!.KeepDaily, "schedule read");
                    SdkSuites.Assert(await client.DeleteSnapshotScheduleAsync(c, "nightly", ct).ConfigureAwait(false), "schedule deleted");
                    SdkSuites.Assert(await client.ReadSnapshotScheduleAsync(c, "nightly", ct).ConfigureAwait(false) == null, "schedule gone");

                    SdkSuites.Assert(await client.DeleteSnapshotAsync(c, "v1", ct).ConfigureAwait(false), "deleted");
                    SdkSuites.Assert(await client.ReadSnapshotAsync(c, "v1", ct).ConfigureAwait(false) == null, "gone");
                    SdkSuites.Assert(!await client.DeleteSnapshotAsync(c, "v1", ct).ConfigureAwait(false), "second delete is false");
                    SdkSuites.Assert(await client.DeleteSnapshotByIdAsync(rolled.SafetySnapshotId!, ct).ConfigureAwait(false), "safety snapshot deleted by id");
                }
                finally
                {
                    foreach (string name in new[] { copy, target, c })
                    {
                        try { await client.DeleteContainerAsync(name, true, ct).ConfigureAwait(false); } catch (PepperXException) { }
                    }
                }
            }
        }

        private static async Task LiveWebsocketAsync(CancellationToken ct)
        {
            using (PepperXRestClient rest = SdkSuites.Rest(TimeSpan.FromSeconds(60)))
            await using (PepperXWebsocketClient client = SdkSuites.Websocket())
            {
                await client.ConnectAsync(ct).ConfigureAwait(false);
                string c = SdkSuites.NewContainerName();
                await rest.CreateContainerAsync(c, null, ct).ConfigureAwait(false);
                try
                {
                    await rest.WriteObjectAsync(c, "doc", Encoding.UTF8.GetBytes("first"), null, ct).ConfigureAwait(false);
                    if (Mode() == ServerModeEnum.Memory)
                    {
                        await ExpectAsync<NotSupportedInModeException>(() => client.CreateSnapshotAsync(c, null, ct), "create").ConfigureAwait(false);
                        return;
                    }

                    Snapshot snap = await client.CreateSnapshotAsync(c, new SnapshotCreateRequest { Name = "ws" }, ct).ConfigureAwait(false);
                    SdkSuites.AssertEqual(SnapshotStateEnum.Ready, snap.State, "ready");
                    await rest.WriteObjectAsync(c, "doc", Encoding.UTF8.GetBytes("second"), null, ct).ConfigureAwait(false);
                    SdkSuites.AssertEqual(1, (await client.ListSnapshotsAsync(c, null, ct).ConfigureAwait(false)).Objects.Count, "listed");
                    SdkSuites.AssertEqual(snap.Id, (await client.ReadSnapshotAsync(c, "ws", ct).ConfigureAwait(false))!.Id, "read");
                    SdkSuites.Assert(await client.ReadSnapshotAsync(c, "missing", ct).ConfigureAwait(false) == null, "missing is null");
                    SdkSuites.AssertEqual(1, (await client.ListSnapshotObjectsAsync(c, "ws", null, ct).ConfigureAwait(false)).Objects.Count, "objects");
                    SdkSuites.AssertEqual("first", Encoding.UTF8.GetString((await client.ReadSnapshotObjectAsync(c, "ws", "doc", null, ct).ConfigureAwait(false))!.Data), "old payload");
                    SdkSuites.Assert(await rest.DeleteSnapshotAsync(c, "ws", ct).ConfigureAwait(false), "deleted");
                }
                finally
                {
                    try { await rest.DeleteContainerAsync(c, true, ct).ConfigureAwait(false); } catch (PepperXException) { }
                }
            }
        }

        private static async Task<T> ExpectAsync<T>(Func<Task> action, string what) where T : Exception
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (T ex)
            {
                return ex;
            }
            throw new Exception("expected " + typeof(T).Name + ": " + what);
        }

        #endregion

        #region Private-Types

        private sealed class FakeHandler : HttpMessageHandler
        {
            internal List<string> Lines { get; } = new List<string>();

            internal List<JsonNode?> Bodies { get; } = new List<JsonNode?>();

            private readonly Func<int, int> _Status;
            private readonly Func<int, string> _Body;
            private readonly JsonObject? _Headers;

            internal FakeHandler(Func<int, int> status, Func<int, string> body, JsonObject? headers = null)
            {
                _Status = status;
                _Body = body;
                _Headers = headers;
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                int index = Lines.Count;
                Lines.Add(request.Method.Method + " " + request.RequestUri!.PathAndQuery);
                Bodies.Add(request.Content == null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)));
                HttpResponseMessage response = new HttpResponseMessage((HttpStatusCode)_Status(index)) { RequestMessage = request };
                if (_Headers == null)
                {
                    response.Content = new StringContent(_Body(index), Encoding.UTF8, "application/json");
                    return response;
                }
                response.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(_Body(index)));
                foreach (KeyValuePair<string, JsonNode?> header in _Headers)
                {
                    string value = header.Value!.GetValue<string>();
                    if (!response.Headers.TryAddWithoutValidation(header.Key, value)) response.Content.Headers.TryAddWithoutValidation(header.Key, value);
                }
                return response;
            }
        }

        #endregion
    }
}
