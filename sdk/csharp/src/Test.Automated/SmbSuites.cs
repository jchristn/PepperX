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
    /// File sharing: unit tests that run every call of <c>sdk/fixtures/files/smb.json</c> through a fake HTTP handler and
    /// an in-process WebSocket server, and live tests that create, change, and delete an SMB account and share over REST
    /// and WebSockets.
    /// </summary>
    public static class SmbSuites
    {
        #region Private-Members

        private const string U = "SdkSmbUnit";
        private const string L = "SdkSmb";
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
            cases.Add(Unit("SettingsAccount", "Changing an account from Smb.Accounts throws a 409 Conflict over both transports", SettingsAccountAsync));
            cases.Add(Unit("Defaults", "A share request with only the required fields sends the defaults and nothing the server does not know", DefaultsAsync));
            cases.Add(Unit("Identifiers", "An empty share ID or account name is refused before anything is sent", IdentifiersAsync));
            cases.Add(Unit("AllPages", "All-pages helpers follow tokens and keep the query", AllPagesAsync));
            cases.Add(Unit("Settings", "The settings response maps the Smb block and the SMB protocol; an update sends the Smb fields", SettingsAsync));
            return new TestSuiteDescriptor(U, "SDK: SMB shares and accounts (unit)", cases);
        }

        /// <summary>
        /// Build the live suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor LiveSuite()
        {
            return new TestSuiteDescriptor(L, "SDK: SMB shares and accounts", new List<TestCaseDescriptor>
            {
                SdkSuites.AdminCase(L, "Lifecycle", "Account and share create, read, list, update, password, refuse, and delete over REST", LiveRestAsync),
                SdkSuites.AdminCase(L, "Websocket", "The same operations over WebSockets", LiveWebsocketAsync),
                SdkSuites.AdminCase(L, "Settings", "The settings show the Smb block and the SMB protocol", LiveSettingsAsync)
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
                string candidate = Path.Combine(directory.FullName, "sdk", "fixtures", "files", "smb.json");
                if (!File.Exists(candidate)) candidate = Path.Combine(directory.FullName, "fixtures", "files", "smb.json");
                if (File.Exists(candidate)) return JsonNode.Parse(File.ReadAllText(candidate))!.AsObject();
                directory = directory.Parent;
            }
            throw new FileNotFoundException("SMB fixture not found.");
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
                    case "id":
                    case "name": arguments.Add(call["Id"]!.GetValue<string>()); break;
                    case "password": arguments.Add(call["Password"]!.GetValue<string>()); break;
                    case "token": arguments.Add(CancellationToken.None); break;
                    default: arguments.Add(call["Request"].Deserialize(parameter.ParameterType, _Json)); break;
                }
            }
            Task task = (Task)method.Invoke(client, arguments.ToArray())!;
            await task.ConfigureAwait(false);
            return task.GetType().GetProperty("Result")!.GetValue(task);
        }

        private static void CheckSame(JsonNode? expected, JsonNode? actual, string what)
        {
            if (expected == null)
            {
                SdkSuites.Assert(actual == null, what + ": no body expected, got " + actual);
                return;
            }
            SdkSuites.Assert(actual != null, what + ": a body was expected");
            foreach (KeyValuePair<string, JsonNode?> field in expected.AsObject())
            {
                SdkSuites.Assert(JsonNode.DeepEquals(field.Value, actual![field.Key]), what + " " + field.Key + ": expected " + field.Value + ", got " + actual[field.Key]);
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
            CheckSame(record, wire, "result");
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
                CheckSame(call["Request"], handler.Bodies[0], "body");
                if (call["Type"]?.GetValue<string>().EndsWith("Request", StringComparison.Ordinal) == true || call["Name"]!.GetValue<string>().Contains("Password", StringComparison.Ordinal))
                {
                    SdkSuites.AssertEqual(call["Request"]!.AsObject().Count, handler.Bodies[0]!.AsObject().Count, "fields of the body");
                }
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
                SdkSuites.Assert(sent["Container"] == null, "no container");
                CheckSame(call["Websocket"]!["Body"] ?? call["Request"], sent["Body"], "envelope body");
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
                            SdkSuites.AssertEqual(ApiErrorEnum.NotFound, thrown.ErrorType, name);
                        }
                    }
                }
            }
        }

        private static async Task SettingsAccountAsync()
        {
            JsonNode error = _Fixture["SettingsAccount"]!;
            using (PepperXRestClient rest = FakeRest(new FakeHandler(_ => 409, _ => error.ToJsonString())))
            using (VersioningSuites.FakeWebsocketServer server = new VersioningSuites.FakeWebsocketServer(request => Failure(request, error)))
            await using (PepperXWebsocketClient websocket = new PepperXWebsocketClient(server.Url))
            {
                await websocket.ConnectAsync(CancellationToken.None).ConfigureAwait(false);
                foreach (PepperXException thrown in new PepperXException[]
                {
                    await ExpectAsync<PepperXException>(() => rest.DeleteSmbAccountAsync("backup"), "REST delete").ConfigureAwait(false),
                    await ExpectAsync<PepperXException>(() => rest.GenerateSmbAccountPasswordAsync("backup"), "REST generate").ConfigureAwait(false),
                    await ExpectAsync<PepperXException>(() => websocket.DeleteSmbAccountAsync("backup"), "WebSocket delete").ConfigureAwait(false),
                    await ExpectAsync<PepperXException>(() => websocket.UpdateSmbAccountAsync("backup", new SmbAccountRequest { Uid = 1 }), "WebSocket update").ConfigureAwait(false)
                })
                {
                    SdkSuites.AssertEqual(409, thrown.StatusCode, "status");
                    SdkSuites.AssertEqual(ApiErrorEnum.Conflict, thrown.ErrorType, "classification");
                    SdkSuites.AssertEqual(error["Message"]!.GetValue<string>(), thrown.Message, "message");
                }
            }
        }

        private static async Task DefaultsAsync()
        {
            FakeHandler handler = new FakeHandler(_ => 201, _ => _Fixture["Records"]!["SmbShare"]!.ToJsonString());
            using (PepperXRestClient client = FakeRest(handler))
            {
                await client.CreateSmbShareAsync(new SmbShareRequest { ContainerName = "shop", ClientNetworks = new List<string> { "10.0.4.0/24" } }).ConfigureAwait(false);
                JsonNode expected = JsonNode.Parse("{\"ContainerName\":\"shop\",\"ClientNetworks\":[\"10.0.4.0/24\"],\"ReadOnly\":false,\"GuestAccess\":\"ReadWrite\",\"Encryption\":\"Preferred\",\"WriteThroughAlways\":false}")!;
                SdkSuites.Assert(JsonNode.DeepEquals(expected, handler.Bodies[0]), "share body: " + handler.Bodies[0]);

                await client.CreateSmbAccountAsync(new SmbAccountRequest { Name = "bob" }).ConfigureAwait(false);
                SdkSuites.Assert(JsonNode.DeepEquals(JsonNode.Parse("{\"Name\":\"bob\"}"), handler.Bodies[1]), "account body: " + handler.Bodies[1]);
            }
        }

        private static async Task IdentifiersAsync()
        {
            FakeHandler handler = new FakeHandler(_ => 200, _ => "{}");
            using (PepperXRestClient rest = FakeRest(handler))
            {
                await ExpectAsync<ArgumentException>(() => rest.ReadSmbShareAsync(String.Empty), "empty share ID").ConfigureAwait(false);
                await ExpectAsync<ArgumentException>(() => rest.DeleteSmbAccountAsync(String.Empty), "empty account name").ConfigureAwait(false);
                await ExpectAsync<ArgumentNullException>(() => rest.SetSmbAccountPasswordAsync("alice", null!), "null password").ConfigureAwait(false);
                await ExpectAsync<ArgumentNullException>(() => rest.CreateSmbShareAsync(null!), "null request").ConfigureAwait(false);
                SdkSuites.AssertEqual(0, handler.Lines.Count, "nothing sent");
            }
            await using (PepperXWebsocketClient websocket = new PepperXWebsocketClient("ws://127.0.0.1:1/"))
            {
                await ExpectAsync<ArgumentException>(() => websocket.ReadSmbAccountAsync(String.Empty), "empty account name over WebSockets").ConfigureAwait(false);
            }
        }

        private static async Task AllPagesAsync()
        {
            FakeHandler shares = new FakeHandler(_ => 200, index => new JsonObject
            {
                ["EndOfResults"] = index == 2,
                ["ContinuationToken"] = index < 2 ? "t" + index : null,
                ["Objects"] = new JsonArray { new JsonObject { ["Id"] = "shr_" + index } }
            }.ToJsonString());
            using (PepperXRestClient client = FakeRest(shares))
            {
                SmbShareQuery query = new SmbShareQuery { MaxResults = 1, Container = "shop" };
                List<string> ids = new List<string>();
                await foreach (SmbShare share in client.AllSmbSharesAsync(query).ConfigureAwait(false)) ids.Add(share.Id);
                SdkSuites.AssertEqual("shr_0,shr_1,shr_2", String.Join(",", ids), "shares");
                List<string> pages = shares.Bodies.ConvertAll(body => body!["Container"] + ":" + body["ContinuationToken"]);
                SdkSuites.AssertEqual("shop:,shop:t0,shop:t1", String.Join(",", pages), "pages asked for");
                SdkSuites.Assert(query.ContinuationToken == null, "the query is unchanged");
            }

            FakeHandler accounts = new FakeHandler(_ => 200, index => new JsonObject
            {
                ["EndOfResults"] = index == 1,
                ["ContinuationToken"] = index < 1 ? "t" + index : null,
                ["Objects"] = new JsonArray { new JsonObject { ["Name"] = "user" + index, ["Source"] = "Settings" } }
            }.ToJsonString());
            using (PepperXRestClient client = FakeRest(accounts))
            {
                List<string> names = new List<string>();
                await foreach (SmbAccount account in client.AllSmbAccountsAsync(new SmbAccountQuery { Source = SmbAccountSourceEnum.Settings }).ConfigureAwait(false))
                {
                    SdkSuites.AssertEqual(SmbAccountSourceEnum.Settings, account.Source, "source");
                    names.Add(account.Name);
                }
                SdkSuites.AssertEqual("user0,user1", String.Join(",", names), "accounts");
                SdkSuites.AssertEqual("Settings", accounts.Bodies[1]!["Source"]!.GetValue<string>(), "filter kept");
            }
        }

        private static async Task SettingsAsync()
        {
            JsonObject settings = _Fixture["Settings"]!.AsObject();
            FakeHandler handler = new FakeHandler(_ => 200, _ => settings.ToJsonString());
            using (PepperXRestClient client = FakeRest(handler))
            {
                ServerSettings read = await client.ReadSettingsAsync().ConfigureAwait(false);
                ProtocolSettings? smb = read.Protocols.Find(p => p.Name == "SMB");
                SdkSuites.AssertEqual(10445, smb!.PublicPort, "public port");
                SdkSuites.Assert(smb.Running == false, "not running until a restart");
                SdkSuites.Assert(smb != null, "SMB protocol entry");
                SdkSuites.AssertEqual("smb", smb!.Scheme, "scheme");
                SdkSuites.AssertEqual(445, smb.Port, "port");
                JsonNode wire = JsonSerializer.SerializeToNode(read.Smb, _Json)!;
                CheckSame(settings["Smb"], wire, "Smb");
                SdkSuites.AssertEqual(settings["Smb"]!.AsObject().Count, wire.AsObject().Count, "fields of Smb");

                JsonObject update = _Fixture["SettingsUpdate"]!.AsObject();
                SettingsUpdateRequest request = update.Deserialize<SettingsUpdateRequest>(_Json)!;
                await client.UpdateSettingsAsync(request).ConfigureAwait(false);
                SdkSuites.Assert(JsonNode.DeepEquals(update, handler.Bodies[1]), "update body: " + handler.Bodies[1]);
            }
        }

        private static async Task LiveRestAsync(CancellationToken token)
        {
            using (PepperXRestClient client = SdkSuites.Rest(TimeSpan.FromSeconds(60)))
            {
                string container = SdkSuites.NewContainerName();
                string account = "sdk" + Guid.NewGuid().ToString("N").Substring(0, 12);
                await client.CreateContainerAsync(container, null, token).ConfigureAwait(false);
                string? shareId = null;
                try
                {
                    ServerSettings settings = await client.ReadSettingsAsync(token).ConfigureAwait(false);
                    string password = new string('p', Math.Max(12, settings.Smb.MinAccountPasswordLength));

                    SmbAccount created = await client.CreateSmbAccountAsync(new SmbAccountRequest { Name = account, Uid = 1000, Gid = 1001, Groups = new List<long> { 2000 }, Password = password }, token).ConfigureAwait(false);
                    SdkSuites.AssertEqual(account, created.Name, "account name");
                    SdkSuites.Assert(created.HasPassword, "has a password");
                    SdkSuites.AssertEqual(SmbAccountSourceEnum.Api, created.Source, "source");
                    SmbAccount? read = await client.ReadSmbAccountAsync(account.ToUpperInvariant(), token).ConfigureAwait(false);
                    SdkSuites.AssertEqual(1001L, read?.Gid, "read ignoring case");
                    SmbAccount updated = await client.UpdateSmbAccountAsync(account, new SmbAccountRequest { Uid = 1002, Gid = 1003 }, token).ConfigureAwait(false);
                    SdkSuites.AssertEqual(1002L, updated.Uid, "uid changed");
                    SdkSuites.Assert(updated.HasPassword, "password kept");
                    SmbAccountPasswordResult set = await client.SetSmbAccountPasswordAsync(account, password + "x", token).ConfigureAwait(false);
                    SdkSuites.Assert(set.Password == null, "a set password is not returned");
                    SmbAccountPasswordResult generated = await client.GenerateSmbAccountPasswordAsync(account, token).ConfigureAwait(false);
                    SdkSuites.Assert(!String.IsNullOrEmpty(generated.Password), "a generated password is returned");
                    PepperXException tooShort = await ExpectAsync<PepperXException>(() => client.SetSmbAccountPasswordAsync(account, "short", token), "too short").ConfigureAwait(false);
                    SdkSuites.AssertEqual(400, tooShort.StatusCode, "too short");
                    List<string> names = new List<string>();
                    await foreach (SmbAccount item in client.AllSmbAccountsAsync(new SmbAccountQuery { Prefix = account, Source = SmbAccountSourceEnum.Api }, token).ConfigureAwait(false)) names.Add(item.Name);
                    SdkSuites.AssertEqual(account, String.Join(",", names), "listed by prefix");

                    SmbShare share = await client.CreateSmbShareAsync(new SmbShareRequest
                    {
                        Name = container,
                        ContainerName = container,
                        ClientNetworks = new List<string> { "127.0.0.0/8" },
                        Accounts = new List<string> { account }
                    }, token).ConfigureAwait(false);
                    shareId = share.Id;
                    SdkSuites.Assert(share.Id.StartsWith("shr_", StringComparison.Ordinal), "share ID");
                    SdkSuites.AssertEqual(container, share.ContainerName, "container");
                    SdkSuites.AssertEqual(SmbEncryptionEnum.Preferred, share.Encryption, "encryption default");
                    SmbShare? readShare = await client.ReadSmbShareAsync(share.Id, token).ConfigureAwait(false);
                    SdkSuites.AssertEqual(account, readShare?.Accounts?[0], "accounts");
                    SmbShare changed = await client.UpdateSmbShareAsync(share.Id, new SmbShareRequest
                    {
                        Name = container,
                        ContainerName = container,
                        ClientNetworks = new List<string> { "127.0.0.0/8" },
                        ReadOnly = true,
                        GuestAccess = SmbGuestAccessEnum.ReadOnly
                    }, token).ConfigureAwait(false);
                    SdkSuites.Assert(changed.ReadOnly, "read-only");
                    SdkSuites.Assert(changed.Accounts == null, "every account");
                    SdkSuites.Assert(changed.Warnings != null && changed.Warnings.Count > 0 || settings.Smb.AllowGuest, "guest warning");
                    EnumerationResult<SmbShare> page = await client.EnumerateSmbSharesAsync(new SmbShareQuery { Container = container }, token).ConfigureAwait(false);
                    SdkSuites.AssertEqual(1, page.Objects.Count, "listed by container");
                    PepperXException duplicate = await ExpectAsync<PepperXException>(() => client.CreateSmbShareAsync(new SmbShareRequest { Name = container.ToUpperInvariant(), ContainerName = container, ClientNetworks = new List<string> { "127.0.0.0/8" } }, token), "duplicate name").ConfigureAwait(false);
                    SdkSuites.AssertEqual(409, duplicate.StatusCode, "duplicate name");

                    SdkSuites.Assert(await client.DeleteSmbShareAsync(share.Id, token).ConfigureAwait(false), "share deleted");
                    shareId = null;
                    SdkSuites.Assert(!await client.DeleteSmbShareAsync(share.Id, token).ConfigureAwait(false), "second share delete is false");
                    SdkSuites.Assert(await client.ReadSmbShareAsync(share.Id, token).ConfigureAwait(false) == null, "share gone");
                    SdkSuites.Assert(await client.DeleteSmbAccountAsync(account, token).ConfigureAwait(false), "account deleted");
                    SdkSuites.Assert(!await client.DeleteSmbAccountAsync(account, token).ConfigureAwait(false), "second account delete is false");
                    SdkSuites.Assert(await client.ReadSmbAccountAsync(account, token).ConfigureAwait(false) == null, "account gone");
                }
                finally
                {
                    if (shareId != null) await client.DeleteSmbShareAsync(shareId, token).ConfigureAwait(false);
                    await client.DeleteSmbAccountAsync(account, token).ConfigureAwait(false);
                    await client.DeleteContainerAsync(container, true, token).ConfigureAwait(false);
                }
            }
        }

        private static async Task LiveWebsocketAsync(CancellationToken token)
        {
            using (PepperXRestClient rest = SdkSuites.Rest(TimeSpan.FromSeconds(60)))
            await using (PepperXWebsocketClient client = SdkSuites.Websocket())
            {
                await client.ConnectAsync(token).ConfigureAwait(false);
                string container = SdkSuites.NewContainerName();
                string account = "sdk" + Guid.NewGuid().ToString("N").Substring(0, 12);
                await rest.CreateContainerAsync(container, null, token).ConfigureAwait(false);
                try
                {
                    SmbAccount created = await client.CreateSmbAccountAsync(new SmbAccountRequest { Name = account }, token).ConfigureAwait(false);
                    SdkSuites.Assert(!created.HasPassword, "no password yet");
                    SdkSuites.AssertEqual(65534L, created.Uid, "default uid");
                    SmbAccountPasswordResult generated = await client.GenerateSmbAccountPasswordAsync(account, token).ConfigureAwait(false);
                    SdkSuites.Assert(!String.IsNullOrEmpty(generated.Password), "generated");
                    SdkSuites.Assert((await client.ReadSmbAccountAsync(account, token).ConfigureAwait(false))!.HasPassword, "has a password now");
                    SmbAccount updated = await client.UpdateSmbAccountAsync(account, new SmbAccountRequest { Groups = new List<long> { 5, 6 } }, token).ConfigureAwait(false);
                    SdkSuites.AssertEqual(2, updated.Groups.Count, "groups");
                    SmbAccountPasswordResult set = await client.SetSmbAccountPasswordAsync(account, "correct horse battery staple", token).ConfigureAwait(false);
                    SdkSuites.Assert(set.Password == null, "a set password is not returned");
                    SdkSuites.AssertEqual(1L, (await client.EnumerateSmbAccountsAsync(new SmbAccountQuery { Prefix = account }, token).ConfigureAwait(false)).TotalRecords, "listed");

                    SmbShare share = await client.CreateSmbShareAsync(new SmbShareRequest { ContainerName = container, ClientNetworks = new List<string> { "10.0.0.0/8" } }, token).ConfigureAwait(false);
                    SdkSuites.AssertEqual(container, share.Name, "name defaults to the container");
                    SmbShare changed = await client.UpdateSmbShareAsync(share.Id, new SmbShareRequest { ContainerName = container, ClientNetworks = new List<string> { "10.0.0.0/8" }, WriteThroughAlways = true }, token).ConfigureAwait(false);
                    SdkSuites.Assert(changed.WriteThroughAlways, "write-through");
                    SdkSuites.AssertEqual(share.Id, (await client.ReadSmbShareAsync(share.Id, token).ConfigureAwait(false))?.Id, "read");
                    List<string> ids = new List<string>();
                    await foreach (SmbShare item in client.AllSmbSharesAsync(new SmbShareQuery { Container = container, MaxResults = 1 }, token).ConfigureAwait(false)) ids.Add(item.Id);
                    SdkSuites.AssertEqual(share.Id, String.Join(",", ids), "listed by container");
                    PepperXException missing = await ExpectAsync<PepperXException>(() => client.CreateSmbShareAsync(new SmbShareRequest { ContainerName = container, Path = "no/such/folder", ClientNetworks = new List<string> { "10.0.0.0/8" }, Name = container + "x" }, token), "missing folder").ConfigureAwait(false);
                    SdkSuites.AssertEqual(404, missing.StatusCode, "missing folder");
                    SdkSuites.Assert(await client.DeleteSmbShareAsync(share.Id, token).ConfigureAwait(false), "share deleted");
                    SdkSuites.Assert(!await client.DeleteSmbShareAsync(share.Id, token).ConfigureAwait(false), "second share delete is false");
                    SdkSuites.Assert(await client.ReadSmbShareAsync(share.Id, token).ConfigureAwait(false) == null, "share gone");
                    SdkSuites.Assert(await client.DeleteSmbAccountAsync(account, token).ConfigureAwait(false), "account deleted");
                    SdkSuites.Assert(await client.ReadSmbAccountAsync(account, token).ConfigureAwait(false) == null, "account gone");
                }
                finally
                {
                    await rest.DeleteSmbAccountAsync(account, token).ConfigureAwait(false);
                    await rest.DeleteContainerAsync(container, true, token).ConfigureAwait(false);
                }
            }
        }

        private static async Task LiveSettingsAsync(CancellationToken token)
        {
            using (PepperXRestClient client = SdkSuites.Rest(TimeSpan.FromSeconds(60)))
            {
                ServerSettings settings = await client.ReadSettingsAsync(token).ConfigureAwait(false);
                ProtocolSettings? smb = settings.Protocols.Find(p => p.Name == "SMB");
                SdkSuites.Assert(smb != null, "SMB protocol entry");
                SdkSuites.AssertEqual("smb", smb!.Scheme, "scheme");
                SdkSuites.AssertEqual(settings.Smb.Enabled, smb.Enabled, "enabled agrees");
                SdkSuites.AssertEqual(settings.Smb.Port, smb.Port, "port agrees");
                SdkSuites.Assert(settings.Smb.MinAccountPasswordLength >= 8, "password length");
                SdkSuites.Assert(settings.Smb.EffectiveServerName.Length > 0, "server name");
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
