namespace PepperX.Sdk.Test.Automated
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using System.Web;
    using PepperX.Sdk;
    using PepperX.Sdk.Models;
    using Touchstone.Core;
    using FileAttributes = PepperX.Sdk.Models.FileAttributes;

    /// <summary>
    /// The node filesystem API: unit tests that run <c>sdk/fixtures/files/filesystem.json</c> through a fake HTTP handler
    /// and an in-process WebSocket server, and a live test of the REST methods against a node.
    /// </summary>
    public static class FileSuites
    {
        #region Private-Members

        private const string U = "SdkFilesUnit";
        private const string L = "SdkFiles";
        private const string Fs = "/v1.0/containers/shop/fs";

        private static readonly JsonObject _Fixture = LoadFixture();

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the unit suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor UnitSuite()
        {
            return new TestSuiteDescriptor(U, "SDK: node filesystem (unit)", new List<TestCaseDescriptor>
            {
                Unit("Resolve", "ResolvePath sends path and followSymlinks, maps the resolution, is null on 404, and throws NotADirectory", ResolveAsync),
                Unit("ReadObject", "ReadFileObject maps every field, names the root 'root', and is null on 404 StaleObject", ReadObjectAsync),
                Unit("UpdateAttributes", "UpdateFileAttributes sends PATCH with the body and If-Match; 412 and StaleObject throw", UpdateAttributesAsync),
                Unit("Enumerate", "EnumerateEntries posts the query and maps the page and entry attributes", EnumerateAsync),
                Unit("AllEntries", "AllEntries follows ContinuationToken and keeps the query", AllEntriesAsync),
                Unit("CreateEntry", "CreateEntry posts the request, reads 201 and 200, and throws AlreadyExists and InvalidKey", CreateEntryAsync),
                Unit("CreateDirectories", "CreateDirectories creates with Path and CreateParents, not exclusive, and reads the folder", CreateDirectoriesAsync),
                Unit("RemoveEntry", "RemoveEntry sends name and expectKind, is true on 204, false on 404, and throws IsADirectory and NotEmpty", RemoveEntryAsync),
                Unit("Rename", "Rename and RenamePath post the body, map the result, and throw RenameCycle and ShareModeConflict", RenameAsync),
                Unit("Delete", "DeleteFiles, ReadFileDelete, CancelFileDelete, and WaitForFileDelete send their requests and map the status", DeleteAsync),
                Unit("Zip", "OpenZip posts the entries and returns the body as a stream; a missing entry throws", ZipAsync),
                Unit("Link", "Link posts the body, reads 201, and throws TooManyLinks", LinkAsync),
                Unit("ReadFile", "ReadFile sends offset and count and reads the bytes, eof, ETag, and change counter; null on 404", ReadFileAsync),
                Unit("OpenFile", "OpenFile returns a seekable read-only stream that reads by range", OpenFileAsync),
                Unit("WriteFile", "WriteFile puts raw bytes with offset, stable, and If-Match; maps the result", WriteFileAsync),
                Unit("WriteErrors", "WriteFile throws WriteBufferFull with RetryAfter and LockConflict with Holder", WriteErrorsAsync),
                Unit("Commit", "CommitFile posts with no body and maps the result", CommitAsync),
                Unit("WriteByPath", "WriteFileByPath creates, writes at 0, and truncates when the file was longer", WriteByPathAsync),
                Unit("ReadByPath", "ReadFileByPath resolves following links, reads, and is null when the path is missing", ReadByPathAsync),
                Unit("ErrorCodes", "Every fixture error is classified as itself and throws its own exception", ErrorCodesAsync),
                Unit("ErrorContext", "StaleObject carries ObjectId and LockConflict carries Holder, tolerating a missing Context", ErrorContextAsync),
                Unit("Websocket", "The fourteen WebSocket operations send their bodies and read their results", WebsocketAsync),
                Unit("WebsocketMissing", "WebSocket reads are null and removes false on 404; errors throw typed exceptions", WebsocketMissingAsync),
                Unit("SnapshotFiles", "Snapshots of a folder, and entries, pages, and bytes of a snapshot by path or NodeId; null on 404", SnapshotFilesAsync)
            });
        }

        /// <summary>
        /// Build the live suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor LiveSuite()
        {
            return new TestSuiteDescriptor(L, "SDK: node filesystem", new List<TestCaseDescriptor>
            {
                SdkSuites.Case(L, "Tree", "Create a tree, write and read by range, rename a folder, list with paging, remove", LiveTreeAsync),
                SdkSuites.Case(L, "Websocket", "The same tree over WebSockets: root as 'root', bytes as base64, paging, rename, remove", LiveWebsocketAsync)
            });
        }

        #endregion

        #region Private-Methods-Helpers

        private static TestCaseDescriptor Unit(string caseId, string displayName, Func<Task> body)
        {
            return new TestCaseDescriptor(U, caseId, displayName, _ => body());
        }

        private static JsonObject LoadFixture()
        {
            return JsonNode.Parse(FixtureExchangeHandler.FixtureText("files", "filesystem.json"))!.AsObject();
        }

        private static string Sample(string name)
        {
            return _Fixture[name]!.ToJsonString();
        }

        private static string Error(string code)
        {
            return _Fixture["errors"]![code]!.ToJsonString();
        }

        private static int ErrorStatus(string code)
        {
            return _Fixture["errors"]![code]!["StatusCode"]!.GetValue<int>();
        }

        private static PepperXRestClient FakeRest(HttpMessageHandler handler)
        {
            return new PepperXRestClient("http://127.0.0.1:1", new HttpClient(handler));
        }

        private static HttpResponseMessage Json(int status, string body)
        {
            return new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }

        private static HttpResponseMessage Empty(int status)
        {
            return new HttpResponseMessage((HttpStatusCode)status) { Content = new ByteArrayContent(Array.Empty<byte>()) };
        }

        private static HttpResponseMessage Bytes(byte[] data, bool eof, string etag, long changeCounter, long objectId)
        {
            HttpResponseMessage response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            response.Headers.TryAddWithoutValidation("x-pepperx-eof", eof ? "true" : "false");
            response.Headers.TryAddWithoutValidation("ETag", etag);
            response.Headers.TryAddWithoutValidation("x-pepperx-change-counter", changeCounter.ToString());
            response.Headers.TryAddWithoutValidation("x-pepperx-object-id", objectId.ToString());
            return response;
        }

        private static ByteExchangeHandler Always(int status, string body)
        {
            return new ByteExchangeHandler((_, _) => Json(status, body));
        }

        private static JsonNode? BodyJson(ByteExchangeHandler handler, int index)
        {
            byte[]? body = handler.Bodies[index];
            return body == null ? null : JsonNode.Parse(Encoding.UTF8.GetString(body));
        }

        private static void CheckFields(JsonObject expected, JsonNode? actual, string what)
        {
            SdkSuites.Assert(actual != null, what + " was sent");
            foreach (KeyValuePair<string, JsonNode?> field in expected)
            {
                SdkSuites.Assert(JsonNode.DeepEquals(field.Value, actual![field.Key]), what + " " + field.Key + ": expected " + field.Value?.ToJsonString() + ", got " + actual[field.Key]?.ToJsonString());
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

        private static void CheckFileObject(FileObject actual, string what)
        {
            SdkSuites.AssertEqual(4182L, actual.ObjectId, what + " ObjectId");
            SdkSuites.AssertEqual("shop", actual.ContainerName, what + " ContainerName");
            SdkSuites.AssertEqual(FileKindEnum.File, actual.Kind, what + " Kind");
            SdkSuites.AssertEqual(18634L, actual.SizeBytes, what + " SizeBytes");
            SdkSuites.AssertEqual("text/csv", actual.ContentType, what + " ContentType");
            SdkSuites.AssertEqual("\"c-43\"", actual.ETag, what + " ETag");
            SdkSuites.AssertEqual("null", actual.VersionId, what + " VersionId");
            SdkSuites.Assert(actual.SymlinkTarget == null && actual.ValueType == null, what + " no link target or value type");
            FileAttributes attributes = actual.FileAttributes!;
            SdkSuites.AssertEqual("0644", attributes.Mode, what + " Mode");
            SdkSuites.AssertEqual((long?)1000, attributes.Uid, what + " Uid");
            SdkSuites.AssertEqual((long?)1000, attributes.Gid, what + " Gid");
            SdkSuites.AssertEqual((int?)1, attributes.LinkCount, what + " LinkCount");
            SdkSuites.AssertEqual((long?)43, attributes.ChangeCounter, what + " ChangeCounter");
            SdkSuites.AssertEqual(new DateTime(2026, 12, 23, 10, 14, 2, DateTimeKind.Utc).AddTicks(1183327), attributes.ModifiedUtc!.Value.ToUniversalTime(), what + " ModifiedUtc");
        }

        #endregion

        #region Private-Methods-Unit

        private static async Task ResolveAsync()
        {
            ByteExchangeHandler handler = Always(200, Sample("resolution"));
            using (PepperXRestClient client = FakeRest(handler))
            {
                FileResolution resolution = (await client.ResolvePathAsync("shop", "reports/2026/q1.csv").ConfigureAwait(false))!;
                SdkSuites.AssertEqual("GET " + Fs + "/resolve?path=reports%2F2026%2Fq1.csv", handler.Lines[0], "request line");
                SdkSuites.Assert(handler.Bodies[0] == null, "no body");
                SdkSuites.AssertEqual("reports/2026/q1.csv", resolution.Path, "Path");
                SdkSuites.AssertEqual(77L, resolution.ParentId, "ParentId");
                SdkSuites.AssertEqual("q1.csv", resolution.Name, "Name");
                SdkSuites.AssertEqual(4182L, resolution.Object.ObjectId, "Object.ObjectId");
                SdkSuites.AssertEqual("0644", resolution.Object.FileAttributes!.Mode, "Object mode");

                await client.ResolvePathAsync("shop", "a b/c", true).ConfigureAwait(false);
                SdkSuites.AssertEqual("GET " + Fs + "/resolve?path=a%20b%2Fc&followSymlinks=true", handler.Lines[1], "followSymlinks and escaping");

                await client.ResolvePathAsync("shop", String.Empty).ConfigureAwait(false);
                SdkSuites.AssertEqual("GET " + Fs + "/resolve?path=", handler.Lines[2], "the root");
            }

            string missing = "{\"Error\":\"NotFound\",\"Message\":\"'reports/2026' was not found in container 'shop'.\",\"StatusCode\":404,\"Context\":{\"ResolvedPath\":\"reports\",\"MissingName\":\"2026\"}}";
            using (PepperXRestClient client = FakeRest(Always(404, missing)))
            {
                SdkSuites.Assert(await client.ResolvePathAsync("shop", "reports/2026/q1.csv").ConfigureAwait(false) == null, "null on 404");
            }

            using (PepperXRestClient client = FakeRest(Always(409, Error("NotADirectory"))))
            {
                await ExpectAsync<NotADirectoryException>(() => client.ResolvePathAsync("shop", "reports/2026/q1.csv/x"), "a file in the middle").ConfigureAwait(false);
            }
        }

        private static async Task ReadObjectAsync()
        {
            ByteExchangeHandler handler = Always(200, Sample("fileObject"));
            using (PepperXRestClient client = FakeRest(handler))
            {
                FileObject file = (await client.ReadFileObjectAsync("shop", 4182).ConfigureAwait(false))!;
                SdkSuites.AssertEqual("GET " + Fs + "/objects/4182", handler.Lines[0], "request line");
                CheckFileObject(file, "object");
                FileAttributes attributes = file.FileAttributes!;
                SdkSuites.AssertEqual("Archive", String.Join(",", attributes.DosAttributes!), "DosAttributes");
                SdkSuites.AssertEqual(new DateTime(2026, 12, 22, 8, 0, 11, DateTimeKind.Utc), attributes.BirthUtc!.Value.ToUniversalTime(), "BirthUtc");

                await client.ReadFileObjectAsync("shop", PepperXRestClient.RootFolderId).ConfigureAwait(false);
                SdkSuites.AssertEqual("GET " + Fs + "/objects/root", handler.Lines[1], "the root folder");
            }

            using (PepperXRestClient client = FakeRest(Always(404, Error("StaleObject"))))
            {
                SdkSuites.Assert(await client.ReadFileObjectAsync("shop", 4182).ConfigureAwait(false) == null, "null on StaleObject");
                await ExpectAsync<ArgumentOutOfRangeException>(() => client.ReadFileObjectAsync("shop", -1), "a negative ID").ConfigureAwait(false);
            }
        }

        private static async Task UpdateAttributesAsync()
        {
            ByteExchangeHandler handler = Always(200, Sample("fileObject"));
            using (PepperXRestClient client = FakeRest(handler))
            {
                FileAttributesUpdate update = new FileAttributesUpdate { Mode = "0600", SizeBytes = 0, DosAttributes = new List<string> { "Hidden" } };
                FileObject file = await client.UpdateFileAttributesAsync("shop", 4182, update, "\"c-43\"").ConfigureAwait(false);
                SdkSuites.AssertEqual("PATCH " + Fs + "/objects/4182", handler.Lines[0], "request line");
                SdkSuites.AssertEqual("\"c-43\"", handler.Headers[0]["If-Match"], "If-Match");
                JsonObject sent = BodyJson(handler, 0)!.AsObject();
                CheckFields(new JsonObject { ["Mode"] = "0600", ["SizeBytes"] = 0, ["DosAttributes"] = new JsonArray { "Hidden" }, ["ModifiedToServerTime"] = false }, sent, "body");
                SdkSuites.Assert(!sent.ContainsKey("Uid") && !sent.ContainsKey("AccessedUtc"), "null properties are not sent");
                CheckFileObject(file, "result");

                await client.UpdateFileAttributesAsync("shop", 4182, new FileAttributesUpdate { ModifiedToServerTime = true }).ConfigureAwait(false);
                SdkSuites.Assert(!handler.Headers[1].ContainsKey("If-Match"), "no If-Match without an ETag");
                SdkSuites.AssertEqual(true, BodyJson(handler, 1)!["ModifiedToServerTime"]!.GetValue<bool>(), "ModifiedToServerTime");
            }

            string failed = "{\"Error\":\"PreconditionFailed\",\"Message\":\"The ETag no longer matches.\",\"StatusCode\":412}";
            using (PepperXRestClient client = FakeRest(Always(412, failed)))
            {
                await ExpectAsync<PreconditionFailedException>(() => client.UpdateFileAttributesAsync("shop", 4182, new FileAttributesUpdate { Mode = "0600" }, "\"c-1\""), "412").ConfigureAwait(false);
            }

            using (PepperXRestClient client = FakeRest(Always(404, Error("StaleObject"))))
            {
                StaleObjectException stale = await ExpectAsync<StaleObjectException>(() => client.UpdateFileAttributesAsync("shop", 4182, new FileAttributesUpdate()), "stale").ConfigureAwait(false);
                SdkSuites.AssertEqual((long?)4182, stale.ObjectId, "stale ObjectId");
            }
        }

        private static async Task EnumerateAsync()
        {
            ByteExchangeHandler handler = Always(200, Sample("fileEntryPage"));
            using (PepperXRestClient client = FakeRest(handler))
            {
                EnumerationResult<FileEntry> page = await client.EnumerateEntriesAsync("shop", 77, new FileEntryQuery { MaxResults = 2, IncludeAttributes = true, Prefix = "q" }).ConfigureAwait(false);
                SdkSuites.AssertEqual("POST " + Fs + "/objects/77/entries/enumerate", handler.Lines[0], "request line");
                CheckFields(new JsonObject { ["MaxResults"] = 2, ["IncludeAttributes"] = true, ["Prefix"] = "q", ["Ordering"] = "KeyAscending" }, BodyJson(handler, 0), "body");
                SdkSuites.AssertEqual("bjpxMS1zdW1tYXJ5LnBkZg", page.ContinuationToken, "ContinuationToken");
                SdkSuites.Assert(!page.EndOfResults, "more pages");
                SdkSuites.AssertEqual(2, page.MaxResults, "MaxResults");
                SdkSuites.AssertEqual(1L, page.RecordsRemaining, "RecordsRemaining");
                SdkSuites.AssertEqual(2, page.Objects.Count, "entries");

                FileEntry folder = page.Objects[0];
                SdkSuites.AssertEqual("drafts", folder.Name, "folder name");
                SdkSuites.AssertEqual("reports/2026/drafts", folder.Path, "folder path");
                SdkSuites.AssertEqual(90L, folder.ObjectId, "folder ID");
                SdkSuites.AssertEqual(FileKindEnum.Directory, folder.Kind, "folder kind");
                SdkSuites.AssertEqual("0755", folder.Attributes!.Mode, "folder mode");
                SdkSuites.AssertEqual((int?)2, folder.Attributes.LinkCount, "folder links");

                FileEntry file = page.Objects[1];
                SdkSuites.AssertEqual(FileKindEnum.File, file.Kind, "file kind");
                SdkSuites.AssertEqual((long?)2516582, file.Attributes!.SizeBytes, "file size");
                SdkSuites.Assert(file.NameBase64 == null && file.Attributes.SymlinkTarget == null && file.Attributes.ValueType == null, "nulls stay null");

                await client.EnumerateEntriesAsync("shop", PepperXRestClient.RootFolderId).ConfigureAwait(false);
                SdkSuites.AssertEqual("POST " + Fs + "/objects/root/entries/enumerate", handler.Lines[1], "the root, no query");
                SdkSuites.AssertEqual(false, BodyJson(handler, 1)!["IncludeAttributes"]!.GetValue<bool>(), "default query");
            }

            using (PepperXRestClient client = FakeRest(Always(409, Error("NotADirectory"))))
            {
                await ExpectAsync<NotADirectoryException>(() => client.EnumerateEntriesAsync("shop", 4182), "listing a file").ConfigureAwait(false);
            }
        }

        private static async Task AllEntriesAsync()
        {
            ByteExchangeHandler handler = new ByteExchangeHandler((index, _) => Json(200, index == 0 ? Sample("fileEntryPage") : Sample("fileEntryLastPage")));
            using (PepperXRestClient client = FakeRest(handler))
            {
                FileEntryQuery query = new FileEntryQuery { MaxResults = 2, IncludeAttributes = true };
                List<string> names = new List<string>();
                await foreach (FileEntry entry in client.AllEntriesAsync("shop", 77, query).ConfigureAwait(false)) names.Add(entry.Name);
                SdkSuites.AssertEqual("drafts,q1-summary.pdf,q1.csv", String.Join(",", names), "every entry");
                SdkSuites.AssertEqual(2, handler.Lines.Count, "two pages");
                SdkSuites.Assert(BodyJson(handler, 0)!["ContinuationToken"] == null, "no token on the first page");
                SdkSuites.AssertEqual("bjpxMS1zdW1tYXJ5LnBkZg", BodyJson(handler, 1)!["ContinuationToken"]!.GetValue<string>(), "the token on the second page");
                SdkSuites.AssertEqual(true, BodyJson(handler, 1)!["IncludeAttributes"]!.GetValue<bool>(), "the query is kept");
                SdkSuites.Assert(query.ContinuationToken == null, "the query is unchanged");
            }
        }

        private static async Task CreateEntryAsync()
        {
            string created = _Fixture["fileEntryLastPage"]!["Objects"]![0]!.ToJsonString();
            ByteExchangeHandler handler = new ByteExchangeHandler((index, _) => Json(index == 0 ? 201 : 200, created));
            using (PepperXRestClient client = FakeRest(handler))
            {
                FileEntry entry = await client.CreateEntryAsync("shop", PepperXRestClient.RootFolderId, new FileEntryCreateRequest
                {
                    Path = "reports/2026/drafts",
                    Kind = FileKindEnum.Directory,
                    CreateParents = true,
                    Mode = "0750"
                }).ConfigureAwait(false);
                SdkSuites.AssertEqual("POST " + Fs + "/objects/root/entries", handler.Lines[0], "request line");
                JsonObject sent = BodyJson(handler, 0)!.AsObject();
                CheckFields(new JsonObject { ["Path"] = "reports/2026/drafts", ["Kind"] = "Directory", ["CreateParents"] = true, ["Mode"] = "0750", ["Exclusive"] = true }, sent, "body");
                SdkSuites.Assert(!sent.ContainsKey("Name") && !sent.ContainsKey("SymlinkTarget"), "null properties are not sent");
                SdkSuites.AssertEqual(4182L, entry.ObjectId, "ObjectId");
                SdkSuites.AssertEqual("q1.csv", entry.Name, "Name");

                FileEntry existing = await client.CreateEntryAsync("shop", 77, new FileEntryCreateRequest { Name = "link", Kind = FileKindEnum.Symlink, SymlinkTarget = "../q1.csv", Exclusive = false }).ConfigureAwait(false);
                SdkSuites.AssertEqual("POST " + Fs + "/objects/77/entries", handler.Lines[1], "into a folder");
                CheckFields(new JsonObject { ["Name"] = "link", ["Kind"] = "Symlink", ["SymlinkTarget"] = "../q1.csv", ["Exclusive"] = false }, BodyJson(handler, 1), "link body");
                SdkSuites.AssertEqual(4182L, existing.ObjectId, "200 is read as well");

                await client.CreateEntryAsync("shop", 77, new FileEntryCreateRequest { Name = "null", Kind = FileKindEnum.CharacterDevice, DeviceMajor = 1, DeviceMinor = 3 }).ConfigureAwait(false);
                CheckFields(new JsonObject { ["Name"] = "null", ["Kind"] = "CharacterDevice", ["DeviceMajor"] = 1, ["DeviceMinor"] = 3 }, BodyJson(handler, 2), "device body");
            }

            using (PepperXRestClient client = FakeRest(Always(409, Error("AlreadyExists"))))
            {
                AlreadyExistsException exists = await ExpectAsync<AlreadyExistsException>(() => client.CreateEntryAsync("shop", 77, new FileEntryCreateRequest { Name = "q1.csv" }), "exists").ConfigureAwait(false);
                SdkSuites.AssertEqual(409, exists.StatusCode, "status");
            }

            using (PepperXRestClient client = FakeRest(Always(400, Error("InvalidKey"))))
            {
                InvalidKeyException invalid = await ExpectAsync<InvalidKeyException>(() => client.CreateEntryAsync("shop", 0, new FileEntryCreateRequest { Path = "reports//q1.csv" }), "invalid").ConfigureAwait(false);
                SdkSuites.AssertEqual("reports//q1.csv", invalid.Key, "Key");
            }
        }

        private static async Task CreateDirectoriesAsync()
        {
            string entry = "{\"Name\":\"2026\",\"Path\":\"reports/2026\",\"ObjectId\":77,\"Kind\":\"Directory\"}";
            string folder = "{\"ObjectId\":77,\"ContainerName\":\"shop\",\"Kind\":\"Directory\",\"SizeBytes\":0}";
            ByteExchangeHandler handler = new ByteExchangeHandler((index, _) => index == 0 ? Json(201, entry) : Json(200, folder));
            using (PepperXRestClient client = FakeRest(handler))
            {
                FileObject result = await client.CreateDirectoriesAsync("shop", "reports/2026").ConfigureAwait(false);
                SdkSuites.AssertEqual("POST " + Fs + "/objects/root/entries", handler.Lines[0], "create");
                CheckFields(new JsonObject { ["Path"] = "reports/2026", ["Kind"] = "Directory", ["CreateParents"] = true, ["Exclusive"] = false }, BodyJson(handler, 0), "body");
                SdkSuites.AssertEqual("GET " + Fs + "/objects/77", handler.Lines[1], "read");
                SdkSuites.AssertEqual(77L, result.ObjectId, "ObjectId");
                SdkSuites.AssertEqual(FileKindEnum.Directory, result.Kind, "Kind");
            }
        }

        private static async Task RemoveEntryAsync()
        {
            ByteExchangeHandler handler = new ByteExchangeHandler((_, _) => Empty(204));
            using (PepperXRestClient client = FakeRest(handler))
            {
                SdkSuites.Assert(await client.RemoveEntryAsync("shop", 77, "q1.csv").ConfigureAwait(false), "removed");
                SdkSuites.AssertEqual("DELETE " + Fs + "/objects/77/entries?name=q1.csv", handler.Lines[0], "request line");
                SdkSuites.Assert(await client.RemoveEntryAsync("shop", 0, "a b&c.txt", FileKindEnum.File).ConfigureAwait(false), "removed with expectKind");
                SdkSuites.AssertEqual("DELETE " + Fs + "/objects/root/entries?name=a%20b%26c.txt&expectKind=File", handler.Lines[1], "escaping and expectKind");
                await client.RemoveEntryAsync("shop", 77, "drafts", FileKindEnum.Directory).ConfigureAwait(false);
                SdkSuites.AssertEqual("DELETE " + Fs + "/objects/77/entries?name=drafts&expectKind=Directory", handler.Lines[2], "expectKind Directory");
                await ExpectAsync<ArgumentException>(() => client.RemoveEntryAsync("shop", 77, "x", FileKindEnum.Symlink), "expectKind Symlink").ConfigureAwait(false);
            }

            string missing = "{\"Error\":\"NotFound\",\"Message\":\"'q1.csv' was not found.\",\"StatusCode\":404}";
            using (PepperXRestClient client = FakeRest(Always(404, missing)))
            {
                SdkSuites.Assert(!await client.RemoveEntryAsync("shop", 77, "q1.csv").ConfigureAwait(false), "false on 404");
            }

            using (PepperXRestClient client = FakeRest(Always(409, Error("IsADirectory"))))
            {
                await ExpectAsync<IsADirectoryException>(() => client.RemoveEntryAsync("shop", 1, "2026", FileKindEnum.File), "a folder").ConfigureAwait(false);
            }

            using (PepperXRestClient client = FakeRest(Always(409, Error("NotEmpty"))))
            {
                PepperXException notEmpty = await ExpectAsync<PepperXException>(() => client.RemoveEntryAsync("shop", 1, "2026"), "not empty").ConfigureAwait(false);
                SdkSuites.AssertEqual(ApiErrorEnum.NotEmpty, notEmpty.ErrorType, "NotEmpty");
            }
        }

        private static async Task RenameAsync()
        {
            ByteExchangeHandler handler = Always(200, Sample("renameResult"));
            using (PepperXRestClient client = FakeRest(handler))
            {
                FileRenameResult result = await client.RenameAsync("shop", new FileRenameRequest { SourceParentId = 1, SourceName = "reports", TargetParentId = 1, TargetName = "archive" }).ConfigureAwait(false);
                SdkSuites.AssertEqual("POST " + Fs + "/rename", handler.Lines[0], "request line");
                JsonObject sent = BodyJson(handler, 0)!.AsObject();
                CheckFields(new JsonObject { ["SourceParentId"] = 1, ["SourceName"] = "reports", ["TargetParentId"] = 1, ["TargetName"] = "archive", ["Replace"] = false }, sent, "body");
                SdkSuites.Assert(!sent.ContainsKey("SourcePath") && !sent.ContainsKey("TargetPath"), "no paths");
                SdkSuites.AssertEqual(77L, result.ObjectId, "ObjectId");
                SdkSuites.AssertEqual(1L, result.ParentId, "ParentId");
                SdkSuites.AssertEqual("archive", result.Name, "Name");
                SdkSuites.AssertEqual("archive", result.Path, "Path");
                SdkSuites.Assert(result.ReplacedObjectId == null, "nothing replaced");

                await client.RenamePathAsync("shop", "reports", "archive/2026-reports", true).ConfigureAwait(false);
                JsonObject paths = BodyJson(handler, 1)!.AsObject();
                CheckFields(new JsonObject { ["SourcePath"] = "reports", ["TargetPath"] = "archive/2026-reports", ["Replace"] = true }, paths, "path body");
                SdkSuites.Assert(!paths.ContainsKey("SourceParentId"), "no IDs");
            }

            using (PepperXRestClient client = FakeRest(Always(409, Error("RenameCycle"))))
            {
                await ExpectAsync<RenameCycleException>(() => client.RenamePathAsync("shop", "reports", "reports/2026/old"), "cycle").ConfigureAwait(false);
            }

            string share = "{\"Error\":\"ShareModeConflict\",\"Message\":\"'reports' is open by SMB client c1, which does not allow delete.\",\"StatusCode\":409}";
            using (PepperXRestClient client = FakeRest(Always(409, share)))
            {
                await ExpectAsync<ShareModeConflictException>(() => client.RenamePathAsync("shop", "reports", "archive"), "share mode").ConfigureAwait(false);
            }
        }

        private static async Task DeleteAsync()
        {
            const string job = "job_mz1m2b3c_Hq7Wn4KxR2d";
            JsonObject running = _Fixture["deleteStatus"]!.DeepClone().AsObject();
            running["State"] = "Running";
            running["CompletedUtc"] = null;
            ByteExchangeHandler handler = Always(202, running.ToJsonString());
            using (PepperXRestClient client = FakeRest(handler))
            {
                FileDeleteStatus started = await client.DeleteFilesAsync("shop", new[] { new FileEntryReference("reports/2025", FileKindEnum.Directory), new FileEntryReference { ParentId = 9, NameBase64 = "Y2Fm6Q==" } }).ConfigureAwait(false);
                SdkSuites.AssertEqual("POST " + Fs + "/delete", handler.Lines[0], "request line");
                JsonArray entries = BodyJson(handler, 0)!["Entries"]!.AsArray();
                SdkSuites.AssertEqual("{\"Path\":\"reports/2025\",\"ExpectKind\":\"Directory\"}", entries[0]!.ToJsonString(), "by path");
                SdkSuites.AssertEqual("{\"ParentId\":9,\"NameBase64\":\"Y2Fm6Q==\"}", entries[1]!.ToJsonString().Replace("\\u002B", "+", StringComparison.Ordinal), "by folder and name");
                SdkSuites.AssertEqual(JobStateEnum.Running, started.State, "State");
                SdkSuites.Assert(started.CompletedUtc == null, "goes on");
                await ExpectAsync<TimeoutException>(() => client.WaitForFileDeleteAsync("shop", job, TimeSpan.Zero), "not ended in time").ConfigureAwait(false);
            }

            handler = Always(200, Sample("deleteStatus"));
            using (PepperXRestClient client = FakeRest(handler))
            {
                FileDeleteStatus ended = await client.WaitForFileDeleteAsync("shop", job).ConfigureAwait(false);
                await client.CancelFileDeleteAsync("shop", job).ConfigureAwait(false);
                SdkSuites.AssertEqual("GET " + Fs + "/delete/" + job, handler.Lines[0], "read");
                SdkSuites.AssertEqual("DELETE " + Fs + "/delete/" + job, handler.Lines[1], "cancel");
                SdkSuites.AssertEqual(job, ended.JobId, "JobId");
                SdkSuites.AssertEqual(JobStateEnum.Completed, ended.State, "State");
                SdkSuites.AssertEqual(18500L, ended.Deleted, "Deleted");
                SdkSuites.AssertEqual(2L, ended.Failed, "Failed");
                SdkSuites.AssertEqual(ApiErrorEnum.ShareModeConflict, ended.Failures[0].Error, "Failures");
                SdkSuites.AssertEqual("cmVwb3J0cy9jYWbp", ended.Failures[1].PathBase64, "a path that is not text");
            }

            using (PepperXRestClient client = FakeRest(Always(404, Error("StaleObject"))))
            {
                SdkSuites.Assert(await client.ReadFileDeleteAsync("shop", job).ConfigureAwait(false) == null, "null when there is none");
                await ExpectAsync<PepperXException>(() => client.WaitForFileDeleteAsync("shop", job), "waiting for none").ConfigureAwait(false);
            }
        }

        private static async Task ZipAsync()
        {
            ByteExchangeHandler handler = Always(200, "PK");
            using (PepperXRestClient client = FakeRest(handler))
            {
                using (Stream zip = await client.OpenZipAsync("shop", new[] { new FileEntryReference(String.Empty) }).ConfigureAwait(false))
                using (StreamReader reader = new StreamReader(zip)) SdkSuites.AssertEqual("PK", await reader.ReadToEndAsync().ConfigureAwait(false), "the body");
                SdkSuites.AssertEqual("POST " + Fs + "/zip", handler.Lines[0], "request line");
                SdkSuites.AssertEqual("{\"Entries\":[{\"Path\":\"\"}]}", BodyJson(handler, 0)!.ToJsonString(), "the whole container");
            }

            using (PepperXRestClient client = FakeRest(Always(404, Error("StaleObject"))))
                await ExpectAsync<StaleObjectException>(() => client.OpenZipAsync("shop", new[] { new FileEntryReference("gone") }), "missing").ConfigureAwait(false);
        }

        private static async Task LinkAsync()
        {
            string created = _Fixture["fileEntryLastPage"]!["Objects"]![0]!.ToJsonString();
            ByteExchangeHandler handler = Always(201, created);
            using (PepperXRestClient client = FakeRest(handler))
            {
                FileEntry entry = await client.LinkAsync("shop", new FileLinkRequest { ObjectId = 4182, TargetParentId = 9, TargetName = "q1-copy.csv" }).ConfigureAwait(false);
                SdkSuites.AssertEqual("POST " + Fs + "/link", handler.Lines[0], "request line");
                CheckFields(new JsonObject { ["ObjectId"] = 4182, ["TargetParentId"] = 9, ["TargetName"] = "q1-copy.csv" }, BodyJson(handler, 0), "body");
                SdkSuites.AssertEqual(4182L, entry.ObjectId, "ObjectId");
            }

            string tooMany = "{\"Error\":\"TooManyLinks\",\"Message\":\"'q1.csv' already has 65000 names (Files.MaxLinkCount).\",\"StatusCode\":409}";
            using (PepperXRestClient client = FakeRest(Always(409, tooMany)))
            {
                await ExpectAsync<TooManyLinksException>(() => client.LinkAsync("shop", new FileLinkRequest { ObjectId = 4182, TargetPath = "x" }), "too many links").ConfigureAwait(false);
            }
        }

        private static async Task ReadFileAsync()
        {
            byte[] part = Encoding.UTF8.GetBytes("1,A-100,3");
            ByteExchangeHandler handler = new ByteExchangeHandler((index, _) => index == 0 ? Bytes(part, false, "\"c-44\"", 44, 4182) : Bytes(Array.Empty<byte>(), true, "\"c-44\"", 44, 4182));
            using (PepperXRestClient client = FakeRest(handler))
            {
                FileReadResult result = (await client.ReadFileAsync("shop", 4182, 11, 9).ConfigureAwait(false))!;
                SdkSuites.AssertEqual("GET " + Fs + "/objects/4182/data?offset=11&count=9", handler.Lines[0], "request line");
                SdkSuites.AssertEqual("1,A-100,3", Encoding.UTF8.GetString(result.Data), "Data");
                SdkSuites.Assert(!result.Eof, "not at the end");
                SdkSuites.AssertEqual("\"c-44\"", result.ETag, "ETag");
                SdkSuites.AssertEqual(44L, result.ChangeCounter, "ChangeCounter");
                SdkSuites.AssertEqual(4182L, result.ObjectId, "ObjectId");
                SdkSuites.AssertEqual(11L, result.Offset, "Offset");
                SdkSuites.AssertEqual(9L, result.BytesRead, "BytesRead");

                FileReadResult end = (await client.ReadFileAsync("shop", 4182, 1000000, 10).ConfigureAwait(false))!;
                SdkSuites.Assert(end.Eof, "eof past the end");
                SdkSuites.AssertEqual(0, end.Data.Length, "no bytes past the end");
                await ExpectAsync<ArgumentOutOfRangeException>(() => client.ReadFileAsync("shop", 4182, 0, PepperXRestClient.MaxFileReadBytes + 1), "count too large").ConfigureAwait(false);
                await ExpectAsync<ArgumentOutOfRangeException>(() => client.ReadFileAsync("shop", 4182, -1, 1), "negative offset").ConfigureAwait(false);
            }

            using (PepperXRestClient client = FakeRest(Always(404, Error("StaleObject"))))
            {
                SdkSuites.Assert(await client.ReadFileAsync("shop", 4182, 0, 10).ConfigureAwait(false) == null, "null on 404");
            }

            using (PepperXRestClient client = FakeRest(Always(409, Error("IsADirectory"))))
            {
                await ExpectAsync<IsADirectoryException>(() => client.ReadFileAsync("shop", 77, 0, 10), "a folder").ConfigureAwait(false);
            }
        }

        private static async Task OpenFileAsync()
        {
            byte[] content = new byte[2500];
            for (int i = 0; i < content.Length; i++) content[i] = (byte)(i % 251);
            string fileObject = "{\"ObjectId\":5,\"ContainerName\":\"shop\",\"Kind\":\"File\",\"SizeBytes\":2500}";
            ByteExchangeHandler handler = new ByteExchangeHandler((index, request) =>
            {
                if (index == 0) return Json(200, fileObject);
                System.Collections.Specialized.NameValueCollection query = HttpUtility.ParseQueryString(request.RequestUri!.Query);
                int offset = Int32.Parse(query["offset"]!);
                int count = Int32.Parse(query["count"]!);
                int take = Math.Max(0, Math.Min(count, content.Length - offset));
                byte[] slice = new byte[take];
                Array.Copy(content, Math.Min(offset, content.Length), slice, 0, take);
                return Bytes(slice, offset + take >= content.Length, "\"c-1\"", 1, 5);
            });
            using (PepperXRestClient client = FakeRest(handler))
            {
                using (Stream stream = (await client.OpenFileAsync("shop", 5).ConfigureAwait(false))!)
                {
                    SdkSuites.AssertEqual("GET " + Fs + "/objects/5", handler.Lines[0], "reads the object first");
                    SdkSuites.Assert(stream.CanRead && stream.CanSeek && !stream.CanWrite, "seekable and read-only");
                    SdkSuites.AssertEqual(2500L, stream.Length, "Length");

                    using (MemoryStream all = new MemoryStream())
                    {
                        await stream.CopyToAsync(all).ConfigureAwait(false);
                        SdkSuites.Assert(all.ToArray().SequenceEqual(content), "every byte");
                    }
                    SdkSuites.AssertEqual("GET " + Fs + "/objects/5/data?offset=0&count=2500", handler.Lines[1], "one ranged read for a small file");

                    stream.Seek(-100, SeekOrigin.End);
                    byte[] tail = new byte[200];
                    int read = await stream.ReadAsync(tail, 0, tail.Length).ConfigureAwait(false);
                    SdkSuites.AssertEqual(100, read, "the last 100 bytes");
                    SdkSuites.AssertEqual(content[2400], tail[0], "first tail byte");
                    SdkSuites.AssertEqual(0, await stream.ReadAsync(tail, 0, tail.Length).ConfigureAwait(false), "0 at the end");

                    stream.Position = 1000;
                    byte[] middle = new byte[10];
                    SdkSuites.AssertEqual(10, stream.Read(middle, 0, 10), "a synchronous read");
                    SdkSuites.AssertEqual(content[1000], middle[0], "middle byte");
                    SdkSuites.AssertEqual(1010L, stream.Position, "Position advanced");
                    SdkSuites.AssertEqual(2, handler.Lines.Count, "the buffered chunk serves reads it holds");

                    try
                    {
                        stream.Write(middle, 0, 1);
                        throw new Exception("expected NotSupportedException");
                    }
                    catch (NotSupportedException)
                    {
                    }
                }
            }

            using (PepperXRestClient client = FakeRest(Always(404, Error("StaleObject"))))
            {
                SdkSuites.Assert(await client.OpenFileAsync("shop", 5).ConfigureAwait(false) == null, "null on 404");
            }

            using (PepperXRestClient client = FakeRest(Always(200, "{\"ObjectId\":77,\"Kind\":\"Directory\"}")))
            {
                await ExpectAsync<IsADirectoryException>(() => client.OpenFileAsync("shop", 77), "a folder").ConfigureAwait(false);
            }

            byte[] large = new byte[1048576 + 10];
            for (int i = 0; i < large.Length; i++) large[i] = (byte)(i % 253);
            ByteExchangeHandler chunked = new ByteExchangeHandler((index, request) =>
            {
                if (index == 0) return Json(200, "{\"ObjectId\":6,\"Kind\":\"File\",\"SizeBytes\":" + large.Length + "}");
                System.Collections.Specialized.NameValueCollection query = HttpUtility.ParseQueryString(request.RequestUri!.Query);
                int offset = Int32.Parse(query["offset"]!);
                int take = Math.Max(0, Math.Min(Int32.Parse(query["count"]!), large.Length - offset));
                byte[] slice = new byte[take];
                Array.Copy(large, offset, slice, 0, take);
                return Bytes(slice, offset + take >= large.Length, "\"c-1\"", 1, 6);
            });
            using (PepperXRestClient client = FakeRest(chunked))
            using (Stream stream = (await client.OpenFileAsync("shop", 6).ConfigureAwait(false))!)
            using (MemoryStream all = new MemoryStream())
            {
                await stream.CopyToAsync(all).ConfigureAwait(false);
                SdkSuites.Assert(all.ToArray().SequenceEqual(large), "every byte of a file larger than one chunk");
                SdkSuites.AssertEqual("GET " + Fs + "/objects/6/data?offset=0&count=1048576", chunked.Lines[1], "the first chunk");
                SdkSuites.AssertEqual("GET " + Fs + "/objects/6/data?offset=1048576&count=10", chunked.Lines[2], "the rest");
                SdkSuites.AssertEqual(3, chunked.Lines.Count, "two ranged reads");
            }
        }

        private static async Task WriteFileAsync()
        {
            ByteExchangeHandler handler = Always(200, Sample("writeResult"));
            using (PepperXRestClient client = FakeRest(handler))
            {
                byte[] chunk = new byte[] { 0, 1, 2, 255 };
                FileWriteResult result = await client.WriteFileAsync("shop", 4182, 8192, chunk).ConfigureAwait(false);
                SdkSuites.AssertEqual("PUT " + Fs + "/objects/4182/data?offset=8192&stable=true", handler.Lines[0], "request line");
                SdkSuites.Assert(handler.Bodies[0]!.SequenceEqual(chunk), "raw bytes");
                SdkSuites.AssertEqual("application/octet-stream", handler.Headers[0]["Content-Type"], "Content-Type");
                SdkSuites.Assert(!handler.Headers[0].ContainsKey("If-Match"), "no If-Match");
                SdkSuites.AssertEqual(4182L, result.ObjectId, "ObjectId");
                SdkSuites.AssertEqual(8192L, result.Offset, "Offset");
                SdkSuites.AssertEqual(4096L, result.BytesWritten, "BytesWritten");
                SdkSuites.AssertEqual(12288L, result.SizeBytes, "SizeBytes");
                SdkSuites.Assert(result.Committed, "Committed");
                SdkSuites.AssertEqual("6f1c0a9e5b2d4c37", result.WriteVerifier, "WriteVerifier");
                SdkSuites.AssertEqual(44L, result.ChangeCounter, "ChangeCounter");
                SdkSuites.AssertEqual("null", result.VersionId, "VersionId");

                await client.WriteFileAsync("shop", 4182, 0, chunk, false, "\"c-44\"").ConfigureAwait(false);
                SdkSuites.AssertEqual("PUT " + Fs + "/objects/4182/data?offset=0&stable=false", handler.Lines[1], "stable=false");
                SdkSuites.AssertEqual("\"c-44\"", handler.Headers[1]["If-Match"], "If-Match");
            }

            string tooLarge = "{\"Error\":\"TooLarge\",\"Message\":\"The body is over Files.MaxRangeWriteBytes.\",\"StatusCode\":413}";
            using (PepperXRestClient client = FakeRest(Always(413, tooLarge)))
            {
                PepperXException large = await ExpectAsync<PepperXException>(() => client.WriteFileAsync("shop", 4182, 0, new byte[1]), "too large").ConfigureAwait(false);
                SdkSuites.AssertEqual(ApiErrorEnum.TooLarge, large.ErrorType, "TooLarge");
            }

            using (PepperXRestClient client = FakeRest(Always(409, Error("NotAFile"))))
            {
                await ExpectAsync<NotAFileException>(() => client.WriteFileAsync("shop", 4182, 0, new byte[1]), "a structured value").ConfigureAwait(false);
            }
        }

        private static async Task WriteErrorsAsync()
        {
            string full = "{\"Error\":\"WriteBufferFull\",\"Message\":\"The write-back buffer of this controller is full (Files.WriteBackMaxBytes). Retry; writes are draining to storage.\",\"StatusCode\":503}";
            ByteExchangeHandler buffer = new ByteExchangeHandler((_, _) =>
            {
                HttpResponseMessage response = Json(503, full);
                response.Headers.TryAddWithoutValidation("Retry-After", "1");
                return response;
            });
            using (PepperXRestClient client = FakeRest(buffer))
            {
                WriteBufferFullException thrown = await ExpectAsync<WriteBufferFullException>(() => client.WriteFileAsync("shop", 4182, 0, new byte[1], false), "buffer full").ConfigureAwait(false);
                SdkSuites.AssertEqual((TimeSpan?)TimeSpan.FromSeconds(1), thrown.RetryAfter, "RetryAfter");
                SdkSuites.AssertEqual(503, thrown.StatusCode, "status");
                SdkSuites.AssertEqual(ApiErrorEnum.WriteBufferFull, thrown.ErrorType, "ErrorType");
            }

            using (PepperXRestClient client = FakeRest(Always(503, full)))
            {
                WriteBufferFullException thrown = await ExpectAsync<WriteBufferFullException>(() => client.WriteFileAsync("shop", 4182, 0, new byte[1]), "no Retry-After").ConfigureAwait(false);
                SdkSuites.Assert(thrown.RetryAfter == null, "RetryAfter is null without the header");
            }

            using (PepperXRestClient client = FakeRest(Always(409, Error("LockConflict"))))
            {
                LockConflictException thrown = await ExpectAsync<LockConflictException>(() => client.WriteFileAsync("shop", 4182, 0, new byte[1]), "locked").ConfigureAwait(false);
                SdkSuites.AssertEqual("nfs-7f3a", thrown.Holder!.ClientId, "Holder.ClientId");
                SdkSuites.AssertEqual("pid-4412", thrown.Holder.Owner, "Holder.Owner");
                SdkSuites.AssertEqual(0L, thrown.Holder.Offset, "Holder.Offset");
                SdkSuites.AssertEqual(4096L, thrown.Holder.Length, "Holder.Length");
                SdkSuites.AssertEqual("warden-a", thrown.Holder.InstanceId, "Holder.InstanceId");
            }
        }

        private static async Task CommitAsync()
        {
            ByteExchangeHandler handler = Always(200, Sample("commitResponse"));
            using (PepperXRestClient client = FakeRest(handler))
            {
                FileCommitResponse result = await client.CommitFileAsync("shop", 4182).ConfigureAwait(false);
                SdkSuites.AssertEqual("POST " + Fs + "/objects/4182/commit", handler.Lines[0], "request line");
                SdkSuites.Assert(handler.Bodies[0] == null, "no body");
                SdkSuites.AssertEqual(4182L, result.ObjectId, "ObjectId");
                SdkSuites.Assert(result.Committed, "Committed");
                SdkSuites.AssertEqual("6f1c0a9e5b2d4c37", result.WriteVerifier, "WriteVerifier");
                SdkSuites.AssertEqual(45L, result.ChangeCounter, "ChangeCounter");
                SdkSuites.AssertEqual("3HL4kqtJlcpXroDTDmJ+rmSpXd3dIbrHY", result.VersionId, "VersionId");
                SdkSuites.AssertEqual(12288L, result.SizeBytes, "SizeBytes");
            }

            using (PepperXRestClient client = FakeRest(Always(404, Error("StaleObject"))))
            {
                await ExpectAsync<StaleObjectException>(() => client.CommitFileAsync("shop", 4182), "stale").ConfigureAwait(false);
            }
        }

        private static async Task WriteByPathAsync()
        {
            string entry = "{\"Name\":\"q1.csv\",\"Path\":\"reports/2026/q1.csv\",\"ObjectId\":4182,\"Kind\":\"File\"}";
            byte[] data = Encoding.UTF8.GetBytes("id,sku,qty\n");

            ByteExchangeHandler fresh = new ByteExchangeHandler((index, _) => index == 0
                ? Json(201, entry)
                : Json(200, "{\"ObjectId\":4182,\"Offset\":0,\"BytesWritten\":11,\"SizeBytes\":11,\"Committed\":true,\"WriteVerifier\":\"v\",\"ChangeCounter\":2,\"VersionId\":\"null\"}"));
            using (PepperXRestClient client = FakeRest(fresh))
            {
                FileWriteResult result = await client.WriteFileByPathAsync("shop", "reports/2026/q1.csv", data, true).ConfigureAwait(false);
                SdkSuites.AssertEqual("POST " + Fs + "/objects/root/entries", fresh.Lines[0], "create");
                CheckFields(new JsonObject { ["Path"] = "reports/2026/q1.csv", ["Kind"] = "File", ["CreateParents"] = true, ["Exclusive"] = false }, BodyJson(fresh, 0), "create body");
                SdkSuites.AssertEqual("PUT " + Fs + "/objects/4182/data?offset=0&stable=true", fresh.Lines[1], "write at 0, committed");
                SdkSuites.Assert(fresh.Bodies[1]!.SequenceEqual(data), "the bytes");
                SdkSuites.AssertEqual(2, fresh.Lines.Count, "no truncate when the size matches");
                SdkSuites.AssertEqual(11L, result.SizeBytes, "SizeBytes");
            }

            ByteExchangeHandler longer = new ByteExchangeHandler((index, _) =>
            {
                if (index == 0) return Json(200, entry);
                if (index == 1) return Json(200, "{\"ObjectId\":4182,\"Offset\":0,\"BytesWritten\":11,\"SizeBytes\":500,\"Committed\":true,\"WriteVerifier\":\"v\",\"ChangeCounter\":3,\"VersionId\":\"null\"}");
                return Json(200, "{\"ObjectId\":4182,\"Kind\":\"File\",\"SizeBytes\":11,\"VersionId\":\"null\",\"FileAttributes\":{\"ChangeCounter\":4}}");
            });
            using (PepperXRestClient client = FakeRest(longer))
            {
                FileWriteResult result = await client.WriteFileByPathAsync("shop", "q1.csv", data).ConfigureAwait(false);
                SdkSuites.AssertEqual(false, BodyJson(longer, 0)!["CreateParents"]!.GetValue<bool>(), "CreateParents defaults to false");
                SdkSuites.AssertEqual("PATCH " + Fs + "/objects/4182", longer.Lines[2], "truncate");
                SdkSuites.AssertEqual(11L, BodyJson(longer, 2)!["SizeBytes"]!.GetValue<long>(), "to the new length");
                SdkSuites.AssertEqual(11L, result.SizeBytes, "SizeBytes after truncate");
                SdkSuites.AssertEqual(4L, result.ChangeCounter, "ChangeCounter after truncate");
            }

            using (PepperXRestClient client = FakeRest(Always(409, Error("AlreadyExists"))))
            {
                await ExpectAsync<AlreadyExistsException>(() => client.WriteFileByPathAsync("shop", "reports", data), "a folder in the way").ConfigureAwait(false);
            }
        }

        private static async Task ReadByPathAsync()
        {
            byte[] part = Encoding.UTF8.GetBytes("id,sku");
            ByteExchangeHandler handler = new ByteExchangeHandler((index, _) => index == 0 ? Json(200, Sample("resolution")) : Bytes(part, false, "\"c-43\"", 43, 4182));
            using (PepperXRestClient client = FakeRest(handler))
            {
                FileReadResult result = (await client.ReadFileByPathAsync("shop", "reports/2026/q1.csv", 0, 6).ConfigureAwait(false))!;
                SdkSuites.AssertEqual("GET " + Fs + "/resolve?path=reports%2F2026%2Fq1.csv&followSymlinks=true", handler.Lines[0], "resolve following links");
                SdkSuites.AssertEqual("GET " + Fs + "/objects/4182/data?offset=0&count=6", handler.Lines[1], "read");
                SdkSuites.AssertEqual("id,sku", Encoding.UTF8.GetString(result.Data), "Data");
            }

            string missing = "{\"Error\":\"NotFound\",\"Message\":\"missing\",\"StatusCode\":404}";
            ByteExchangeHandler none = Always(404, missing);
            using (PepperXRestClient client = FakeRest(none))
            {
                SdkSuites.Assert(await client.ReadFileByPathAsync("shop", "nope", 0, 6).ConfigureAwait(false) == null, "null when missing");
                SdkSuites.AssertEqual(1, none.Lines.Count, "no read after a missing path");
            }
        }

        private static async Task SnapshotFilesAsync()
        {
            const string name = "nightly-2026-12-23";
            const string snap = "GET /v1.0/containers/shop/snapshots/" + name + "/fs";
            ByteExchangeHandler handler = Always(200, Sample("folderSnapshots"));
            using (PepperXRestClient client = FakeRest(handler))
            {
                List<FolderSnapshot> found = await client.ListFolderSnapshotsAsync("shop", 77).ConfigureAwait(false);
                SdkSuites.AssertEqual("GET " + Fs + "/objects/77/snapshots", handler.Lines[0], "folder snapshots");
                SdkSuites.AssertEqual(2, found.Count, "Count");
                SdkSuites.AssertEqual("snp_01kd8t3v5n9q", found[0].SnapshotId, "SnapshotId");
                SdkSuites.AssertEqual(name, found[0].Name, "Name");
                SdkSuites.AssertEqual(new DateTime(2026, 12, 23, 1, 0, 0, 421, DateTimeKind.Utc), found[0].AsOfUtc.ToUniversalTime(), "AsOfUtc");
                SdkSuites.AssertEqual("reports/old", found[1].Path, "Path");
                SdkSuites.Assert(found[0].ExpiresUtc != null && found[1].ExpiresUtc == null, "ExpiresUtc");
            }

            handler = Always(200, Sample("snapshotFile"));
            using (PepperXRestClient client = FakeRest(handler))
            {
                SnapshotFile file = (await client.ReadSnapshotFileAsync("shop", name, "reports/2026/latest").ConfigureAwait(false))!;
                SdkSuites.AssertEqual(snap + "/entry?path=reports%2F2026%2Flatest", handler.Lines[0], "entry by path");
                SdkSuites.AssertEqual(FileKindEnum.Symlink, file.Kind, "Kind");
                SdkSuites.AssertEqual("q1.csv", file.Attributes.SymlinkTarget, "SymlinkTarget");
                SdkSuites.AssertEqual(4190L, file.ObjectId, "ObjectId");
                await client.ReadSnapshotFileAsync("shop", name, String.Empty, file.NodeId).ConfigureAwait(false);
                SdkSuites.AssertEqual(snap + "/entry?node=" + file.NodeId, handler.Lines[1], "entry by NodeId");
                await ExpectAsync<ArgumentException>(() => client.ReadSnapshotFileAsync("shop", name, "a", file.NodeId), "both path and NodeId").ConfigureAwait(false);
            }

            handler = Always(200, Sample("snapshotFileList"));
            using (PepperXRestClient client = FakeRest(handler))
            {
                SnapshotFileList page = await client.ListSnapshotFilesAsync("shop", name, "reports/2026", null, 1, "a b").ConfigureAwait(false);
                SdkSuites.AssertEqual(snap + "/entries?path=reports%2F2026&maxResults=1&continuationToken=a%20b", handler.Lines[0], "entries");
                SdkSuites.Assert(!page.EndOfResults && page.ContinuationToken == "czpxMS5jc3Y", "paging");
                SdkSuites.AssertEqual("q1.csv", page.Objects.Single().Name, "Name");
                SdkSuites.AssertEqual((long?)18, page.Objects[0].Attributes.SizeBytes, "SizeBytes");
                SdkSuites.Assert(page.Objects[0].ExpiresUtc != null, "ExpiresUtc");
            }

            handler = new ByteExchangeHandler((_, _) => Bytes(new byte[] { 1, 2, 3 }, true, "", 0, 0));
            using (PepperXRestClient client = FakeRest(handler))
            {
                FileReadResult read = (await client.ReadSnapshotFileDataAsync("shop", name, "reports/2026/q1.csv", 15, 100).ConfigureAwait(false))!;
                SdkSuites.AssertEqual(snap + "/data?path=reports%2F2026%2Fq1.csv&offset=15&count=100", handler.Lines[0], "data");
                SdkSuites.Assert(read.Eof && read.Data.Length == 3 && read.BytesRead == 3 && read.Offset == 15, "the read");
                await ExpectAsync<ArgumentOutOfRangeException>(() => client.ReadSnapshotFileDataAsync("shop", name, "x", -1, 1), "a negative offset").ConfigureAwait(false);
            }

            using (PepperXRestClient client = FakeRest(Always(404, Error("StaleObject"))))
            {
                SdkSuites.Assert(await client.ReadSnapshotFileAsync("shop", name, "gone").ConfigureAwait(false) == null, "entry null on 404");
                SdkSuites.Assert(await client.ReadSnapshotFileDataAsync("shop", name, "gone", 0, 1).ConfigureAwait(false) == null, "data null on 404");
                await ExpectAsync<StaleObjectException>(() => client.ListFolderSnapshotsAsync("shop", 77), "a folder that is gone").ConfigureAwait(false);
            }

            using (PepperXRestClient client = FakeRest(Always(409, Error("NotADirectory"))))
            {
                await ExpectAsync<NotADirectoryException>(() => client.ListSnapshotFilesAsync("shop", name, "q1.csv"), "a file listed").ConfigureAwait(false);
            }
        }

        private static async Task ErrorCodesAsync()
        {
            Dictionary<string, Type> types = new Dictionary<string, Type>(StringComparer.Ordinal)
            {
                { "StaleObject", typeof(StaleObjectException) },
                { "AlreadyExists", typeof(AlreadyExistsException) },
                { "NotADirectory", typeof(NotADirectoryException) },
                { "IsADirectory", typeof(IsADirectoryException) },
                { "NotAFile", typeof(NotAFileException) },
                { "RenameCycle", typeof(RenameCycleException) },
                { "NotEmpty", typeof(PepperXException) },
                { "LockConflict", typeof(LockConflictException) },
                { "InvalidKey", typeof(InvalidKeyException) }
            };

            foreach (KeyValuePair<string, JsonNode?> error in _Fixture["errors"]!.AsObject())
            {
                string code = error.Key;
                SdkSuites.Assert(types.ContainsKey(code), "the test knows " + code);
                int status = ErrorStatus(code);
                ApiErrorEnum expected = Enum.Parse<ApiErrorEnum>(code);
                SdkSuites.AssertEqual(expected, PepperXErrorMap.Classify(code, status), code + " classified");
                SdkSuites.AssertEqual(types[code], PepperXException.Create(expected, status, "x").GetType(), code + " Create");

                using (PepperXRestClient client = FakeRest(Always(status, error.Value!.ToJsonString())))
                {
                    PepperXException thrown = await ExpectAsync<PepperXException>(() => client.CommitFileAsync("shop", 4182), code).ConfigureAwait(false);
                    SdkSuites.AssertEqual(types[code], thrown.GetType(), code + " type");
                    SdkSuites.AssertEqual(expected, thrown.ErrorType, code + " ErrorType");
                    SdkSuites.AssertEqual(status, thrown.StatusCode, code + " status");
                    SdkSuites.AssertEqual(error.Value!["Message"]!.GetValue<string>(), thrown.Message, code + " message");
                }
            }

            Dictionary<string, Type> others = new Dictionary<string, Type>(StringComparer.Ordinal)
            {
                { "ShareModeConflict", typeof(ShareModeConflictException) },
                { "TooManyLinks", typeof(TooManyLinksException) },
                { "WriteBufferFull", typeof(WriteBufferFullException) },
                { "NameCaseConflict", typeof(NameCaseConflictException) }
            };
            foreach (KeyValuePair<string, Type> other in others)
            {
                ApiErrorEnum expected = Enum.Parse<ApiErrorEnum>(other.Key);
                SdkSuites.AssertEqual(expected, PepperXErrorMap.Classify(other.Key, 409), other.Key + " classified");
                SdkSuites.AssertEqual(other.Value, PepperXException.Create(expected, 409, "x").GetType(), other.Key + " Create");
            }

            SdkSuites.AssertEqual(ApiErrorEnum.NameCaseConflict + 1, ApiErrorEnum.LockConflict, "LockConflict follows NameCaseConflict");
            SdkSuites.AssertEqual(ApiErrorEnum.LockConflict + 4, ApiErrorEnum.WriteBufferFull, "the five codes are in the server's order");
            SdkSuites.AssertEqual(ApiErrorEnum.StaleObject, ApiErrorEnum.WriteBufferFull - 1, "StaleObject before WriteBufferFull");
        }

        private static Task ErrorContextAsync()
        {
            StaleObjectException stale = new StaleObjectException(404, "x", Error("StaleObject"));
            SdkSuites.AssertEqual((long?)4182, stale.ObjectId, "ObjectId");
            SdkSuites.Assert(new StaleObjectException(404, "x", "{\"Error\":\"StaleObject\"}").ObjectId == null, "no Context");
            SdkSuites.Assert(new StaleObjectException(404, "x", "not json").ObjectId == null, "not JSON");
            SdkSuites.Assert(new StaleObjectException(404, "x").ObjectId == null, "no body");
            SdkSuites.AssertEqual((long?)7, new StaleObjectException(404, "x", "{\"context\":{\"objectid\":7}}").ObjectId, "any case");

            LockConflictException locked = new LockConflictException(409, "x", Error("LockConflict"));
            SdkSuites.AssertEqual("nfs-7f3a", locked.Holder!.ClientId, "Holder");
            SdkSuites.Assert(new LockConflictException(409, "x", "{\"Error\":\"LockConflict\",\"Context\":{}}").Holder == null, "no Holder");
            SdkSuites.Assert(new LockConflictException(409, "x", "{\"Error\":\"LockConflict\",\"Context\":{\"Holder\":{\"Offset\":\"bad\"}}}").Holder == null, "an unreadable Holder");
            SdkSuites.Assert(new LockConflictException(409, "x").Holder == null, "no body");
            SdkSuites.Assert(new WriteBufferFullException(503, "x").RetryAfter == null, "RetryAfter defaults to null");
            return Task.CompletedTask;
        }

        private static JsonObject WsOk(JsonObject request, JsonNode? result, string? dataBase64 = null)
        {
            JsonObject response = new JsonObject
            {
                ["RequestId"] = request["RequestId"]!.DeepClone(),
                ["Type"] = "Response",
                ["Success"] = true,
                ["StatusCode"] = 200,
                ["Result"] = result?.DeepClone()
            };
            if (dataBase64 != null) response["DataBase64"] = dataBase64;
            return response;
        }

        private static JsonObject WsFailure(JsonObject request, JsonNode error)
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

        private static JsonObject WsAnswer(JsonObject request)
        {
            string operation = request["Operation"]!.GetValue<string>();
            switch (operation)
            {
                case "FileResolve": return WsOk(request, _Fixture["resolution"]);
                case "FileObjectRead":
                case "FileAttributesUpdate": return WsOk(request, _Fixture["fileObject"]);
                case "FileEntryList": return WsOk(request, _Fixture["fileEntryPage"]);
                case "FileEntryCreate":
                case "FileLink": return WsOk(request, _Fixture["fileEntryLastPage"]!["Objects"]![0]);
                case "FileEntryDelete": return WsOk(request, null);
                case "FileRename": return WsOk(request, _Fixture["renameResult"]);
                case "FileDelete":
                case "FileDeleteRead":
                case "FileDeleteCancel": return WsOk(request, _Fixture["deleteStatus"]);
                case "FileDataRead":
                    return WsOk(request, new JsonObject
                    {
                        ["ObjectId"] = 4182,
                        ["Offset"] = 11,
                        ["BytesRead"] = 9,
                        ["Eof"] = true,
                        ["SizeBytes"] = 20,
                        ["ETag"] = "\"c-44\"",
                        ["ChangeCounter"] = 44
                    }, Convert.ToBase64String(Encoding.UTF8.GetBytes("1,A-100,3")));
                case "FileDataWrite": return WsOk(request, _Fixture["writeResult"]);
                case "FileCommit": return WsOk(request, _Fixture["commitResponse"]);
                default: throw new InvalidOperationException("unexpected operation " + operation);
            }
        }

        private static async Task WebsocketAsync()
        {
            List<JsonObject> sent = new List<JsonObject>();
            using (VersioningSuites.FakeWebsocketServer server = new VersioningSuites.FakeWebsocketServer(request =>
            {
                lock (sent) sent.Add(request);
                return WsAnswer(request);
            }))
            await using (PepperXWebsocketClient client = new PepperXWebsocketClient(server.Url))
            {
                await client.ConnectAsync(CancellationToken.None).ConfigureAwait(false);

                FileResolution resolution = (await client.ResolvePathAsync("shop", "reports/2026/q1.csv", true).ConfigureAwait(false))!;
                SdkSuites.AssertEqual(77L, resolution.ParentId, "resolve ParentId");
                CheckEnvelope(sent[0], "FileResolve", new JsonObject { ["Path"] = "reports/2026/q1.csv", ["FollowSymlinks"] = true });

                CheckFileObject((await client.ReadFileObjectAsync("shop", 4182).ConfigureAwait(false))!, "WebSocket object");
                CheckEnvelope(sent[1], "FileObjectRead", new JsonObject { ["ObjectId"] = 4182 });

                await client.UpdateFileAttributesAsync("shop", 4182, new FileAttributesUpdate { Mode = "0600", SizeBytes = 0 }, "\"c-43\"").ConfigureAwait(false);
                CheckEnvelope(sent[2], "FileAttributesUpdate", new JsonObject { ["ObjectId"] = 4182, ["IfMatch"] = "\"c-43\"", ["Mode"] = "0600", ["SizeBytes"] = 0 });
                SdkSuites.Assert(sent[2]["Body"]!["Uid"] == null, "null attributes are not sent");

                EnumerationResult<FileEntry> page = await client.EnumerateEntriesAsync("shop", 77, new FileEntryQuery { MaxResults = 2, IncludeAttributes = true }).ConfigureAwait(false);
                SdkSuites.AssertEqual(2, page.Objects.Count, "page entries");
                CheckEnvelope(sent[3], "FileEntryList", new JsonObject { ["ObjectId"] = 77, ["MaxResults"] = 2, ["IncludeAttributes"] = true });

                FileEntry created = await client.CreateEntryAsync("shop", 0, new FileEntryCreateRequest { Path = "reports/2026", Kind = FileKindEnum.Directory, CreateParents = true }).ConfigureAwait(false);
                SdkSuites.AssertEqual(4182L, created.ObjectId, "created ObjectId");
                CheckEnvelope(sent[4], "FileEntryCreate", new JsonObject { ["ObjectId"] = "root", ["Path"] = "reports/2026", ["Kind"] = "Directory", ["CreateParents"] = true, ["Exclusive"] = true });

                SdkSuites.Assert(await client.RemoveEntryAsync("shop", 77, "q1.csv", FileKindEnum.File).ConfigureAwait(false), "removed");
                CheckEnvelope(sent[5], "FileEntryDelete", new JsonObject { ["ObjectId"] = 77, ["Name"] = "q1.csv", ["ExpectKind"] = "File" });

                FileRenameResult renamed = await client.RenamePathAsync("shop", "reports", "archive").ConfigureAwait(false);
                SdkSuites.AssertEqual("archive", renamed.Name, "renamed");
                CheckEnvelope(sent[6], "FileRename", new JsonObject { ["SourcePath"] = "reports", ["TargetPath"] = "archive", ["Replace"] = false });

                await client.LinkAsync("shop", new FileLinkRequest { ObjectId = 4182, TargetParentId = 9, TargetName = "q1-copy.csv" }).ConfigureAwait(false);
                CheckEnvelope(sent[7], "FileLink", new JsonObject { ["ObjectId"] = 4182, ["TargetParentId"] = 9, ["TargetName"] = "q1-copy.csv" });

                FileReadResult read = (await client.ReadFileAsync("shop", 4182, 11, 9).ConfigureAwait(false))!;
                SdkSuites.AssertEqual("1,A-100,3", Encoding.UTF8.GetString(read.Data), "read Data");
                SdkSuites.Assert(read.Eof, "read Eof");
                SdkSuites.AssertEqual("\"c-44\"", read.ETag, "read ETag");
                SdkSuites.AssertEqual((long?)20, read.SizeBytes, "read SizeBytes");
                SdkSuites.AssertEqual(9L, read.BytesRead, "read BytesRead");
                CheckEnvelope(sent[8], "FileDataRead", new JsonObject { ["ObjectId"] = 4182, ["Offset"] = 11, ["Count"] = 9 });

                byte[] chunk = new byte[] { 1, 2, 3, 250 };
                FileWriteResult written = await client.WriteFileAsync("shop", 4182, 8192, chunk, false, "\"c-44\"").ConfigureAwait(false);
                SdkSuites.AssertEqual(4096L, written.BytesWritten, "written");
                CheckEnvelope(sent[9], "FileDataWrite", new JsonObject { ["ObjectId"] = 4182, ["Offset"] = 8192, ["Stable"] = false, ["IfMatch"] = "\"c-44\"" });
                SdkSuites.AssertEqual(Convert.ToBase64String(chunk), sent[9]["DataBase64"]!.GetValue<string>(), "the bytes in the envelope's DataBase64");
                SdkSuites.Assert(sent[9]["Body"]!["DataBase64"] == null, "not in the body");

                FileCommitResponse committed = await client.CommitFileAsync("shop", 4182).ConfigureAwait(false);
                SdkSuites.AssertEqual(45L, committed.ChangeCounter, "committed");
                CheckEnvelope(sent[10], "FileCommit", new JsonObject { ["ObjectId"] = 4182 });

                FileDeleteStatus deleted = await client.DeleteFilesAsync("shop", new[] { new FileEntryReference("reports/2025") }).ConfigureAwait(false);
                SdkSuites.AssertEqual(18500L, deleted.Deleted, "deleted");
                SdkSuites.AssertEqual("reports/2025", sent[11]["Body"]!["Entries"]![0]!["Path"]!.GetValue<string>(), "the path");
                await client.WaitForFileDeleteAsync("shop", deleted.JobId).ConfigureAwait(false);
                CheckEnvelope(sent[12], "FileDeleteRead", new JsonObject { ["JobId"] = deleted.JobId });
                await client.CancelFileDeleteAsync("shop", deleted.JobId).ConfigureAwait(false);
                CheckEnvelope(sent[13], "FileDeleteCancel", new JsonObject { ["JobId"] = deleted.JobId });

                SdkSuites.Assert(sent[0]["DataBase64"] == null, "no DataBase64 on other operations");
                SdkSuites.Assert(sent[0]["Key"] == null, "no Key on file operations");
            }
        }

        private static void CheckEnvelope(JsonObject sent, string operation, JsonObject body)
        {
            SdkSuites.AssertEqual(operation, sent["Operation"]!.GetValue<string>(), "operation");
            SdkSuites.AssertEqual("shop", sent["Container"]!.GetValue<string>(), operation + " container");
            CheckFields(body, sent["Body"], operation + " body");
        }

        private static async Task WebsocketMissingAsync()
        {
            JsonNode notFound = JsonNode.Parse("{\"Error\":\"NotFound\",\"Message\":\"missing\",\"StatusCode\":404}")!;
            using (VersioningSuites.FakeWebsocketServer server = new VersioningSuites.FakeWebsocketServer(request => WsFailure(request, notFound)))
            await using (PepperXWebsocketClient client = new PepperXWebsocketClient(server.Url))
            {
                await client.ConnectAsync(CancellationToken.None).ConfigureAwait(false);
                SdkSuites.Assert(await client.ResolvePathAsync("shop", "nope").ConfigureAwait(false) == null, "resolve null");
                SdkSuites.Assert(await client.ReadFileObjectAsync("shop", 5).ConfigureAwait(false) == null, "object null");
                SdkSuites.Assert(await client.ReadFileAsync("shop", 5, 0, 1).ConfigureAwait(false) == null, "read null");
                SdkSuites.Assert(!await client.RemoveEntryAsync("shop", 5, "x").ConfigureAwait(false), "remove false");
                SdkSuites.Assert(await client.ReadFileByPathAsync("shop", "nope", 0, 1).ConfigureAwait(false) == null, "read by path null");
            }

            foreach (KeyValuePair<string, JsonNode?> error in _Fixture["errors"]!.AsObject())
            {
                if (error.Value!["StatusCode"]!.GetValue<int>() == 404) continue;
                using (VersioningSuites.FakeWebsocketServer server = new VersioningSuites.FakeWebsocketServer(request => WsFailure(request, error.Value)))
                await using (PepperXWebsocketClient client = new PepperXWebsocketClient(server.Url))
                {
                    await client.ConnectAsync(CancellationToken.None).ConfigureAwait(false);
                    PepperXException thrown = await ExpectAsync<PepperXException>(() => client.CommitFileAsync("shop", 4182), "WebSocket " + error.Key).ConfigureAwait(false);
                    SdkSuites.AssertEqual(Enum.Parse<ApiErrorEnum>(error.Key), thrown.ErrorType, "WebSocket " + error.Key);
                    if (error.Key == "LockConflict") SdkSuites.AssertEqual("nfs-7f3a", ((LockConflictException)thrown).Holder!.ClientId, "WebSocket Holder");
                }
            }

            JsonNode stale = _Fixture["errors"]!["StaleObject"]!;
            using (VersioningSuites.FakeWebsocketServer server = new VersioningSuites.FakeWebsocketServer(request => WsFailure(request, stale)))
            await using (PepperXWebsocketClient client = new PepperXWebsocketClient(server.Url))
            {
                await client.ConnectAsync(CancellationToken.None).ConfigureAwait(false);
                StaleObjectException thrown = await ExpectAsync<StaleObjectException>(() => client.WriteFileAsync("shop", 4182, 0, new byte[1]), "WebSocket stale write").ConfigureAwait(false);
                SdkSuites.AssertEqual((long?)4182, thrown.ObjectId, "WebSocket stale ObjectId");
            }
        }

        #endregion

        #region Private-Methods-Live

        private static async Task LiveWebsocketAsync(CancellationToken token)
        {
            using (PepperXRestClient rest = SdkSuites.Rest(TimeSpan.FromSeconds(60)))
            {
                string container = SdkSuites.NewContainerName();
                await rest.CreateContainerAsync(container, null, token).ConfigureAwait(false);
                try
                {
                    await using (PepperXWebsocketClient ws = SdkSuites.Websocket())
                    {
                        await ws.ConnectAsync(token).ConfigureAwait(false);
                        FileObject folder = await ws.CreateDirectoriesAsync(container, "reports/2026", token).ConfigureAwait(false);
                        SdkSuites.AssertEqual(FileKindEnum.Directory, folder.Kind, "a folder");
                        FileEntry file = await ws.CreateEntryAsync(container, folder.ObjectId, new FileEntryCreateRequest { Name = "q1.csv", Kind = FileKindEnum.File }, token).ConfigureAwait(false);
                        await ws.WriteFileAsync(container, file.ObjectId, 0, Encoding.UTF8.GetBytes("id,qty\n"), true, null, token).ConfigureAwait(false);
                        FileWriteResult written = await ws.WriteFileAsync(container, file.ObjectId, 7, Encoding.UTF8.GetBytes("1,3\n"), true, null, token).ConfigureAwait(false);
                        SdkSuites.AssertEqual(11L, written.SizeBytes, "size after two writes");
                        FileReadResult part = (await ws.ReadFileAsync(container, file.ObjectId, 7, 100, token).ConfigureAwait(false))!;
                        SdkSuites.AssertEqual("1,3\n", Encoding.UTF8.GetString(part.Data), "a range");
                        SdkSuites.Assert(part.Eof, "eof");

                        FileObject root = (await ws.ReadFileObjectAsync(container, PepperXRestClient.RootFolderId, token).ConfigureAwait(false))!;
                        SdkSuites.AssertEqual(FileKindEnum.Directory, root.Kind, "the root folder");

                        for (int i = 0; i < 3; i++)
                        {
                            await ws.CreateEntryAsync(container, folder.ObjectId, new FileEntryCreateRequest { Name = "n" + i, Kind = FileKindEnum.File }, token).ConfigureAwait(false);
                        }
                        List<string> names = new List<string>();
                        await foreach (FileEntry entry in ws.AllEntriesAsync(container, folder.ObjectId, new FileEntryQuery { MaxResults = 2 }, token).ConfigureAwait(false)) names.Add(entry.Name);
                        SdkSuites.AssertEqual(4, names.Count, "every entry across pages");

                        await ws.RenamePathAsync(container, "reports", "archive", false, token).ConfigureAwait(false);
                        FileReadResult moved = (await ws.ReadFileByPathAsync(container, "archive/2026/q1.csv", 0, 100, token).ConfigureAwait(false))!;
                        SdkSuites.AssertEqual("id,qty\n1,3\n", Encoding.UTF8.GetString(moved.Data), "read at the new path");

                        await ExpectAsync<IsADirectoryException>(() => ws.ReadFileAsync(container, folder.ObjectId, 0, 10, token), "a folder read").ConfigureAwait(false);
                        SdkSuites.Assert(await ws.RemoveEntryAsync(container, folder.ObjectId, "q1.csv", FileKindEnum.File, token).ConfigureAwait(false), "removed");
                        SdkSuites.Assert(await ws.ReadFileObjectAsync(container, file.ObjectId, token).ConfigureAwait(false) == null, "null when gone");
                    }
                }
                finally
                {
                    await rest.DeleteContainerAsync(container, true, CancellationToken.None).ConfigureAwait(false);
                }
            }
        }

        private static async Task LiveTreeAsync(CancellationToken token)
        {
            using (PepperXRestClient client = SdkSuites.Rest(TimeSpan.FromSeconds(60)))
            {
                string container = SdkSuites.NewContainerName();
                await client.CreateContainerAsync(container, null, token).ConfigureAwait(false);
                try
                {
                    FileObject folder = await client.CreateDirectoriesAsync(container, "reports/2026", token).ConfigureAwait(false);
                    SdkSuites.AssertEqual(FileKindEnum.Directory, folder.Kind, "a folder");
                    FileObject again = await client.CreateDirectoriesAsync(container, "reports/2026", token).ConfigureAwait(false);
                    SdkSuites.AssertEqual(folder.ObjectId, again.ObjectId, "mkdir -p twice is the same folder");

                    FileEntry file = await client.CreateEntryAsync(container, folder.ObjectId, new FileEntryCreateRequest { Name = "q1.csv", Kind = FileKindEnum.File }, token).ConfigureAwait(false);
                    await ExpectAsync<AlreadyExistsException>(() => client.CreateEntryAsync(container, folder.ObjectId, new FileEntryCreateRequest { Name = "q1.csv" }, token), "exclusive create").ConfigureAwait(false);

                    await client.WriteFileAsync(container, file.ObjectId, 0, Encoding.UTF8.GetBytes("id,sku,qty\n"), true, null, token).ConfigureAwait(false);
                    await client.WriteFileAsync(container, file.ObjectId, 11, Encoding.UTF8.GetBytes("1,A-100,3\n"), false, null, token).ConfigureAwait(false);
                    FileCommitResponse commit = await client.CommitFileAsync(container, file.ObjectId, token).ConfigureAwait(false);
                    SdkSuites.Assert(commit.Committed, "committed");
                    FileReadResult part = (await client.ReadFileAsync(container, file.ObjectId, 11, 9, token).ConfigureAwait(false))!;
                    SdkSuites.AssertEqual("1,A-100,3", Encoding.UTF8.GetString(part.Data), "a range");
                    FileReadResult end = (await client.ReadFileAsync(container, file.ObjectId, 100, 10, token).ConfigureAwait(false))!;
                    SdkSuites.Assert(end.Eof && end.Data.Length == 0, "past the end");

                    using (Stream stream = (await client.OpenFileAsync(container, file.ObjectId, token).ConfigureAwait(false))!)
                    using (StreamReader reader = new StreamReader(stream))
                    {
                        SdkSuites.AssertEqual("id,sku,qty\n1,A-100,3\n", await reader.ReadToEndAsync(token).ConfigureAwait(false), "the stream");
                    }

                    FileObject truncated = await client.UpdateFileAttributesAsync(container, file.ObjectId, new FileAttributesUpdate { SizeBytes = 11, Mode = "0600" }, null, token).ConfigureAwait(false);
                    SdkSuites.AssertEqual(11L, truncated.SizeBytes, "truncated");
                    SdkSuites.AssertEqual("0600", truncated.FileAttributes!.Mode, "mode");

                    for (int i = 0; i < 4; i++)
                    {
                        await client.CreateEntryAsync(container, folder.ObjectId, new FileEntryCreateRequest { Name = "n" + i, Kind = FileKindEnum.File }, token).ConfigureAwait(false);
                    }
                    List<string> names = new List<string>();
                    await foreach (FileEntry entry in client.AllEntriesAsync(container, folder.ObjectId, new FileEntryQuery { MaxResults = 2 }, token).ConfigureAwait(false)) names.Add(entry.Name);
                    SdkSuites.AssertEqual(5, names.Count, "every entry across pages");

                    FileRenameResult renamed = await client.RenamePathAsync(container, "reports", "archive", false, token).ConfigureAwait(false);
                    SdkSuites.AssertEqual("archive", renamed.Path, "renamed");
                    FileResolution moved = (await client.ResolvePathAsync(container, "archive/2026/q1.csv", false, token).ConfigureAwait(false))!;
                    SdkSuites.AssertEqual(file.ObjectId, moved.Object.ObjectId, "the same object at the new path");
                    SdkSuites.Assert(await client.ResolvePathAsync(container, "reports/2026/q1.csv", false, token).ConfigureAwait(false) == null, "the old path is gone");

                    FileWriteResult byPath = await client.WriteFileByPathAsync(container, "notes/a.txt", Encoding.UTF8.GetBytes("hello"), true, token).ConfigureAwait(false);
                    SdkSuites.AssertEqual(5L, byPath.SizeBytes, "write by path");
                    await client.WriteFileByPathAsync(container, "notes/a.txt", Encoding.UTF8.GetBytes("hi"), false, token).ConfigureAwait(false);
                    FileReadResult small = (await client.ReadFileByPathAsync(container, "notes/a.txt", 0, 100, token).ConfigureAwait(false))!;
                    SdkSuites.AssertEqual("hi", Encoding.UTF8.GetString(small.Data), "replaced and truncated");

                    PepperXException notEmpty = await ExpectAsync<PepperXException>(() => client.RemoveEntryAsync(container, PepperXRestClient.RootFolderId, "archive", null, token), "not empty").ConfigureAwait(false);
                    SdkSuites.AssertEqual(ApiErrorEnum.NotEmpty, notEmpty.ErrorType, "NotEmpty");
                    SdkSuites.Assert(await client.RemoveEntryAsync(container, folder.ObjectId, "n0", FileKindEnum.File, token).ConfigureAwait(false), "removed");
                    SdkSuites.Assert(!await client.RemoveEntryAsync(container, folder.ObjectId, "n0", null, token).ConfigureAwait(false), "false when gone");

                    using (Stream body = await client.OpenZipAsync(container, new[] { new FileEntryReference("notes") }, token).ConfigureAwait(false))
                    using (MemoryStream zip = new MemoryStream())
                    {
                        await body.CopyToAsync(zip, token).ConfigureAwait(false);
                        using (System.IO.Compression.ZipArchive archive = new System.IO.Compression.ZipArchive(zip))
                            SdkSuites.AssertEqual("notes/|notes/a.txt", String.Join("|", archive.Entries.Select(e => e.FullName)), "a folder as an archive");
                    }
                    FileDeleteStatus deleted = await client.DeleteFilesAsync(container, new[] { new FileEntryReference("archive"), new FileEntryReference("none") }, token).ConfigureAwait(false);
                    deleted = await client.WaitForFileDeleteAsync(container, deleted.JobId, TimeSpan.FromMinutes(1), null, null, token).ConfigureAwait(false);
                    SdkSuites.AssertEqual(JobStateEnum.Completed, deleted.State, "a delete that has ended");
                    SdkSuites.AssertEqual(ApiErrorEnum.NotFound, deleted.Failures[0].Error, "what was not there");
                    SdkSuites.Assert(await client.ResolvePathAsync(container, "archive", false, token).ConfigureAwait(false) == null, "a folder with everything in it");
                }
                finally
                {
                    await client.DeleteContainerAsync(container, true, CancellationToken.None).ConfigureAwait(false);
                }
            }
        }

        #endregion
    }
}
