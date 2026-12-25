namespace PepperX.Sdk.Test.Automated
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk;
    using PepperX.Sdk.Models;
    using Touchstone.Core;

    /// <summary>
    /// NFS export management: unit tests that run <c>sdk/fixtures/files/nfs-exports.json</c> through a fake HTTP handler,
    /// and a live test that creates, lists, reads, replaces, and deletes an export on a node.
    /// </summary>
    public static class NfsExportSuites
    {
        #region Private-Members

        private const string U = "SdkNfsExportsUnit";
        private const string L = "SdkNfsExports";

        private static readonly JsonObject _Fixture = JsonNode.Parse(FixtureExchangeHandler.FixtureText("files", "nfs-exports.json"))!.AsObject();

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the unit suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor UnitSuite()
        {
            return new TestSuiteDescriptor(U, "SDK: NFS exports (unit)", new List<TestCaseDescriptor>
            {
                Unit("Create", "CreateNfsExport sends every field of the request and maps the export with its warnings", CreateAsync),
                Unit("CreateDefaults", "A new request sends the documented defaults; out-of-range IDs and a null request are refused", CreateDefaultsAsync),
                Unit("Enumerate", "EnumerateNfsExports sends its query and maps every field of the page", EnumerateAsync),
                Unit("AllPages", "AllNfsExports follows tokens and keeps the query", AllPagesAsync),
                Unit("Read", "ReadNfsExport escapes the ID, maps the export, and returns null on 404", ReadAsync),
                Unit("Update", "UpdateNfsExport sends the full replacement and maps the warnings; FromExport copies every writable field", UpdateAsync),
                Unit("Delete", "DeleteNfsExport returns true on 204 and false on 404; an empty ID is refused", DeleteAsync),
                Unit("Errors", "BadRequest (with Context.Field), NotFound, Conflict, and NotADirectory throw as classified", ErrorsAsync)
            });
        }

        /// <summary>
        /// Build the live suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor LiveSuite()
        {
            return new TestSuiteDescriptor(L, "SDK: NFS exports", new List<TestCaseDescriptor>
            {
                SdkSuites.AdminCase(L, "Lifecycle", "Create, list by container, read, replace, and delete an export; an invalid CIDR is 400", LiveLifecycleAsync)
            });
        }

        #endregion

        #region Private-Methods-Helpers

        private static TestCaseDescriptor Unit(string caseId, string displayName, Func<Task> body)
        {
            return new TestCaseDescriptor(U, caseId, displayName, _ => body());
        }

        private static PepperXRestClient FakeRest(HttpMessageHandler handler)
        {
            return new PepperXRestClient("http://127.0.0.1:1", new HttpClient(handler));
        }

        private static string RequestLine(JsonObject call)
        {
            return call["Rest"]!["Method"] + " " + call["Rest"]!["Path"];
        }

        private static NfsExportRequest FixtureCreateRequest()
        {
            return new NfsExportRequest
            {
                Name = "shop",
                ContainerName = "shop",
                ClientNetworks = new List<string> { "10.0.4.0/24", "fd00:4::/64" }
            };
        }

        private static void CheckBody(JsonNode expected, JsonNode? actual, string what)
        {
            SdkSuites.Assert(JsonNode.DeepEquals(expected, actual), what + ": expected " + expected.ToJsonString() + ", got " + actual?.ToJsonString());
        }

        private static void CheckExport(JsonObject expected, NfsExport actual, string what)
        {
            SdkSuites.AssertEqual(expected["Id"]!.GetValue<string>(), actual.Id, what + " Id");
            SdkSuites.AssertEqual(expected["Name"]!.GetValue<string>(), actual.Name, what + " Name");
            SdkSuites.AssertEqual(expected["ContainerName"]!.GetValue<string>(), actual.ContainerName, what + " ContainerName");
            SdkSuites.AssertEqual(expected["ContainerId"]!.GetValue<string>(), actual.ContainerId, what + " ContainerId");
            SdkSuites.AssertEqual(expected["Path"]!.GetValue<string>(), actual.Path, what + " Path");
            SdkSuites.AssertEqual(expected["ObjectId"]!.GetValue<long>(), actual.ObjectId, what + " ObjectId");
            List<string> networks = new List<string>();
            foreach (JsonNode? network in expected["ClientNetworks"]!.AsArray()) networks.Add(network!.GetValue<string>());
            SdkSuites.AssertEqual(String.Join(",", networks), String.Join(",", actual.ClientNetworks), what + " ClientNetworks");
            SdkSuites.AssertEqual(expected["ReadOnly"]!.GetValue<bool>(), actual.ReadOnly, what + " ReadOnly");
            SdkSuites.AssertEqual(Enum.Parse<NfsSquashEnum>(expected["Squash"]!.GetValue<string>()), actual.Squash, what + " Squash");
            SdkSuites.AssertEqual(expected["AnonymousUid"]!.GetValue<long>(), actual.AnonymousUid, what + " AnonymousUid");
            SdkSuites.AssertEqual(expected["AnonymousGid"]!.GetValue<long>(), actual.AnonymousGid, what + " AnonymousGid");
            SdkSuites.AssertEqual(expected["RequireTls"]!.GetValue<bool>(), actual.RequireTls, what + " RequireTls");
            SdkSuites.AssertEqual(expected["LastClientAddress"]?.GetValue<string>(), actual.LastClientAddress, what + " LastClientAddress");
            string? lastClient = expected["LastClientUtc"]?.GetValue<string>();
            SdkSuites.AssertEqual(lastClient == null ? (DateTime?)null : DateTime.Parse(lastClient).ToUniversalTime(), actual.LastClientUtc?.ToUniversalTime(), what + " LastClientUtc");
            SdkSuites.AssertEqual(DateTime.Parse(expected["CreatedUtc"]!.GetValue<string>()).ToUniversalTime(), actual.CreatedUtc.ToUniversalTime(), what + " CreatedUtc");
            SdkSuites.AssertEqual(DateTime.Parse(expected["LastUpdateUtc"]!.GetValue<string>()).ToUniversalTime(), actual.LastUpdateUtc.ToUniversalTime(), what + " LastUpdateUtc");
            JsonArray? warnings = expected["Warnings"]?.AsArray();
            if (warnings == null)
            {
                SdkSuites.Assert(actual.Warnings == null, what + " no Warnings");
            }
            else
            {
                SdkSuites.Assert(actual.Warnings != null, what + " Warnings");
                SdkSuites.AssertEqual(warnings.Count, actual.Warnings!.Count, what + " Warnings count");
                for (int i = 0; i < warnings.Count; i++) SdkSuites.AssertEqual(warnings[i]!.GetValue<string>(), actual.Warnings[i], what + " warning " + i);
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

        private static T Expect<T>(Action action, string what) where T : Exception
        {
            try
            {
                action();
            }
            catch (T ex)
            {
                return ex;
            }
            throw new Exception("expected " + typeof(T).Name + ": " + what);
        }

        #endregion

        #region Private-Methods-Unit

        private static async Task CreateAsync()
        {
            JsonObject call = _Fixture["Create"]!.AsObject();
            RecordingHandler handler = new RecordingHandler(_ => 201, _ => call["Response"]!.ToJsonString());
            using (PepperXRestClient client = FakeRest(handler))
            {
                NfsExport export = await client.CreateNfsExportAsync(FixtureCreateRequest(), CancellationToken.None).ConfigureAwait(false);
                SdkSuites.AssertEqual(RequestLine(call), handler.Lines[0], "request line");
                CheckBody(call["Request"]!, handler.Bodies[0], "body");
                CheckExport(call["Response"]!.AsObject(), export, "created");
                SdkSuites.Assert(export.Warnings![0].Contains("Nfs.Enabled", StringComparison.Ordinal), "the NFS-off warning");
            }
        }

        private static async Task CreateDefaultsAsync()
        {
            NfsExportRequest request = new NfsExportRequest();
            SdkSuites.AssertEqual(String.Empty, request.Path, "Path default");
            SdkSuites.AssertEqual(NfsSquashEnum.Root, request.Squash, "Squash default");
            SdkSuites.AssertEqual(65534L, request.AnonymousUid, "AnonymousUid default");
            SdkSuites.AssertEqual(65534L, request.AnonymousGid, "AnonymousGid default");
            SdkSuites.Assert(!request.ReadOnly && !request.RequireTls, "ReadOnly and RequireTls default false");
            request.Path = null!;
            request.ClientNetworks = null!;
            SdkSuites.Assert(request.Path == String.Empty && request.ClientNetworks.Count == 0, "null Path and networks become empty");

            request.AnonymousUid = 0;
            request.AnonymousGid = NfsExportRequest.MaxId;
            Expect<ArgumentOutOfRangeException>(() => request.AnonymousUid = -1, "a negative uid");
            Expect<ArgumentOutOfRangeException>(() => request.AnonymousGid = NfsExportRequest.MaxId + 1, "a gid over 4294967294");
            SdkSuites.AssertEqual(0L, request.AnonymousUid, "the uid is unchanged by a refused value");

            RecordingHandler handler = new RecordingHandler(_ => 201, _ => _Fixture["Create"]!["Response"]!.ToJsonString());
            using (PepperXRestClient client = FakeRest(handler))
            {
                await ExpectAsync<ArgumentNullException>(() => client.CreateNfsExportAsync(null!, CancellationToken.None), "null request").ConfigureAwait(false);
                SdkSuites.AssertEqual(0, handler.Lines.Count, "nothing sent");
            }
        }

        private static async Task EnumerateAsync()
        {
            JsonObject call = _Fixture["Enumerate"]!.AsObject();
            RecordingHandler handler = new RecordingHandler(_ => 200, _ => _Fixture["Page"]!.ToJsonString());
            using (PepperXRestClient client = FakeRest(handler))
            {
                NfsExportQuery query = new NfsExportQuery { MaxResults = 25, ContainerName = "shop", Prefix = "shop" };
                EnumerationResult<NfsExport> page = await client.EnumerateNfsExportsAsync(query, CancellationToken.None).ConfigureAwait(false);
                SdkSuites.AssertEqual(RequestLine(call), handler.Lines[0], "request line");
                CheckBody(call["Request"]!, handler.Bodies[0], "body");
                SdkSuites.AssertEqual(2L, page.TotalRecords, "total");
                SdkSuites.Assert(page.EndOfResults, "end of results");
                JsonArray records = _Fixture["Page"]!["Objects"]!.AsArray();
                SdkSuites.AssertEqual(records.Count, page.Objects.Count, "records");
                for (int i = 0; i < records.Count; i++) CheckExport(records[i]!.AsObject(), page.Objects[i], "record " + i);

                await client.EnumerateNfsExportsAsync(null, CancellationToken.None).ConfigureAwait(false);
                CheckBody(new JsonObject { ["MaxResults"] = 100, ["Skip"] = 0 }, handler.Bodies[1], "default body");
            }
        }

        private static async Task AllPagesAsync()
        {
            RecordingHandler handler = new RecordingHandler(_ => 200, index => new JsonObject
            {
                ["Success"] = true,
                ["MaxResults"] = 1,
                ["EndOfResults"] = index == 2,
                ["ContinuationToken"] = index < 2 ? "t" + index : null,
                ["Objects"] = new JsonArray { new JsonObject { ["Id"] = "nfx_" + index, ["Name"] = "e" + index, ["Squash"] = "All" } }
            }.ToJsonString());
            using (PepperXRestClient client = FakeRest(handler))
            {
                NfsExportQuery query = new NfsExportQuery { MaxResults = 1, ContainerName = "shop" };
                List<string> ids = new List<string>();
                await foreach (NfsExport export in client.AllNfsExportsAsync(query, CancellationToken.None).ConfigureAwait(false)) ids.Add(export.Id);
                SdkSuites.AssertEqual("nfx_0,nfx_1,nfx_2", String.Join(",", ids), "exports");
                List<string> pages = handler.Bodies.ConvertAll(body => body!["ContainerName"] + ":" + body["ContinuationToken"]);
                SdkSuites.AssertEqual("shop:,shop:t0,shop:t1", String.Join(",", pages), "pages asked for");
                SdkSuites.Assert(query.ContinuationToken == null && query.Skip == 0, "the query is unchanged");
            }
        }

        private static async Task ReadAsync()
        {
            JsonObject call = _Fixture["Read"]!.AsObject();
            JsonObject expected = _Fixture["Page"]!["Objects"]![1]!.AsObject();
            RecordingHandler handler = new RecordingHandler(_ => 200, _ => expected.ToJsonString());
            using (PepperXRestClient client = FakeRest(handler))
            {
                NfsExport? export = await client.ReadNfsExportAsync(expected["Id"]!.GetValue<string>(), CancellationToken.None).ConfigureAwait(false);
                SdkSuites.AssertEqual(RequestLine(call), handler.Lines[0], "request line");
                SdkSuites.Assert(handler.Bodies[0] == null, "no body");
                SdkSuites.Assert(export != null, "found");
                CheckExport(expected, export!, "read");
                await client.ReadNfsExportAsync("a b/c", CancellationToken.None).ConfigureAwait(false);
                SdkSuites.AssertEqual("GET /v1.0/admin/nfs/exports/a%20b%2Fc", handler.Lines[1], "an escaped ID");
            }

            string missing = _Fixture["Errors"]![1]!["Body"]!.ToJsonString();
            using (PepperXRestClient client = FakeRest(new RecordingHandler(_ => 404, _ => missing)))
            {
                SdkSuites.Assert(await client.ReadNfsExportAsync("nfx_gone", CancellationToken.None).ConfigureAwait(false) == null, "null on 404");
            }
        }

        private static async Task UpdateAsync()
        {
            JsonObject call = _Fixture["Update"]!.AsObject();
            JsonObject created = _Fixture["Create"]!["Response"]!.AsObject();
            RecordingHandler handler = new RecordingHandler(_ => 200, _ => call["Response"]!.ToJsonString());
            using (PepperXRestClient client = FakeRest(handler))
            {
                NfsExport current = (await ReadOnceAsync(created).ConfigureAwait(false))!;
                NfsExportRequest request = NfsExportRequest.FromExport(current);
                RecordingHandler copy = new RecordingHandler(_ => 201, _ => created.ToJsonString());
                using (PepperXRestClient copier = FakeRest(copy))
                {
                    await copier.CreateNfsExportAsync(request, CancellationToken.None).ConfigureAwait(false);
                }
                CheckBody(_Fixture["Create"]!["Request"]!, copy.Bodies[0], "FromExport copies every writable field");
                request.ClientNetworks = new List<string> { "0.0.0.0/0" };
                request.Squash = NfsSquashEnum.None;
                request.AnonymousUid = 0;
                request.AnonymousGid = NfsExportRequest.MaxId;
                SdkSuites.AssertEqual(2, current.ClientNetworks.Count, "FromExport copies the network list");

                NfsExport updated = await client.UpdateNfsExportAsync(call["Id"]!.GetValue<string>(), request, CancellationToken.None).ConfigureAwait(false);
                SdkSuites.AssertEqual(RequestLine(call), handler.Lines[0], "request line");
                CheckBody(call["Request"]!, handler.Bodies[0], "body");
                CheckExport(call["Response"]!.AsObject(), updated, "updated");
                await ExpectAsync<ArgumentNullException>(() => client.UpdateNfsExportAsync("nfx_x", null!, CancellationToken.None), "null request").ConfigureAwait(false);
                await ExpectAsync<ArgumentException>(() => client.UpdateNfsExportAsync(String.Empty, request, CancellationToken.None), "empty ID").ConfigureAwait(false);
            }
            Expect<ArgumentNullException>(() => NfsExportRequest.FromExport(null!), "FromExport(null)");
        }

        private static async Task DeleteAsync()
        {
            JsonObject call = _Fixture["Delete"]!.AsObject();
            RecordingHandler handler = new RecordingHandler(index => index == 0 ? 204 : 404, index => index == 0 ? String.Empty : _Fixture["Errors"]![1]!["Body"]!.ToJsonString());
            using (PepperXRestClient client = FakeRest(handler))
            {
                SdkSuites.Assert(await client.DeleteNfsExportAsync("nfx_mz9k2a1b_T4qLw8ZpX2c", CancellationToken.None).ConfigureAwait(false), "deleted");
                SdkSuites.AssertEqual(RequestLine(call), handler.Lines[0], "request line");
                SdkSuites.Assert(!await client.DeleteNfsExportAsync("nfx_mz9k2a1b_T4qLw8ZpX2c", CancellationToken.None).ConfigureAwait(false), "false on 404");
                await ExpectAsync<ArgumentException>(() => client.DeleteNfsExportAsync(String.Empty, CancellationToken.None), "empty ID").ConfigureAwait(false);
                SdkSuites.AssertEqual(2, handler.Lines.Count, "the empty ID sent nothing");
            }

            string conflict = _Fixture["Errors"]![2]!["Body"]!.ToJsonString();
            using (PepperXRestClient client = FakeRest(new RecordingHandler(_ => 409, _ => conflict)))
            {
                PepperXException thrown = await ExpectAsync<PepperXException>(() => client.DeleteNfsExportAsync("nfx_x", CancellationToken.None), "a refusal other than 404").ConfigureAwait(false);
                SdkSuites.AssertEqual(409, thrown.StatusCode, "status");
            }
        }

        private static async Task ErrorsAsync()
        {
            Dictionary<string, Type> types = new Dictionary<string, Type>(StringComparer.Ordinal)
            {
                { "BadRequest", typeof(PepperXException) },
                { "NotFound", typeof(PepperXException) },
                { "Conflict", typeof(PepperXException) },
                { "NotADirectory", typeof(NotADirectoryException) }
            };

            foreach (JsonNode? node in _Fixture["Errors"]!.AsArray())
            {
                string code = node!["Exception"]!.GetValue<string>();
                JsonObject body = node["Body"]!.AsObject();
                int status = body["StatusCode"]!.GetValue<int>();
                using (PepperXRestClient client = FakeRest(new RecordingHandler(_ => status, _ => body.ToJsonString())))
                {
                    PepperXException thrown = await ExpectAsync<PepperXException>(() => client.CreateNfsExportAsync(FixtureCreateRequest(), CancellationToken.None), code).ConfigureAwait(false);
                    SdkSuites.AssertEqual(types[code], thrown.GetType(), code + " type");
                    SdkSuites.AssertEqual(Enum.Parse<ApiErrorEnum>(code), thrown.ErrorType, code + " ErrorType");
                    SdkSuites.AssertEqual(status, thrown.StatusCode, code + " status");
                    SdkSuites.AssertEqual(body["Message"]!.GetValue<string>(), thrown.Message, code + " message");
                    if (code == "BadRequest")
                    {
                        JsonNode? context = JsonNode.Parse(thrown.Body!)!["Context"];
                        SdkSuites.AssertEqual("ClientNetworks", context?["Field"]?.GetValue<string>(), "Context.Field");
                    }
                }
            }
        }

        private static async Task<NfsExport?> ReadOnceAsync(JsonObject answer)
        {
            using (PepperXRestClient client = FakeRest(new RecordingHandler(_ => 200, _ => answer.ToJsonString())))
            {
                return await client.ReadNfsExportAsync("nfx_x", CancellationToken.None).ConfigureAwait(false);
            }
        }

        #endregion

        #region Private-Methods-Live

        private static async Task LiveLifecycleAsync(CancellationToken token)
        {
            using (PepperXRestClient client = SdkSuites.Rest(TimeSpan.FromSeconds(60)))
            {
                string container = SdkSuites.NewContainerName();
                string name = "sdk-" + Guid.NewGuid().ToString("N").Substring(0, 12);
                await client.CreateContainerAsync(container, null, token).ConfigureAwait(false);
                string? id = null;
                try
                {
                    NfsExportRequest request = new NfsExportRequest
                    {
                        Name = name,
                        ContainerName = container,
                        ClientNetworks = new List<string> { "10.0.4.0/24" }
                    };
                    NfsExport created = await client.CreateNfsExportAsync(request, token).ConfigureAwait(false);
                    id = created.Id;
                    SdkSuites.Assert(created.Id.StartsWith("nfx_", StringComparison.Ordinal), "an nfx_ identifier");
                    SdkSuites.AssertEqual(name, created.Name, "name");
                    SdkSuites.AssertEqual(container, created.ContainerName, "container");
                    SdkSuites.AssertEqual(String.Empty, created.Path, "the container root");
                    SdkSuites.AssertEqual(0L, created.ObjectId, "root object ID");
                    SdkSuites.AssertEqual(NfsSquashEnum.Root, created.Squash, "squash default");
                    SdkSuites.AssertEqual(65534L, created.AnonymousUid, "anonymous uid default");

                    NfsExport read = (await client.ReadNfsExportAsync(created.Id, token).ConfigureAwait(false))!;
                    SdkSuites.Assert(read != null, "read back");
                    SdkSuites.AssertEqual("10.0.4.0/24", String.Join(",", read!.ClientNetworks), "networks");

                    EnumerationResult<NfsExport> page = await client.EnumerateNfsExportsAsync(new NfsExportQuery { ContainerName = container }, token).ConfigureAwait(false);
                    SdkSuites.AssertEqual(1, page.Objects.Count, "one export in the new container");
                    SdkSuites.AssertEqual(created.Id, page.Objects[0].Id, "listed by container");
                    List<string> byPrefix = new List<string>();
                    await foreach (NfsExport export in client.AllNfsExportsAsync(new NfsExportQuery { Prefix = name, MaxResults = 1 }, token).ConfigureAwait(false)) byPrefix.Add(export.Id);
                    SdkSuites.AssertEqual(created.Id, String.Join(",", byPrefix), "listed by prefix");

                    NfsExportRequest change = NfsExportRequest.FromExport(read);
                    change.ReadOnly = true;
                    change.Squash = NfsSquashEnum.All;
                    change.ClientNetworks = new List<string> { "10.0.4.0/24", "fd00:4::/64" };
                    NfsExport updated = await client.UpdateNfsExportAsync(created.Id, change, token).ConfigureAwait(false);
                    SdkSuites.Assert(updated.ReadOnly, "read-only after the update");
                    SdkSuites.AssertEqual(NfsSquashEnum.All, updated.Squash, "squash after the update");
                    SdkSuites.AssertEqual(2, updated.ClientNetworks.Count, "networks after the update");

                    NfsExportRequest invalid = NfsExportRequest.FromExport(updated);
                    invalid.Name = name + "-bad";
                    invalid.ClientNetworks = new List<string> { "10.0.4.0/33" };
                    PepperXException refused = await ExpectAsync<PepperXException>(() => client.CreateNfsExportAsync(invalid, token), "an invalid CIDR").ConfigureAwait(false);
                    SdkSuites.AssertEqual(400, refused.StatusCode, "invalid CIDR status");
                    SdkSuites.AssertEqual(ApiErrorEnum.BadRequest, refused.ErrorType, "invalid CIDR code");

                    SdkSuites.Assert(await client.DeleteNfsExportAsync(created.Id, token).ConfigureAwait(false), "deleted");
                    id = null;
                    SdkSuites.Assert(!await client.DeleteNfsExportAsync(created.Id, token).ConfigureAwait(false), "deleting again is false");
                    SdkSuites.Assert(await client.ReadNfsExportAsync(created.Id, token).ConfigureAwait(false) == null, "gone");
                }
                finally
                {
                    if (id != null) await client.DeleteNfsExportAsync(id, CancellationToken.None).ConfigureAwait(false);
                    await client.DeleteContainerAsync(container, true, CancellationToken.None).ConfigureAwait(false);
                }
            }
        }

        #endregion
    }
}
