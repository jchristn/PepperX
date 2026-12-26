namespace PepperX.Sdk.Test.Automated
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Text.Json.Serialization;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk;
    using PepperX.Sdk.Models;
    using PepperX.Sdk.Warden;
    using Touchstone.Core;

    /// <summary>
    /// Open files and locks of NFS and SMB clients: unit tests that run every call of <c>sdk/fixtures/files/file-holds.json</c>
    /// through a fake HTTP handler and an in-process WebSocket server, on the controller's clients and on Warden's management
    /// client, and live tests that open a file through the internal state routes, list it, and release it.
    /// </summary>
    public static class FileHoldSuites
    {
        #region Private-Members

        private const string U = "SdkFileHoldsUnit";
        private const string L = "SdkFileHolds";
        private const string TenantId = "ten_1";

        private static readonly JsonObject _Fixture = LoadFixture();
        private static readonly JsonSerializerOptions _Json = CreateOptions(null);
        private static readonly JsonSerializerOptions _CamelJson = CreateOptions(JsonNamingPolicy.CamelCase);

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
                string name = call["Case"]!.GetValue<string>();
                cases.Add(Unit(name, name + " sends its REST request and envelope, and maps every field", () => CallAsync(call)));
            }

            foreach (JsonNode? node in _Fixture["Refusals"]!.AsArray())
            {
                JsonObject refusal = node!.AsObject();
                string name = refusal["Case"]!.GetValue<string>();
                cases.Add(Unit("Refused" + name, "A refused release throws over REST, WebSockets, and Warden: " + name, () => RefusalAsync(refusal)));
            }

            foreach (JsonNode? node in _Fixture["WardenCalls"]!.AsArray())
            {
                JsonObject call = node!.AsObject();
                string name = call["Case"]!.GetValue<string>();
                cases.Add(Unit("Warden" + name, "Warden: " + name + " sends its request and maps every field, enums camelCase", () => WardenCallAsync(call)));
            }

            cases.Add(Unit("OptionalFields", "Fields the server leaves out are null", OptionalFieldsAsync));
            cases.Add(Unit("Requests", "Requests send only what is set, an empty container list too; null is refused before anything is sent", RequestsAsync));
            cases.Add(Unit("AllPages", "All-pages helpers follow tokens and keep the query", AllPagesAsync));
            cases.Add(Unit("WardenListLimits", "Warden's GET list refuses more than one container and search text before anything is sent", WardenListLimitsAsync));
            return new TestSuiteDescriptor(U, "SDK: open files and locks (unit)", cases);
        }

        /// <summary>
        /// Build the live suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor LiveSuite()
        {
            return new TestSuiteDescriptor(L, "SDK: open files and locks", new List<TestCaseDescriptor>
            {
                SdkSuites.AdminCase(L, "Rest", "An open file is listed and released by ID and by client over REST", LiveRestAsync),
                SdkSuites.AdminCase(L, "Websocket", "The same over WebSockets", LiveWebsocketAsync)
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
                string candidate = Path.Combine(directory.FullName, "sdk", "fixtures", "files", "file-holds.json");
                if (!File.Exists(candidate)) candidate = Path.Combine(directory.FullName, "fixtures", "files", "file-holds.json");
                if (File.Exists(candidate)) return JsonNode.Parse(File.ReadAllText(candidate))!.AsObject();
                directory = directory.Parent;
            }
            throw new FileNotFoundException("File hold fixture not found.");
        }

        private static JsonSerializerOptions CreateOptions(JsonNamingPolicy? naming)
        {
            JsonSerializerOptions options = new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, PropertyNamingPolicy = naming };
            options.Converters.Add(new JsonStringEnumConverter(naming));
            return options;
        }

        private static PepperXRestClient FakeRest(HttpMessageHandler handler)
        {
            return new PepperXRestClient("http://127.0.0.1:1", new HttpClient(handler));
        }

        private static WardenFileHoldCollection WardenHolds(WardenManagementClient client)
        {
            return client.Tenant(TenantId).FileProtocols.Holds;
        }

        private static VersioningSuites.FakeWebsocketServer Server(int status, string member, JsonNode answer)
        {
            return new VersioningSuites.FakeWebsocketServer(request => new JsonObject
            {
                ["RequestId"] = request["RequestId"]!.DeepClone(),
                ["Type"] = "Response",
                ["Success"] = status == 200,
                ["StatusCode"] = status,
                [member] = answer.DeepClone()
            });
        }

        private static void CheckJson(JsonNode? expected, JsonNode? actual, string what)
        {
            SdkSuites.Assert(JsonNode.DeepEquals(expected, actual), what + ": expected " + expected?.ToJsonString() + ", got " + actual?.ToJsonString());
        }

        private static void CheckAnswer(JsonNode answer, object result, JsonSerializerOptions options)
        {
            JsonObject wire = JsonSerializer.SerializeToNode(result, result.GetType(), options)!.AsObject();
            foreach (KeyValuePair<string, JsonNode?> field in answer.AsObject())
            {
                // Warden's page has no start and end.
                if (String.Equals(field.Key, "startUtc", StringComparison.Ordinal) || String.Equals(field.Key, "endUtc", StringComparison.Ordinal)) continue;
                CheckJson(field.Value, wire[field.Key], "answer " + field.Key);
            }
        }

        private static async Task<object> InvokeAsync(PepperXRestClient client, JsonObject call)
        {
            if (call["Name"]!.GetValue<string>() == "EnumerateFileHolds") return await client.EnumerateFileHoldsAsync(call["Request"].Deserialize<FileHoldQuery>(_Json)).ConfigureAwait(false);
            return await client.ReleaseFileHoldsAsync(call["Request"].Deserialize<FileHoldReleaseRequest>(_Json)!).ConfigureAwait(false);
        }

        private static async Task<object> InvokeAsync(PepperXWebsocketClient client, JsonObject call)
        {
            if (call["Name"]!.GetValue<string>() == "EnumerateFileHolds") return await client.EnumerateFileHoldsAsync(call["Request"].Deserialize<FileHoldQuery>(_Json)).ConfigureAwait(false);
            return await client.ReleaseFileHoldsAsync(call["Request"].Deserialize<FileHoldReleaseRequest>(_Json)!).ConfigureAwait(false);
        }

        private static async Task CallAsync(JsonObject call)
        {
            JsonNode answer = call["Answer"]!;
            RecordingHandler handler = new RecordingHandler(_ => 200, _ => answer.ToJsonString());
            using (PepperXRestClient client = FakeRest(handler))
            {
                CheckAnswer(answer, await InvokeAsync(client, call).ConfigureAwait(false), _Json);
                SdkSuites.AssertEqual(call["Rest"]!["Method"] + " " + call["Rest"]!["Path"], handler.Lines[0], "request line");
                CheckJson(call["Request"], handler.Bodies[0], "body");
            }

            using (VersioningSuites.FakeWebsocketServer server = Server(200, "Result", answer))
            await using (PepperXWebsocketClient client = new PepperXWebsocketClient(server.Url))
            {
                await client.ConnectAsync(CancellationToken.None).ConfigureAwait(false);
                CheckAnswer(answer, await InvokeAsync(client, call).ConfigureAwait(false), _Json);
                JsonObject sent = server.Last!;
                SdkSuites.AssertEqual(call["Websocket"]!["Operation"]!.GetValue<string>(), sent["Operation"]!.GetValue<string>(), "operation");
                SdkSuites.Assert(sent["Key"] == null && sent["Container"] == null, "no key and no container");
                CheckJson(call["Request"], sent["Body"], "envelope body");
            }
        }

        private static async Task RefusalAsync(JsonObject refusal)
        {
            JsonNode error = refusal["Error"]!;
            int status = refusal["Status"]!.GetValue<int>();
            FileHoldReleaseRequest request = refusal["Request"].Deserialize<FileHoldReleaseRequest>(_Json)!;
            using (PepperXRestClient rest = FakeRest(new RecordingHandler(_ => status, _ => error.ToJsonString())))
            using (VersioningSuites.FakeWebsocketServer server = Server(status, "Error", error))
            await using (PepperXWebsocketClient websocket = new PepperXWebsocketClient(server.Url))
            {
                await websocket.ConnectAsync(CancellationToken.None).ConfigureAwait(false);
                foreach (PepperXException thrown in new PepperXException[]
                {
                    await ExpectAsync<PepperXException>(() => rest.ReleaseFileHoldsAsync(request), "REST").ConfigureAwait(false),
                    await ExpectAsync<PepperXException>(() => websocket.ReleaseFileHoldsAsync(request), "WebSocket").ConfigureAwait(false)
                })
                {
                    SdkSuites.AssertEqual(status, thrown.StatusCode, "status");
                    SdkSuites.AssertEqual(error["Error"]!.GetValue<string>(), thrown.ErrorType.ToString(), "classification");
                    SdkSuites.AssertEqual(error["Message"]!.GetValue<string>(), thrown.Message, "message");
                }
            }

            JsonObject body = new JsonObject { ["error"] = error["Error"]!.DeepClone(), ["message"] = error["Message"]!.DeepClone() };
            using (WardenManagementClient warden = new WardenManagementClient("http://127.0.0.1:1", new HttpClient(new RecordingHandler(_ => status, _ => body.ToJsonString()))))
            {
                WardenException refused = await ExpectAsync<WardenException>(() => WardenHolds(warden).ReleaseAsync(request), "Warden").ConfigureAwait(false);
                SdkSuites.AssertEqual(status, refused.StatusCode, "Warden status");
                SdkSuites.AssertEqual(error["Error"]!.GetValue<string>(), refused.Code, "Warden code");
            }
        }

        private static async Task WardenCallAsync(JsonObject call)
        {
            JsonNode answer = call["Answer"]!;
            RecordingHandler handler = new RecordingHandler(_ => 200, _ => answer.ToJsonString());
            using (WardenManagementClient client = new WardenManagementClient("http://127.0.0.1:1", new HttpClient(handler)))
            {
                WardenFileHoldCollection holds = WardenHolds(client);
                string method = call["Method"]!.GetValue<string>();
                object result;
                if (method == "release") result = await holds.ReleaseAsync(call["Request"].Deserialize<FileHoldReleaseRequest>(_CamelJson)!).ConfigureAwait(false);
                else
                {
                    WardenFileHoldQuery query = call["Request"].Deserialize<WardenFileHoldQuery>(_CamelJson)!;
                    result = method == "list" ? await holds.ListAsync(query).ConfigureAwait(false) : await holds.EnumerateAsync(query).ConfigureAwait(false);
                }

                CheckAnswer(answer, result, _CamelJson);
                string line = call["Rest"]!["Method"] + " " + call["Rest"]!["Path"];
                if (method != "list")
                {
                    SdkSuites.AssertEqual(line, handler.Lines[0], "request line");
                    CheckJson(call["Request"], handler.Bodies[0], "body");
                    return;
                }

                string[] parts = handler.Lines[0].Split('?');
                SdkSuites.AssertEqual(line, parts[0], "request line");
                JsonObject sent = new JsonObject();
                foreach (string pair in parts[1].Split('&'))
                {
                    string[] sides = pair.Split('=');
                    sent[sides[0]] = Uri.UnescapeDataString(sides[1]);
                }
                CheckJson(call["Rest"]!["Query"], sent, "query string");
            }
        }

        private static async Task OptionalFieldsAsync()
        {
            using (PepperXRestClient client = FakeRest(new RecordingHandler(_ => 200, _ => _Fixture["Calls"]![0]!["Answer"]!.ToJsonString())))
            {
                List<FileHold> holds = (await client.EnumerateFileHoldsAsync().ConfigureAwait(false)).Objects;
                FileHold bare = holds[2];
                SdkSuites.Assert(bare.ClientName == null && bare.Container == null && bare.ObjectId == null && bare.Path == null && bare.Owner == null, "names are null");
                SdkSuites.Assert(bare.LastSeenUtc == null && bare.ExpiresUtc == null, "times are null");
                SdkSuites.AssertEqual(0, bare.Ranges.Count, "an open has no ranges");
                SdkSuites.AssertEqual(UInt64.MaxValue - 1, holds[0].Ranges[1].Offset, "an offset of 64 bits");
                SdkSuites.AssertEqual(FileShareModeEnum.Both, holds[1].Access, "access");
            }
        }

        private static async Task RequestsAsync()
        {
            RecordingHandler handler = new RecordingHandler(_ => 200, _ => "{\"Released\":1}");
            using (PepperXRestClient rest = FakeRest(handler))
            {
                FileHoldReleaseResult result = await rest.ReleaseFileHoldsAsync(new FileHoldReleaseRequest { Id = "a" }).ConfigureAwait(false);
                SdkSuites.AssertEqual(1, result.Released, "released");
                SdkSuites.AssertEqual(0, result.Items.Count, "no items");
                CheckJson(JsonNode.Parse("{\"Id\":\"a\"}"), handler.Bodies[0], "one");
                // Left out, it would mean every container.
                await rest.ReleaseFileHoldsAsync(new FileHoldReleaseRequest { ClientId = "c", Containers = new List<string>() }).ConfigureAwait(false);
                CheckJson(JsonNode.Parse("{\"ClientId\":\"c\",\"Containers\":[]}"), handler.Bodies[1], "no container");
                await ExpectAsync<ArgumentNullException>(() => rest.ReleaseFileHoldsAsync(null!), "null request").ConfigureAwait(false);
                SdkSuites.AssertEqual(2, handler.Lines.Count, "nothing sent for null");
            }
            await using (PepperXWebsocketClient websocket = new PepperXWebsocketClient("ws://127.0.0.1:1/"))
            {
                await ExpectAsync<ArgumentNullException>(() => websocket.ReleaseFileHoldsAsync(null!), "null request over WebSockets").ConfigureAwait(false);
            }
            using (WardenManagementClient warden = new WardenManagementClient("http://127.0.0.1:1", new HttpClient(handler)))
            {
                await ExpectAsync<ArgumentNullException>(() => WardenHolds(warden).ReleaseAsync(null!), "null request to Warden").ConfigureAwait(false);
            }
        }

        private static async Task AllPagesAsync()
        {
            RecordingHandler handler = new RecordingHandler(_ => 200, index => new JsonObject
            {
                ["EndOfResults"] = index == 2,
                ["ContinuationToken"] = index < 2 ? "t" + index : null,
                ["Objects"] = new JsonArray { new JsonObject { ["Id"] = "h" + index } }
            }.ToJsonString());
            using (PepperXRestClient client = FakeRest(handler))
            {
                FileHoldQuery query = new FileHoldQuery { MaxResults = 1, Kind = FileHoldKindEnum.Lock };
                List<string> ids = new List<string>();
                await foreach (FileHold hold in client.AllFileHoldsAsync(query).ConfigureAwait(false)) ids.Add(hold.Id);
                SdkSuites.AssertEqual("h0,h1,h2", String.Join(",", ids), "holds");
                List<string> pages = handler.Bodies.ConvertAll(body => body!["Kind"] + ":" + body["ContinuationToken"]);
                SdkSuites.AssertEqual("Lock:,Lock:t0,Lock:t1", String.Join(",", pages), "pages asked for");
                SdkSuites.Assert(query.ContinuationToken == null, "the query is unchanged");
            }

            RecordingHandler wardenHandler = new RecordingHandler(_ => 200, index => index == 0
                ? "{\"endOfResults\":false,\"continuationToken\":\"t0\",\"objects\":[{\"id\":\"h0\"}]}"
                : "{\"endOfResults\":true,\"objects\":[{\"id\":\"h1\"}]}");
            using (WardenManagementClient warden = new WardenManagementClient("http://127.0.0.1:1", new HttpClient(wardenHandler)))
            {
                List<string> ids = new List<string>();
                await foreach (FileHold hold in WardenHolds(warden).AllAsync(new WardenFileHoldQuery { Protocol = FileStateProtocolEnum.Smb }).ConfigureAwait(false)) ids.Add(hold.Id);
                SdkSuites.AssertEqual("h0,h1", String.Join(",", ids), "Warden holds");
                CheckJson(JsonNode.Parse("{\"protocol\":\"smb\",\"continuationToken\":\"t0\"}"), wardenHandler.Bodies[1], "Warden's second page");
            }
        }

        private static async Task WardenListLimitsAsync()
        {
            RecordingHandler handler = new RecordingHandler(_ => 200, _ => "{}");
            using (WardenManagementClient warden = new WardenManagementClient("http://127.0.0.1:1", new HttpClient(handler)))
            {
                await ExpectAsync<ArgumentException>(() => WardenHolds(warden).ListAsync(new WardenFileHoldQuery { Containers = new List<string> { "a", "b" } }), "two containers").ConfigureAwait(false);
                await ExpectAsync<ArgumentException>(() => WardenHolds(warden).ListAsync(new WardenFileHoldQuery { Search = "a" }), "search").ConfigureAwait(false);
                SdkSuites.AssertEqual(0, handler.Lines.Count, "nothing sent");
            }
        }

        // The internal state routes stand in for an NFS or SMB client. The SDK does not offer them.
        private static async Task OpenAsync(string container, long objectId, string clientId, CancellationToken token)
        {
            using (HttpClient http = new HttpClient())
            {
                string state = SdkSuites.RestUrl.TrimEnd('/') + "/v1.0/containers/" + container + "/fs/state/";
                await PostAsync(http, state + "clients", new JsonObject { ["ClientId"] = clientId, ["Protocol"] = "Sdk" }, token).ConfigureAwait(false);
                await PostAsync(http, state + "opens", new JsonObject { ["ObjectId"] = objectId, ["ClientId"] = clientId, ["Access"] = "Read", ["Deny"] = "Write" }, token).ConfigureAwait(false);
            }
        }

        private static async Task PostAsync(HttpClient http, string url, JsonObject body, CancellationToken token)
        {
            using (StringContent content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"))
            using (HttpResponseMessage response = await http.PostAsync(url, content, token).ConfigureAwait(false))
            {
                SdkSuites.AssertEqual(201, (int)response.StatusCode, "POST " + url);
            }
        }

        private static Task LiveRestAsync(CancellationToken token)
        {
            return LiveAsync((client, query) => client.EnumerateFileHoldsAsync(query, token), (client, request) => client.ReleaseFileHoldsAsync(request, token), token);
        }

        private static async Task LiveWebsocketAsync(CancellationToken token)
        {
            await using (PepperXWebsocketClient websocket = SdkSuites.Websocket())
            {
                await websocket.ConnectAsync(token).ConfigureAwait(false);
                await LiveAsync((_, query) => websocket.EnumerateFileHoldsAsync(query, token), (_, request) => websocket.ReleaseFileHoldsAsync(request, token), token).ConfigureAwait(false);
            }
        }

        private static async Task LiveAsync(Func<PepperXRestClient, FileHoldQuery, Task<EnumerationResult<FileHold>>> list, Func<PepperXRestClient, FileHoldReleaseRequest, Task<FileHoldReleaseResult>> release, CancellationToken token)
        {
            using (PepperXRestClient client = SdkSuites.Rest(TimeSpan.FromSeconds(60)))
            {
                string container = SdkSuites.NewContainerName();
                string clientId = "sdk-" + Guid.NewGuid().ToString("N");
                await client.CreateContainerAsync(container, null, token).ConfigureAwait(false);
                try
                {
                    await client.WriteFileByPathAsync(container, "a.txt", Encoding.UTF8.GetBytes("abc"), token: token).ConfigureAwait(false);
                    FileResolution? file = await client.ResolvePathAsync(container, "a.txt", token: token).ConfigureAwait(false);
                    await OpenAsync(container, file!.Object!.ObjectId, clientId, token).ConfigureAwait(false);

                    FileHoldQuery query = new FileHoldQuery { Containers = new List<string> { container }, ClientId = clientId, Kind = FileHoldKindEnum.Open, Protocol = FileStateProtocolEnum.Nfs };
                    EnumerationResult<FileHold> page = await list(client, query).ConfigureAwait(false);
                    SdkSuites.AssertEqual(1, page.Objects.Count, "listed");
                    FileHold hold = page.Objects[0];
                    SdkSuites.AssertEqual(container, hold.Container, "container");
                    SdkSuites.AssertEqual("a.txt", hold.Path, "path");
                    SdkSuites.AssertEqual(FileShareModeEnum.Read, hold.Access, "access");
                    SdkSuites.AssertEqual(FileShareModeEnum.Write, hold.Deny, "deny");
                    query.Kind = FileHoldKindEnum.Lock;
                    SdkSuites.AssertEqual(0, (await list(client, query).ConfigureAwait(false)).Objects.Count, "no locks");
                    query.Kind = null;

                    FileHoldReleaseResult released = await release(client, new FileHoldReleaseRequest { Id = hold.Id, Reason = "SDK test" }).ConfigureAwait(false);
                    SdkSuites.AssertEqual(1, released.Released, "released by ID");
                    SdkSuites.AssertEqual(FileHoldReleaseOutcomeEnum.Released, released.Items[0].Outcome, "outcome");
                    SdkSuites.AssertEqual(hold.Id, released.Items[0].Hold.Id, "what was released");
                    PepperXException gone = await ExpectAsync<PepperXException>(() => release(client, new FileHoldReleaseRequest { Id = hold.Id }), "released again").ConfigureAwait(false);
                    SdkSuites.AssertEqual(404, gone.StatusCode, "released again");

                    await OpenAsync(container, file.Object.ObjectId, clientId, token).ConfigureAwait(false);
                    SdkSuites.AssertEqual(1, (await release(client, new FileHoldReleaseRequest { ClientId = clientId, Containers = new List<string> { container } }).ConfigureAwait(false)).Released, "released by client");
                    SdkSuites.AssertEqual(0, (await list(client, query).ConfigureAwait(false)).Objects.Count, "nothing left");
                    PepperXException both = await ExpectAsync<PepperXException>(() => release(client, new FileHoldReleaseRequest { Id = hold.Id, ClientId = clientId }), "both").ConfigureAwait(false);
                    SdkSuites.AssertEqual(400, both.StatusCode, "both");
                }
                finally
                {
                    await client.DeleteContainerAsync(container, true, token).ConfigureAwait(false);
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
    }
}
