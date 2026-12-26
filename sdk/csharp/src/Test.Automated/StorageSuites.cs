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
    /// Storage administration: unit tests that run every call of <c>sdk/fixtures/storage/storage.json</c> through a fake
    /// HTTP handler and an in-process WebSocket server, and live tests. The live case that drains a storage node needs
    /// <c>PEPPERX_STORAGE_CLUSTER=1</c>: a Durable node with at least four storage nodes whose data may be lost.
    /// </summary>
    public static class StorageSuites
    {
        #region Private-Members

        private const string U = "SdkStorageUnit";
        private const string L = "SdkStorage";
        private const string NotFoundJson = "{\"Error\":\"NotFound\",\"Message\":\"No such thing.\",\"StatusCode\":404}";

        private static readonly JsonObject _Fixture = LoadFixture();
        private static readonly JsonSerializerOptions _Json = CreateOptions();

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
                cases.Add(Unit(name, name + " sends its REST request and envelope, and maps every field", () => CallAsync(call)));
            }

            cases.Add(Unit("Missing", "Reads give null and deletes false for a 404; every other call throws", MissingAsync));
            cases.Add(Unit("Errors", "PolicyUnsatisfiable carries its numbers; StorageUnavailable comes from its code only", ErrorsAsync));
            cases.Add(Unit("ContainerFields", "A container is created with a policy and Volatile, and reports both", ContainerFieldsAsync));
            cases.Add(Unit("WaitEnds", "Waiting returns the job in each final state and reports each read", WaitEndsAsync));
            cases.Add(Unit("WaitFails", "Waiting times out, and throws for a missing job", WaitFailsAsync));
            cases.Add(Unit("AllPages", "All-pages helpers follow tokens, or Skip without them, and keep the query", AllPagesAsync));
            cases.Add(Unit("RenamedEvents", "events-renamed.json: Renamed events carry PreviousKey, PreviousKeyBase64, and PreviousKeyBytes; other events none", RenamedEventsAsync));
            return new TestSuiteDescriptor(U, "SDK: storage administration (unit)", cases);
        }

        /// <summary>
        /// Build the live suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor LiveSuite()
        {
            return new TestSuiteDescriptor(L, "SDK: storage administration", new List<TestCaseDescriptor>
            {
                SdkSuites.AdminCase(L, "Reads", "Health, members, storage nodes, and volumes agree with one another", LiveReadsAsync),
                SdkSuites.AdminCase(L, "PolicyLifecycle", "Policy create, assign, re-protect, change, refuse, and delete", LivePolicyAsync),
                SdkSuites.AdminCase(L, "Websocket", "The same operations over WebSockets", LiveWebsocketAsync),
                SdkSuites.AdminCase(L, "DrainAndRebalance", "Drain a storage node, take it back, and plan a rebalance", LiveDrainAsync)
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
                string candidate = Path.Combine(directory.FullName, "sdk", "fixtures", "storage", "storage.json");
                if (!File.Exists(candidate)) candidate = Path.Combine(directory.FullName, "fixtures", "storage", "storage.json");
                if (File.Exists(candidate)) return JsonNode.Parse(File.ReadAllText(candidate))!.AsObject();
                directory = directory.Parent;
            }
            throw new FileNotFoundException("Storage fixture not found.");
        }

        private static JsonObject LoadEventFixture()
        {
            DirectoryInfo? directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null)
            {
                string candidate = Path.Combine(directory.FullName, "sdk", "fixtures", "objects", "events-renamed.json");
                if (!File.Exists(candidate)) candidate = Path.Combine(directory.FullName, "fixtures", "objects", "events-renamed.json");
                if (File.Exists(candidate)) return JsonNode.Parse(File.ReadAllText(candidate))!.AsObject();
                directory = directory.Parent;
            }
            throw new FileNotFoundException("Renamed event fixture not found.");
        }

        private static async Task RenamedEventsAsync()
        {
            JsonArray cases = LoadEventFixture()["Events"]!.AsArray();
            List<JsonObject> pushes = new List<JsonObject>();
            foreach (JsonNode? item in cases)
            {
                pushes.Add(new JsonObject { ["Type"] = "Notification", ["SubscriptionId"] = "sub_1", ["Event"] = item!["Event"]!.DeepClone() });
            }
            using (VersioningSuites.FakeWebsocketServer server = new VersioningSuites.FakeWebsocketServer(
                request => new JsonObject
                {
                    ["RequestId"] = request["RequestId"]!.DeepClone(),
                    ["Type"] = "Response",
                    ["Success"] = true,
                    ["StatusCode"] = 200,
                    ["Result"] = new JsonObject { ["SubscriptionId"] = "sub_1" }
                },
                request => request["Operation"]!.GetValue<string>() == "Subscribe" ? pushes : new List<JsonObject>()))
            await using (PepperXWebsocketClient client = new PepperXWebsocketClient(server.Url))
            {
                List<ObjectEvent> events = new List<ObjectEvent>();
                object gate = new object();
                client.NotificationReceived += (sender, args) => { lock (gate) events.Add(args.Event); };
                await client.ConnectAsync(CancellationToken.None).ConfigureAwait(false);
                await client.SubscribeAsync(new ObjectEventFilter { EventTypes = new List<ObjectEventTypeEnum> { ObjectEventTypeEnum.Renamed } }).ConfigureAwait(false);
                SdkSuites.AssertEqual("[\"Renamed\"]", server.Last!["Body"]!["EventTypes"]!.ToJsonString(), "filter names Renamed");
                await SdkSuites.WaitUntilAsync(() => { lock (gate) return events.Count >= cases.Count; }, TimeSpan.FromSeconds(10), "every event", CancellationToken.None).ConfigureAwait(false);
                lock (gate)
                {
                    for (int i = 0; i < cases.Count; i++)
                    {
                        JsonObject expected = cases[i]!.AsObject();
                        ObjectEvent actual = events[i];
                        string what = expected["Name"]!.GetValue<string>() + " ";
                        SdkSuites.AssertEqual(expected["Event"]!["EventType"]!.GetValue<string>(), actual.EventType.ToString(), what + "EventType");
                        SdkSuites.AssertEqual(expected["ExpectedKeyHex"]!.GetValue<string>(), Convert.ToHexString(actual.KeyBytes!).ToLowerInvariant(), what + "KeyBytes");
                        SdkSuites.AssertEqual(expected["ExpectedPreviousKey"]?.GetValue<string>(), actual.PreviousKey, what + "PreviousKey");
                        SdkSuites.AssertEqual(expected["Event"]!["PreviousKeyBase64"]?.GetValue<string>(), actual.PreviousKeyBase64, what + "PreviousKeyBase64");
                        SdkSuites.AssertEqual(expected["Event"]!["ObjectId"]?.GetValue<long>(), actual.ObjectId, what + "ObjectId");
                        string? hex = actual.PreviousKeyBytes == null ? null : Convert.ToHexString(actual.PreviousKeyBytes).ToLowerInvariant();
                        SdkSuites.AssertEqual(expected["ExpectedPreviousKeyHex"]?.GetValue<string>(), hex, what + "PreviousKeyBytes");
                    }
                }
            }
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

        private static JsonObject Job(string state)
        {
            JsonObject job = _Fixture["Records"]!["StorageJob"]!.DeepClone().AsObject();
            job["State"] = state;
            return job;
        }

        private static JsonNode? Answer(JsonObject call)
        {
            if (call["Returns"] == null) return null;
            JsonObject record = _Fixture["Records"]![call["Returns"]!.GetValue<string>()]!.DeepClone().AsObject();
            if (call["Array"]?.GetValue<bool>() == true) return new JsonArray { record };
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
                    case "id":
                    case "idOrName":
                    case "planId": arguments.Add(call["Id"]!.GetValue<string>()); break;
                    case "confirmDataLoss": arguments.Add(true); break;
                    case "tolerancePercent": arguments.Add(call["Request"]!["TolerancePercent"]!.GetValue<int>()); break;
                    case "token": arguments.Add(CancellationToken.None); break;
                    default: arguments.Add((call["Request"] ?? call["Query"]).Deserialize(parameter.ParameterType, _Json)); break;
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
            if (call["Array"]?.GetValue<bool>() == true)
            {
                SdkSuites.AssertEqual(1, wire.AsArray().Count, "records of the result");
                wire = wire[0]!;
            }
            JsonObject record = _Fixture["Records"]![call["Returns"]!.GetValue<string>()]!.AsObject();
            CheckContains(record, wire, "result");
            SdkSuites.AssertEqual(record.Count, wire.AsObject().Count, "fields of the result");
        }

        private static async Task CallAsync(JsonObject call)
        {
            int status = call["Status"]!.GetValue<int>();
            FakeHandler handler = new FakeHandler(_ => status, _ => Answer(call)?.ToJsonString() ?? String.Empty);
            using (PepperXRestClient client = FakeRest(handler))
            {
                CheckResult(call, await InvokeAsync(client, call).ConfigureAwait(false));
                SdkSuites.AssertEqual(call["Rest"]!["Method"] + " " + call["Rest"]!["Path"], handler.Lines[0], "request line");
                SdkSuites.AssertEqual(call["Request"] == null, handler.Bodies[0] == null, "has a body");
                CheckContains(call["Request"], handler.Bodies[0], "body");
            }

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
                SdkSuites.AssertEqual(call["Id"]?.GetValue<string>(), sent["Key"]?.GetValue<string>(), "key");
                SdkSuites.AssertEqual(call["Container"]?.GetValue<string>(), sent["Container"]?.GetValue<string>(), "container");
                CheckContains(call["Websocket"]!["Body"] ?? call["Request"], sent["Body"], "envelope body");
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
                        string name = client.GetType().Name + "." + call["Name"];
                        if (call["MissingIsNull"] != null) SdkSuites.Assert(await InvokeAsync(client, call).ConfigureAwait(false) == null, name);
                        else if (call["MissingIsFalse"] != null) SdkSuites.AssertEqual(false, (bool)(await InvokeAsync(client, call).ConfigureAwait(false))!, name);
                        else
                        {
                            PepperXException thrown = await ExpectAsync<PepperXException>(() => InvokeAsync(client, call), name).ConfigureAwait(false);
                            SdkSuites.AssertEqual(404, thrown.StatusCode, name);
                        }
                    }
                }
            }
        }

        private static async Task ErrorsAsync()
        {
            JsonNode error = _Fixture["PolicyUnsatisfiable"]!;
            using (PepperXRestClient rest = FakeRest(new FakeHandler(_ => 409, _ => error.ToJsonString())))
            using (VersioningSuites.FakeWebsocketServer server = new VersioningSuites.FakeWebsocketServer(request => Failure(request, error)))
            await using (PepperXWebsocketClient websocket = new PepperXWebsocketClient(server.Url))
            {
                await websocket.ConnectAsync(CancellationToken.None).ConfigureAwait(false);
                foreach (PolicyUnsatisfiableException thrown in new PolicyUnsatisfiableException[]
                {
                    await ExpectAsync<PolicyUnsatisfiableException>(() => rest.DrainStorageNodeAsync("stn_x"), "REST").ConfigureAwait(false),
                    await ExpectAsync<PolicyUnsatisfiableException>(() => websocket.DrainStorageNodeAsync("stn_x"), "WebSocket").ConfigureAwait(false)
                })
                {
                    SdkSuites.AssertEqual("archive", thrown.PolicyName, "PolicyName");
                    SdkSuites.AssertEqual(FailureDomainLevelEnum.Host, thrown.FailureDomainLevel, "FailureDomainLevel");
                    SdkSuites.AssertEqual(6, thrown.RequiredDomains, "RequiredDomains");
                    SdkSuites.AssertEqual(5, thrown.AvailableDomains, "AvailableDomains");
                }
                await ExpectAsync<ArgumentException>(() => rest.ReadStorageNodeAsync(String.Empty), "empty identifier").ConfigureAwait(false);
            }

            SdkSuites.Assert(new PolicyUnsatisfiableException(409, "x", "not json").RequiredDomains == null, "a body that is not JSON");
            SdkSuites.AssertEqual(ApiErrorEnum.StorageUnavailable, PepperXErrorMap.Classify("StorageUnavailable", 503), "StorageUnavailable");
            SdkSuites.Assert(PepperXException.Create(ApiErrorEnum.StorageUnavailable, 503, "x") is StorageUnavailableException, "its class");
            SdkSuites.AssertEqual(ApiErrorEnum.InternalError, PepperXErrorMap.Classify(null, 503), "503 without a code");
            SdkSuites.AssertEqual(ApiErrorEnum.InternalError, PepperXErrorMap.Classify("BackendUnavailable", 503), "503 of Warden");
        }

        private static async Task ContainerFieldsAsync()
        {
            const string Wire = "{\"Name\":\"c\",\"ProtectionPolicyId\":\"pol_x\",\"Volatile\":true}";
            ContainerCreateRequest request = new ContainerCreateRequest { Name = "c", ProtectionPolicyId = "pol_x", Volatile = true };
            FakeHandler handler = new FakeHandler(_ => 201, _ => Wire);
            using (PepperXRestClient rest = FakeRest(handler))
            using (VersioningSuites.FakeWebsocketServer server = new VersioningSuites.FakeWebsocketServer(sent => new JsonObject
            {
                ["RequestId"] = sent["RequestId"]!.DeepClone(),
                ["Success"] = true,
                ["StatusCode"] = 201,
                ["Result"] = JsonNode.Parse(Wire)
            }))
            await using (PepperXWebsocketClient websocket = new PepperXWebsocketClient(server.Url))
            {
                await websocket.ConnectAsync(CancellationToken.None).ConfigureAwait(false);
                foreach (ContainerResponse created in new ContainerResponse[]
                {
                    await rest.CreateContainerAsync(request).ConfigureAwait(false),
                    await websocket.CreateContainerAsync(request).ConfigureAwait(false)
                })
                {
                    SdkSuites.AssertEqual("pol_x", created.ProtectionPolicyId, "ProtectionPolicyId");
                    SdkSuites.Assert(created.Volatile, "Volatile");
                }
                SdkSuites.Assert(JsonNode.DeepEquals(JsonNode.Parse(Wire), handler.Bodies[0]), "REST body: " + handler.Bodies[0]);
                SdkSuites.Assert(JsonNode.DeepEquals(JsonNode.Parse(Wire), server.Last!["Body"]), "WebSocket body: " + server.Last["Body"]);
            }
        }

        private static async Task WaitEndsAsync()
        {
            foreach (string end in new string[] { "Completed", "Failed", "Cancelled" })
            {
                string[] states = new string[] { "Queued", "Running", end };
                Progress seen = new Progress();
                using (PepperXRestClient client = FakeRest(new FakeHandler(_ => 200, index => Job(states[index]).ToJsonString())))
                {
                    StorageJob job = await client.WaitForStorageJobAsync("job_x", null, TimeSpan.FromMilliseconds(1), seen).ConfigureAwait(false);
                    SdkSuites.AssertEqual(end, job.State.ToString(), "final state");
                    SdkSuites.AssertEqual("Queued,Running," + end, String.Join(",", seen.States), "reads reported");
                }
            }
        }

        private static async Task WaitFailsAsync()
        {
            using (PepperXRestClient client = FakeRest(new FakeHandler(_ => 200, _ => Job("Running").ToJsonString())))
            {
                await ExpectAsync<TimeoutException>(() => client.WaitForStorageJobAsync("job_x", TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(5)), "timeout").ConfigureAwait(false);
                await ExpectAsync<ArgumentOutOfRangeException>(() => client.WaitForStorageJobAsync("job_x", null, TimeSpan.Zero), "poll interval").ConfigureAwait(false);
                using (CancellationTokenSource source = new CancellationTokenSource(20))
                {
                    await ExpectAsync<OperationCanceledException>(() => client.WaitForStorageJobAsync("job_x", token: source.Token), "cancelled").ConfigureAwait(false);
                }
            }
            using (PepperXRestClient client = FakeRest(new FakeHandler(_ => 404, _ => NotFoundJson)))
            {
                PepperXException missing = await ExpectAsync<PepperXException>(() => client.WaitForStorageJobAsync("job_x"), "missing job").ConfigureAwait(false);
                SdkSuites.AssertEqual(ApiErrorEnum.NotFound, missing.ErrorType, "missing job");
            }
        }

        private static async Task AllPagesAsync()
        {
            foreach (bool tokens in new bool[] { true, false })
            {
                FakeHandler handler = new FakeHandler(_ => 200, index => new JsonObject
                {
                    ["EndOfResults"] = index == 2,
                    ["ContinuationToken"] = tokens && index < 2 ? "t" + index : null,
                    ["Objects"] = new JsonArray { new JsonObject { ["Id"] = "vol_" + index + "a" }, new JsonObject { ["Id"] = "vol_" + index + "b" } }
                }.ToJsonString());
                using (PepperXRestClient client = FakeRest(handler))
                {
                    StorageVolumeQuery query = new StorageVolumeQuery { MaxResults = 2, Skip = 1, FullestFirst = !tokens };
                    List<string> ids = new List<string>();
                    await foreach (StorageVolume volume in client.AllStorageVolumesAsync(query).ConfigureAwait(false)) ids.Add(volume.Id);
                    SdkSuites.AssertEqual("vol_0a,vol_0b,vol_1a,vol_1b,vol_2a,vol_2b", String.Join(",", ids), "volumes");
                    List<string> pages = handler.Bodies.ConvertAll(body => body!["Skip"] + ":" + body["ContinuationToken"]);
                    SdkSuites.AssertEqual(tokens ? "1:,0:t0,0:t1" : "1:,3:,5:", String.Join(",", pages), "pages asked for");
                    SdkSuites.Assert(query.Skip == 1 && query.ContinuationToken == null, "the query is unchanged");
                }
            }
        }

        private static PepperXRestClient Rest()
        {
            return SdkSuites.Rest(TimeSpan.FromSeconds(60));
        }

        private static ProtectionPolicyRequest TooWide(string name)
        {
            return new ProtectionPolicyRequest { Name = name, Scheme = ProtectionSchemeEnum.ErasureCoding, DataShards = 16, ParityShards = 4 };
        }

        private static async Task LiveReadsAsync(CancellationToken token)
        {
            using (PepperXRestClient client = Rest())
            {
                StorageHealth health = await client.StorageHealthAsync(token).ConfigureAwait(false);
                SdkSuites.Assert(health.Summary.Length > 0, "summary");
                EnumerationResult<ClusterMember> controllers = await client.EnumerateClusterAsync(new ClusterQuery { Role = NodeRoleEnum.Controller }, token).ConfigureAwait(false);
                SdkSuites.Assert(controllers.Objects[0].Controller != null, "controller details");
                SdkSuites.Assert(await client.ReadStorageNodeAsync("stn_missing", token).ConfigureAwait(false) == null, "missing storage node");
                if (health.Mode == ServerModeEnum.Memory)
                {
                    await ExpectAsync<NotSupportedInModeException>(() => client.CreateProtectionPolicyAsync(new ProtectionPolicyRequest { Name = "x", Copies = 1 }, token), "create").ConfigureAwait(false);
                    return;
                }

                List<string> nodes = new List<string>();
                await foreach (StorageNode node in client.AllStorageNodesAsync(new StorageNodeQuery { MaxResults = 1 }, token).ConfigureAwait(false)) nodes.Add(node.Id);
                SdkSuites.AssertEqual(health.StorageNodes.Total, nodes.Count, "storage nodes");
                await foreach (StorageVolume volume in client.AllStorageVolumesAsync(new StorageVolumeQuery { MaxResults = 1, FullestFirst = true }, token).ConfigureAwait(false))
                {
                    SdkSuites.Assert(nodes.Contains(volume.StorageNodeId), "volume of a known storage node");
                }
            }
        }

        private static async Task LivePolicyAsync(CancellationToken token)
        {
            using (PepperXRestClient client = Rest())
            {
                if ((await client.StorageHealthAsync(token).ConfigureAwait(false)).Mode == ServerModeEnum.Memory) return;
                string name = SdkSuites.NewContainerName();
                ProtectionPolicy policy = await client.CreateProtectionPolicyAsync(new ProtectionPolicyRequest { Name = name, Copies = 1 }, token).ConfigureAwait(false);
                try
                {
                    ContainerResponse created = await client.CreateContainerAsync(new ContainerCreateRequest { Name = name, ProtectionPolicyId = policy.Id }, token).ConfigureAwait(false);
                    SdkSuites.AssertEqual(policy.Id, created.ProtectionPolicyId, "policy of the container");
                    await client.WriteObjectAsync(name, "a", Encoding.UTF8.GetBytes("one"), null, token).ConfigureAwait(false);
                    ContainerProtection changed = await client.SetContainerProtectionAsync(name, new ContainerProtectionRequest { Reprotect = true }, token).ConfigureAwait(false);
                    SdkSuites.Assert(changed.IsInherited, "back to the default policy");
                    if (changed.ReprotectJobId != null)
                    {
                        StorageJob job = await client.WaitForStorageJobAsync(changed.ReprotectJobId, TimeSpan.FromSeconds(60), TimeSpan.FromMilliseconds(200), null, token).ConfigureAwait(false);
                        SdkSuites.AssertEqual(StorageJobStateEnum.Completed, job.State, "re-protect job");
                    }
                    ProtectionPolicy updated = await client.UpdateProtectionPolicyAsync(policy.Id, new ProtectionPolicyRequest { ChunkBytes = 65536 }, token).ConfigureAwait(false);
                    SdkSuites.AssertEqual(65536, updated.ChunkBytes, "chunk size");
                    SdkSuites.AssertEqual(1, updated.Copies, "copies stay");
                    PolicyUnsatisfiableException refused = await ExpectAsync<PolicyUnsatisfiableException>(() => client.CreateProtectionPolicyAsync(TooWide(name + "x"), token), "too wide").ConfigureAwait(false);
                    SdkSuites.AssertEqual(20, refused.RequiredDomains, "RequiredDomains");
                }
                finally
                {
                    await client.DeleteContainerAsync(name, true, token).ConfigureAwait(false);
                    SdkSuites.Assert(await client.DeleteProtectionPolicyAsync(policy.Id, token).ConfigureAwait(false), "policy deleted");
                }
                SdkSuites.Assert(!await client.DeleteProtectionPolicyAsync(policy.Id, token).ConfigureAwait(false), "second delete is false");
            }
        }

        private static async Task LiveWebsocketAsync(CancellationToken token)
        {
            await using (PepperXWebsocketClient client = SdkSuites.Websocket())
            {
                await client.ConnectAsync(token).ConfigureAwait(false);
                StorageHealth health = await client.StorageHealthAsync(token).ConfigureAwait(false);
                SdkSuites.Assert((await client.EnumerateClusterAsync(null, token).ConfigureAwait(false)).Objects.Count > 0, "members");
                if (health.Mode == ServerModeEnum.Memory) return;
                string name = SdkSuites.NewContainerName();
                ProtectionPolicy policy = await client.CreateProtectionPolicyAsync(new ProtectionPolicyRequest { Name = name, Copies = 1 }, token).ConfigureAwait(false);
                EnumerationResult<ProtectionPolicy> found = await client.EnumerateProtectionPoliciesAsync(new ProtectionPolicyQuery { Prefix = name }, token).ConfigureAwait(false);
                SdkSuites.AssertEqual(1L, found.TotalRecords, "found by prefix");
                SdkSuites.Assert(await client.DeleteProtectionPolicyAsync(policy.Id, token).ConfigureAwait(false), "deleted");
                SdkSuites.Assert(!await client.DeleteProtectionPolicyAsync(policy.Id, token).ConfigureAwait(false), "second delete is false");
                SdkSuites.Assert(await client.ReadProtectionPolicyAsync(policy.Id, token).ConfigureAwait(false) == null, "gone");
                await ExpectAsync<PolicyUnsatisfiableException>(() => client.CreateProtectionPolicyAsync(TooWide(name), token), "too wide").ConfigureAwait(false);
            }
        }

        private static async Task LiveDrainAsync(CancellationToken token)
        {
            if (Environment.GetEnvironmentVariable("PEPPERX_STORAGE_CLUSTER") != "1") return;
            using (PepperXRestClient client = Rest())
            {
                EnumerationResult<StorageNode> healthy = await client.EnumerateStorageNodesAsync(new StorageNodeQuery { State = StorageNodeStateEnum.Healthy }, token).ConfigureAwait(false);
                string id = healthy.Objects[0].Id;
                StorageJob drain = await client.DrainStorageNodeAsync(id, token).ConfigureAwait(false);
                SdkSuites.AssertEqual(StorageJobKindEnum.Drain, drain.Kind, "kind");
                StorageJob done = await client.WaitForStorageJobAsync(drain.Id, TimeSpan.FromSeconds(60), TimeSpan.FromMilliseconds(200), null, token).ConfigureAwait(false);
                SdkSuites.AssertEqual(StorageJobStateEnum.Completed, done.State, "drained");
                SdkSuites.AssertEqual(StorageNodeStateEnum.Healthy, (await client.UndrainStorageNodeAsync(id, token).ConfigureAwait(false)).State, "back in use");
                PepperXException refused = await ExpectAsync<PepperXException>(() => client.RetireStorageNodeAsync(id, false, token), "retire in use").ConfigureAwait(false);
                SdkSuites.AssertEqual(409, refused.StatusCode, "retire in use");

                RebalancePlan plan = await client.CreateRebalancePlanAsync(5, token).ConfigureAwait(false);
                for (int i = 0; i < 150 && plan.State == RebalancePlanStateEnum.Planning; i++)
                {
                    await Task.Delay(200, token).ConfigureAwait(false);
                    plan = await client.ReadRebalancePlanAsync(plan.Id, token).ConfigureAwait(false) ?? plan;
                }
                SdkSuites.Assert(plan.State != RebalancePlanStateEnum.Planning, "planned");
                long moves = 0;
                await foreach (RebalanceMove move in client.AllRebalanceMovesAsync(plan.Id, null, token).ConfigureAwait(false)) moves++;
                SdkSuites.AssertEqual(plan.TotalMoves, moves, "moves");
                if (plan.State == RebalancePlanStateEnum.Ready) await client.CancelRebalancePlanAsync(plan.Id, token).ConfigureAwait(false);
                await ExpectAsync<DataLossConfirmationRequiredException>(() => client.PurgeOrphanShardsAsync(new OrphanPurgeRequest { OlderThanHours = 24 }, token), "purge").ConfigureAwait(false);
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

        private sealed class Progress : IProgress<StorageJob>
        {
            internal List<string> States { get; } = new List<string>();

            public void Report(StorageJob value)
            {
                States.Add(value.State.ToString());
            }
        }

        private sealed class FakeHandler : HttpMessageHandler
        {
            internal List<string> Lines { get; } = new List<string>();

            internal List<JsonNode?> Bodies { get; } = new List<JsonNode?>();

            private readonly Func<int, int> _Status;
            private readonly Func<int, string> _Body;

            internal FakeHandler(Func<int, int> status, Func<int, string> body)
            {
                _Status = status;
                _Body = body;
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                int index = Lines.Count;
                Lines.Add(request.Method.Method + " " + request.RequestUri!.PathAndQuery);
                Bodies.Add(request.Content == null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)));
                return new HttpResponseMessage((HttpStatusCode)_Status(index))
                {
                    RequestMessage = request,
                    Content = new StringContent(_Body(index), Encoding.UTF8, "application/json")
                };
            }
        }

        #endregion
    }
}
