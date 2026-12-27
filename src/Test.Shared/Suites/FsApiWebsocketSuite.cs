namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Net.WebSockets;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;

    /// <summary>
    /// T-FSWS-01 to T-FSWS-06 (archive/FILE_PROTOCOLS_PLAN.md FP6.6): the filesystem operations over WebSockets, in
    /// <c>WsOperationEnum</c>, answer the REST bodies: resolve, attributes, listing pages, create, delete, rename, link,
    /// byte reads and writes in <c>DataBase64</c>, commit, and the errors with their codes. Durable and Memory.
    /// </summary>
    public static class FsApiWebsocketSuite
    {
        #region Public-Members

        /// <summary>
        /// Suite identifier.
        /// </summary>
        public const string SuiteId = "FsApiWebsocket";

        /// <summary>
        /// Cases skipped in Memory mode, with the reason.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> MemorySkips = new Dictionary<string, string>(StringComparer.Ordinal);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite (Durable; retarget for Memory).
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case("T-FSWS-01", "FileEntryCreate, FileResolve, FileObjectRead, and FileEntryList pages", async (ws, c, ct) =>
                {
                    JsonElement made = await CallAsync(ws, "FileEntryCreate", c, "{\"ObjectId\":\"root\",\"Path\":\"a/b\",\"Kind\":\"Directory\",\"CreateParents\":true}", ct);
                    Expect(made, 201, "mkdir -p");
                    long folder = made.GetProperty("Result").GetProperty("ObjectId").GetInt64();
                    for (int i = 0; i < 5; i++) Expect(await CallAsync(ws, "FileEntryCreate", c, "{\"ObjectId\":" + folder + ",\"Name\":\"f" + i + "\",\"Kind\":\"File\"}", ct), 201, "create f" + i);
                    JsonElement resolved = await CallAsync(ws, "FileResolve", c, "{\"Path\":\"a/b/f3\"}", ct);
                    Expect(resolved, 200, "resolve");
                    Check.Equal(folder, resolved.GetProperty("Result").GetProperty("ParentId").GetInt64(), "parent");
                    long file = resolved.GetProperty("Result").GetProperty("Object").GetProperty("ObjectId").GetInt64();
                    JsonElement stat = await CallAsync(ws, "FileObjectRead", c, "{\"ObjectId\":" + file + "}", ct);
                    Expect(stat, 200, "stat");
                    Check.Equal("File", stat.GetProperty("Result").GetProperty("Kind").GetString(), "kind");

                    List<string> names = new List<string>();
                    string? token = null;
                    int pages = 0;
                    do
                    {
                        string body = "{\"ObjectId\":" + folder + ",\"MaxResults\":2" + (token != null ? ",\"ContinuationToken\":\"" + token + "\"" : "") + "}";
                        JsonElement page = await CallAsync(ws, "FileEntryList", c, body, ct);
                        Expect(page, 200, "page " + pages);
                        foreach (JsonElement e in page.GetProperty("Result").GetProperty("Objects").EnumerateArray()) names.Add(e.GetProperty("Name").GetString()!);
                        token = page.GetProperty("Result").TryGetProperty("ContinuationToken", out JsonElement t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                        pages++;
                    }
                    while (token != null);
                    Check.Equal(3, pages, "three pages of two");
                    Check.Equal(5, names.Count, "every name");
                }),

                Case("T-FSWS-02", "FileDataWrite unstable with DataBase64, FileCommit, FileDataRead answers the bytes and Eof", async (ws, c, ct) =>
                {
                    long id = (await CallAsync(ws, "FileEntryCreate", c, "{\"ObjectId\":\"root\",\"Name\":\"d.bin\",\"Kind\":\"File\"}", ct)).GetProperty("Result").GetProperty("ObjectId").GetInt64();
                    string data = Convert.ToBase64String(Encoding.ASCII.GetBytes("hello world"));
                    JsonElement w = await CallAsync(ws, "FileDataWrite", c, "{\"ObjectId\":" + id + ",\"Offset\":0,\"Stable\":false}", ct, data);
                    Expect(w, 200, "write");
                    Check.False(w.GetProperty("Result").GetProperty("Committed").GetBoolean(), "buffered");
                    Expect(await CallAsync(ws, "FileCommit", c, "{\"ObjectId\":" + id + "}", ct), 200, "commit");
                    JsonElement r = await CallAsync(ws, "FileDataRead", c, "{\"ObjectId\":" + id + ",\"Offset\":6,\"Count\":100}", ct);
                    Expect(r, 200, "read");
                    Check.Equal("world", Encoding.ASCII.GetString(Convert.FromBase64String(r.GetProperty("DataBase64").GetString()!)), "bytes");
                    Check.True(r.GetProperty("Result").GetProperty("Eof").GetBoolean(), "eof");
                    Check.Equal(5, r.GetProperty("Result").GetProperty("BytesRead").GetInt32(), "bytes read");
                    Check.False(r.GetProperty("Result").TryGetProperty("Data", out JsonElement _), "no Data field in Result");
                }),

                Case("T-FSWS-03", "FileAttributesUpdate truncates and changes mode; IfMatch refuses a stale ETag", async (ws, c, ct) =>
                {
                    long id = (await CallAsync(ws, "FileEntryCreate", c, "{\"ObjectId\":\"root\",\"Name\":\"t\",\"Kind\":\"File\"}", ct)).GetProperty("Result").GetProperty("ObjectId").GetInt64();
                    Expect(await CallAsync(ws, "FileDataWrite", c, "{\"ObjectId\":" + id + ",\"Offset\":0}", ct, Convert.ToBase64String(new byte[10])), 200, "write");
                    JsonElement u = await CallAsync(ws, "FileAttributesUpdate", c, "{\"ObjectId\":" + id + ",\"SizeBytes\":3,\"Mode\":\"0600\"}", ct);
                    Expect(u, 200, "update");
                    Check.Equal(3L, u.GetProperty("Result").GetProperty("SizeBytes").GetInt64(), "size");
                    Check.Equal("0600", u.GetProperty("Result").GetProperty("FileAttributes").GetProperty("Mode").GetString(), "mode");
                    ExpectError(await CallAsync(ws, "FileAttributesUpdate", c, "{\"ObjectId\":" + id + ",\"IfMatch\":\"\\\"stale\\\"\",\"Mode\":\"0644\"}", ct), 412, "PreconditionFailed", "stale etag");
                    ExpectError(await CallAsync(ws, "FileAttributesUpdate", c, "{\"ObjectId\":" + id + ",\"Bogus\":1}", ct), 400, "BadRequest", "unknown field");
                }),

                Case("T-FSWS-04", "FileRename moves a folder; FileEntryDelete refuses a full folder and removes a file", async (ws, c, ct) =>
                {
                    Expect(await CallAsync(ws, "FileEntryCreate", c, "{\"ObjectId\":\"root\",\"Path\":\"x/y.txt\",\"Kind\":\"File\",\"CreateParents\":true}", ct), 201, "create");
                    JsonElement moved = await CallAsync(ws, "FileRename", c, "{\"SourcePath\":\"x\",\"TargetPath\":\"z\"}", ct);
                    Expect(moved, 200, "rename");
                    Check.Equal("z", moved.GetProperty("Result").GetProperty("Path").GetString(), "path");
                    ExpectError(await CallAsync(ws, "FileRename", c, "{\"SourcePath\":\"z\",\"TargetPath\":\"z/inner\"}", ct), 409, "RenameCycle", "cycle");
                    ExpectError(await CallAsync(ws, "FileEntryDelete", c, "{\"ObjectId\":\"root\",\"Name\":\"z\"}", ct), 409, "NotEmpty", "not empty");
                    long z = moved.GetProperty("Result").GetProperty("ObjectId").GetInt64();
                    Expect(await CallAsync(ws, "FileEntryDelete", c, "{\"ObjectId\":" + z + ",\"Name\":\"y.txt\",\"ExpectKind\":\"File\"}", ct), 204, "remove");
                    ExpectError(await CallAsync(ws, "FileResolve", c, "{\"Path\":\"z/y.txt\"}", ct), 404, "NotFound", "gone");
                }),

                Case("T-FSWS-05", "FileLink gives a file a second name", async (ws, c, ct) =>
                {
                    long id = (await CallAsync(ws, "FileEntryCreate", c, "{\"ObjectId\":\"root\",\"Name\":\"one\",\"Kind\":\"File\"}", ct)).GetProperty("Result").GetProperty("ObjectId").GetInt64();
                    JsonElement link = await CallAsync(ws, "FileLink", c, "{\"ObjectId\":" + id + ",\"TargetPath\":\"two\"}", ct);
                    Expect(link, 201, "link");
                    Check.Equal(2, link.GetProperty("Result").GetProperty("Attributes").GetProperty("LinkCount").GetInt32(), "link count");
                }),

                Case("T-FSWS-06", "Malformed envelopes: no container, no ObjectId, bad base64, stale ID", async (ws, c, ct) =>
                {
                    ExpectError(await CallAsync(ws, "FileObjectRead", null, "{\"ObjectId\":1}", ct), 400, "BadRequest", "no container");
                    ExpectError(await CallAsync(ws, "FileObjectRead", c, "{}", ct), 400, "BadRequest", "no object id");
                    ExpectError(await CallAsync(ws, "FileObjectRead", c, "{\"ObjectId\":999999999}", ct), 404, "StaleObject", "stale");
                    long id = (await CallAsync(ws, "FileEntryCreate", c, "{\"ObjectId\":\"root\",\"Name\":\"b\",\"Kind\":\"File\"}", ct)).GetProperty("Result").GetProperty("ObjectId").GetInt64();
                    ExpectError(await CallAsync(ws, "FileDataWrite", c, "{\"ObjectId\":" + id + ",\"Offset\":0}", ct, "***"), 400, "BadRequest", "bad base64");
                    ExpectError(await CallAsync(ws, "FileDataWrite", c, "{\"ObjectId\":" + id + "}", ct, "AA=="), 400, "BadRequest", "no offset");
                }),

                Case("T-FSWS-07", "FileDelete deletes a folder with everything in it; FileDeleteRead and FileDeleteCancel answer its status (FP28)", async (ws, c, ct) =>
                {
                    foreach (string path in new string[] { "x/a", "x/y/b", "keep" }) Expect(await CallAsync(ws, "FileEntryCreate", c, "{\"ObjectId\":\"root\",\"Path\":\"" + path + "\",\"Kind\":\"File\",\"CreateParents\":true}", ct), 201, "create");
                    JsonElement deleted = await CallAsync(ws, "FileDelete", c, "{\"Entries\":[{\"Path\":\"x\"},{\"Path\":\"missing\"}]}", ct);
                    Expect(deleted, 200, "delete");
                    JsonElement status = deleted.GetProperty("Result");
                    Check.Equal("Completed", status.GetProperty("State").GetString(), "state");
                    Check.Equal(4L, status.GetProperty("Deleted").GetInt64(), "two files and two folders");
                    Check.Equal("NotFound", status.GetProperty("Failures")[0].GetProperty("Error").GetString(), "the one that is not there");
                    ExpectError(await CallAsync(ws, "FileResolve", c, "{\"Path\":\"x\"}", ct), 404, "NotFound", "gone");
                    Expect(await CallAsync(ws, "FileResolve", c, "{\"Path\":\"keep\"}", ct), 200, "the rest stays");
                    string job = "{\"JobId\":\"" + status.GetProperty("JobId").GetString() + "\"}";
                    foreach (string operation in new string[] { "FileDeleteRead", "FileDeleteCancel" })
                    {
                        JsonElement read = await CallAsync(ws, operation, c, job, ct);
                        Expect(read, 200, operation);
                        Check.Equal(4L, read.GetProperty("Result").GetProperty("Deleted").GetInt64(), operation);
                        ExpectError(await CallAsync(ws, operation, c, "{}", ct), 400, "BadRequest", "no JobId");
                        ExpectError(await CallAsync(ws, operation, c, "{\"JobId\":\"job_none\"}", ct), 404, "NotFound", "no such delete");
                    }
                    ExpectError(await CallAsync(ws, "FileDelete", c, "{\"Entries\":[]}", ct), 400, "BadRequest", "nothing to delete");
                })
            };

            return new TestSuiteDescriptor(SuiteId, "Node filesystem API over WebSockets (FP6.6)", cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, Func<ClientWebSocket, string, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(SuiteId, id, id + " " + name, async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                FsApiClient fs = await FsApiClient.CreateAsync(server.Client, null, ct).ConfigureAwait(false);
                using (ClientWebSocket ws = new ClientWebSocket())
                {
                    await ws.ConnectAsync(new Uri("ws://127.0.0.1:" + server.WsPort + "/"), ct).ConfigureAwait(false);
                    await body(ws, fs.Container, ct).ConfigureAwait(false);
                }
            });
        }

        private static async Task<JsonElement> CallAsync(ClientWebSocket ws, string operation, string? container, string body, CancellationToken ct, string? dataBase64 = null)
        {
            JsonObject envelope = new JsonObject
            {
                ["RequestId"] = Guid.NewGuid().ToString("N"),
                ["Operation"] = operation,
                ["Body"] = JsonNode.Parse(body)
            };
            if (container != null) envelope["Container"] = container;
            if (dataBase64 != null) envelope["DataBase64"] = dataBase64;
            return await AnalyticsTestApi.WsCallAsync(ws, envelope.ToJsonString(), ct).ConfigureAwait(false);
        }

        private static void Expect(JsonElement response, int status, string what)
        {
            int actual = response.GetProperty("StatusCode").GetInt32();
            if (actual != status) throw new InvalidOperationException(what + ": expected " + status + ", got " + actual + ": " + response.GetRawText());
        }

        private static void ExpectError(JsonElement response, int status, string error, string what)
        {
            Expect(response, status, what);
            string actual = response.GetProperty("Error").GetProperty("Error").GetString() ?? String.Empty;
            if (!String.Equals(actual, error, StringComparison.Ordinal)) throw new InvalidOperationException(what + ": expected " + error + ", got " + actual + ": " + response.GetRawText());
        }

        #endregion
    }
}
