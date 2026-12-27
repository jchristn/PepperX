namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Net.WebSockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.Runtime;
    using Amazon.S3;
    using Amazon.S3.Model;
    using Npgsql;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;
    using PepperX.Core;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.FileState;
    using Test.Shared.Suites.EngineContract;
    using Touchstone.Core;

    /// <summary>
    /// T-FSSHARE-01 to T-FSSHARE-08 (archive/FILE_PROTOCOLS_PLAN.md FP6.8): the object routes, S3, RESP, the command interface, WebSockets, and MCP keep to
    /// the share modes of files that NFS and SMB clients have open, whichever server holds the open, and a request about a file nobody has
    /// open costs no database round trip more. Runs in Durable and Memory mode.
    /// </summary>
    public static class FsShareModesSuite
    {
        #region Public-Members

        /// <summary>
        /// Suite identifier.
        /// </summary>
        public const string SuiteId = "FsShareModes";

        /// <summary>
        /// Cases skipped in Memory mode, with the reason.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> MemorySkips = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "T-FSSHARE-08", "Memory mode has no database to make round trips to" },
            { "T-FSSHARE-09", "Memory mode has one controller, and its state ends with it: no open is held for a dead one" }
        };

        #endregion

        #region Private-Members

        private const string _SmbInstance = "fsshare-smb";
        private const string _Conflict = "ShareModeConflict";
        private const string _RespError = "-ERR ";
        private const string _StateTokenHeader = "x-pepperx-state-token";
        private const uint _ReadData = 0x1;
        private const int _Runs = 5;
        private const int _MostRuns = 25;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite (Durable; retarget for Memory).
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(SuiteId, "Share modes for the object protocols (FP6.8)", new List<TestCaseDescriptor>
            {
                Case("T-FSSHARE-01", "The object routes refuse what an open does not share, except to its own client", ObjectRoutesAsync),
                Case("T-FSSHARE-02", "S3 refuses to write, copy over, or delete a file whose open shares reads only", S3Async),
                Case("T-FSSHARE-03", "RESP refuses commands that read, change, move, or delete the value, and no others", RespAsync),
                Case("T-FSSHARE-04", "The command interface, transactions, WebSockets, and MCP refuse", OtherInterfacesAsync),
                Case("T-FSSHARE-05", "Opens held for a Warden server's NFS and SMB clients refuse, and their own client is let through", WardenAsync),
                Case("T-FSSHARE-06", "An open behind another client's delegation refuses", BehindDelegationAsync),
                Case("T-FSSHARE-07", "An open refuses until it is closed, on its own object only", ClosedAsync),
                DurableNodePair.Case(SuiteId, "T-FSSHARE-08", "T-FSSHARE-08 Checking share modes adds no round trip", RoundTripsAsync),
                Case("T-FSSHARE-10", "A delete of several leaves an open file, also under its other name, and an archive leaves it out; its own client is let through (FP28)", BatchAsync),
                Case("T-FSSHARE-09", "An open refuses while its client may only have lost its controller, and no longer", ClientLapsesBeforeNodeAsync)
            });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, Func<FsApiClient, RestTestServer, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(SuiteId, id, id + " " + name, async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                FsApiClient fs = await FsApiClient.CreateAsync(server.Client, null, ct).ConfigureAwait(false);
                await body(fs, server, ct).ConfigureAwait(false);
            });
        }

        private static async Task ObjectRoutesAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            long id = await NewFileAsync(fs, "held", "data", ct).ConfigureAwait(false);
            string holder = await ClientAsync(fs, ct).ConfigureAwait(false);
            string other = await ClientAsync(fs, ct).ConfigureAwait(false);
            string open = await OpenAsync(fs, id, holder, "Both", "Both", ct).ConfigureAwait(false);

            FsApiReply refused = (await ObjectAsync(fs, HttpMethod.Get, "held", null, null, ct).ConfigureAwait(false)).ExpectError(409, _Conflict, "read");
            Check.Equal(holder, refused.Json.GetProperty("Context").GetProperty("Holder").GetString(), "the holder");
            (await ObjectAsync(fs, HttpMethod.Put, "held", "new", null, ct).ConfigureAwait(false)).ExpectError(409, _Conflict, "write");
            (await ObjectAsync(fs, HttpMethod.Put, "held", "new", other, ct).ConfigureAwait(false)).ExpectError(409, _Conflict, "another client's write");
            (await ObjectAsync(fs, HttpMethod.Head, "held", null, null, ct).ConfigureAwait(false)).Expect(200, "whether it exists");
            using (StringContent body = new StringContent("{\"Labels\":[\"seen\"]}", Encoding.UTF8, "application/json"))
            using (HttpResponseMessage labels = await fs.Http.PutAsync("/v1.0/containers/" + fs.Container + "/object/metadata?key=held", body, ct).ConfigureAwait(false))
                Check.Equal(200, (int)labels.StatusCode, "metadata is not data");

            Check.Equal("data", (await ObjectAsync(fs, HttpMethod.Get, "held", null, holder, ct).ConfigureAwait(false)).Expect(200, "the holder reads").Body, "its content");
            (await ObjectAsync(fs, HttpMethod.Put, "held", "mine", holder, ct).ConfigureAwait(false)).Expect(201, "the holder writes");
            Check.Equal("mine", (await ObjectAsync(fs, HttpMethod.Get, "held", null, Constants.FileClientEnforced, ct).ConfigureAwait(false)).Expect(200, "a caller that checks itself").Body, "the holder's write");
            // NFS share reservations cover reading and writing only (RFC 8881 9.7).
            (await CloseAsync(fs, open, ct).ConfigureAwait(false)).Expect(204, "close");
            (await ObjectAsync(fs, HttpMethod.Put, "held", "last", null, ct).ConfigureAwait(false)).Expect(201, "write after the close");
            Check.Equal("last", (await ObjectAsync(fs, HttpMethod.Get, "held", null, null, ct).ConfigureAwait(false)).Expect(200, "read after the close").Body, "content");
        }

        private static async Task S3Async(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            long id = await NewFileAsync(fs, "office.docx", "data", ct).ConfigureAwait(false);
            await NewFileAsync(fs, "source", "copy", ct).ConfigureAwait(false);
            IClusterCifsStateStore smb = server.Server.FileState!.Smb;
            string instance = _SmbInstance + "-" + Guid.NewGuid().ToString("N");
            await smb.RegisterInstanceAsync(instance, TimeSpan.FromMinutes(5), new FsTestBreakHandler(instance), ct).ConfigureAwait(false);
            using (AmazonS3Client s3 = S3(server))
            {
                try
                {
                    OpenCifsSharedFileKey key = new OpenCifsSharedFileKey(await ContainerIdAsync(fs, ct).ConfigureAwait(false), (ulong)id);
                    OpenCifsSharedFileState state = await smb.GetFileStateAsync(key, ct).ConfigureAwait(false);
                    OpenCifsSharedOpen reader = Open(instance, 1);
                    Check.True(await smb.TryReplaceFileStateAsync(state, state.WithOpen(reader), ct).ConfigureAwait(false), "an open that shares reads");

                    using (GetObjectResponse read = await s3.GetObjectAsync(fs.Container, "office.docx", ct).ConfigureAwait(false))
                    using (StreamReader text = new StreamReader(read.ResponseStream)) Check.Equal("data", await text.ReadToEndAsync(ct).ConfigureAwait(false), "reads are shared");
                    await RefusedAsync("put", () => s3.PutObjectAsync(new PutObjectRequest { BucketName = fs.Container, Key = "office.docx", ContentBody = "x" }, ct)).ConfigureAwait(false);
                    await RefusedAsync("copy over", () => s3.CopyObjectAsync(fs.Container, "source", fs.Container, "office.docx", ct)).ConfigureAwait(false);
                    await RefusedAsync("delete", () => s3.DeleteObjectAsync(fs.Container, "office.docx", ct)).ConfigureAwait(false);
                    DeleteObjectsRequest many = new DeleteObjectsRequest { BucketName = fs.Container, Objects = new List<KeyVersion> { new KeyVersion { Key = "office.docx" }, new KeyVersion { Key = "source" } } };
                    try
                    {
                        await s3.DeleteObjectsAsync(many, ct).ConfigureAwait(false);
                        Check.True(false, "the batch delete reports the refused key");
                    }
                    catch (DeleteObjectsException partly)
                    {
                        Check.Equal(1, partly.Response.DeleteErrors.Count, "one refused");
                        Check.Equal("office.docx", partly.Response.DeleteErrors[0].Key, "the open file");
                        Check.Equal("OperationAborted", partly.Response.DeleteErrors[0].Code, "its code");
                    }
                    Check.Equal("data", (await ObjectAsync(fs, HttpMethod.Get, "office.docx", null, null, ct).ConfigureAwait(false)).Expect(200, "read").Body, "nothing changed");
                }
                finally
                {
                    await smb.UnregisterInstanceAsync(instance, ct).ConfigureAwait(false);
                }
                await s3.PutObjectAsync(new PutObjectRequest { BucketName = fs.Container, Key = "office.docx", ContentBody = "after" }, ct).ConfigureAwait(false);
                await s3.DeleteObjectAsync(fs.Container, "office.docx", ct).ConfigureAwait(false);
            }
        }

        private static async Task RefusedAsync(string what, Func<Task> call)
        {
            AmazonS3Exception? error = null;
            try
            {
                await call().ConfigureAwait(false);
            }
            catch (AmazonS3Exception ex)
            {
                error = ex;
            }
            Check.NotNull(error, what + " is refused");
            Check.Equal(409, (int)error!.StatusCode, what + ": status");
            Check.Equal("OperationAborted", error.ErrorCode, what + ": code");
        }

        private static async Task RespAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            using (RawResp resp = await AnalyticsTestApi.RespAsync(server, ct).ConfigureAwait(false))
            {
                Check.Equal("+OK\r\n", await resp.CommandAsync("PEPPERX.SELECT", fs.Container).ConfigureAwait(false), "use the container");
                foreach (string line in new string[] { "SET text abc", "SET free 1", "SADD set a", "RPUSH list a b" })
                    Check.False((await resp.CommandAsync(line.Split(' ')).ConfigureAwait(false)).StartsWith('-'), line);
                string holder = await ClientAsync(fs, ct).ConfigureAwait(false);
                List<string> opens = new List<string>();
                foreach (string key in new string[] { "text" }) opens.Add(await OpenAsync(fs, await IdAsync(fs, key, ct).ConfigureAwait(false), holder, "Read", "Both", ct).ConfigureAwait(false));

                string[] refused = new string[]
                {
                    "GET text", "MGET free text", "GETRANGE text 0 1", "SET text x", "APPEND text x", "SETRANGE text 0 x", "MSET free 2 text x", "COPY text copy", "COPY free text REPLACE",
                    "GETEX text EX 1000", "GETSET text x", "BITOP NOT free text", "BITOP NOT bits text", "DUMP text", "SDIFFSTORE text set", "SORT list ALPHA STORE text"
                };
                foreach (string line in refused)
                {
                    string reply = await resp.CommandAsync(line.Split(' ')).ConfigureAwait(false);
                    Check.True(reply.StartsWith(_RespError, StringComparison.Ordinal) && reply.Contains("is open by", StringComparison.Ordinal), line + " is refused: " + reply.Trim());
                }
                foreach (string line in new string[] { "EXISTS text", "TYPE text", "TTL text", "EXPIRE text 1000", "PERSIST text", "GET free", "SET free 3", "HGET none f", "SMEMBERS set", "LRANGE list 0 -1" })
                {
                    string reply = await resp.CommandAsync(line.Split(' ')).ConfigureAwait(false);
                    Check.False(reply.StartsWith('-'), line + " is not: " + reply.Trim());
                }

                Check.Equal("+OK\r\n", await resp.CommandAsync("MULTI").ConfigureAwait(false), "MULTI");
                await resp.CommandAsync("SET", "free", "4").ConfigureAwait(false);
                await resp.CommandAsync("SET", "text", "x").ConfigureAwait(false);
                string exec = await resp.CommandAsync("EXEC").ConfigureAwait(false);
                Check.True(exec.StartsWith("*2\r\n+OK\r\n" + _RespError, StringComparison.Ordinal), "only the refused command of a batch fails: " + exec);
                string script = await resp.CommandAsync("EVAL", "redis.call('SET', KEYS[1], '5'); return redis.pcall('SET', KEYS[2], 'x')", "2", "free", "text").ConfigureAwait(false);
                Check.True(script.StartsWith(_RespError, StringComparison.Ordinal) && script.Contains("is open by", StringComparison.Ordinal), "a script's command: " + script);
                Check.Equal("$1\r\n5\r\n", await resp.CommandAsync("GET", "free").ConfigureAwait(false), "what the script wrote before stands");

                foreach (string open in opens) (await CloseAsync(fs, open, ct).ConfigureAwait(false)).Expect(204, "close");
                Check.Equal("$3\r\nabc\r\n", await resp.CommandAsync("GET", "text").ConfigureAwait(false), "nothing changed");
                Check.Equal("+OK\r\n", await resp.CommandAsync("SET", "text", "after").ConfigureAwait(false), "written after the close");
                Check.Equal(":2\r\n", await resp.CommandAsync("DEL", "text", "free").ConfigureAwait(false), "deleted after the close");
            }
        }

        private static async Task OtherInterfacesAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            long id = await NewFileAsync(fs, "held", "data", ct).ConfigureAwait(false);
            string holder = await ClientAsync(fs, ct).ConfigureAwait(false);
            string open = await OpenAsync(fs, id, holder, "Read", "Both", ct).ConfigureAwait(false);

            FsApiReply command = (await JsonAsync(fs, "/command", "{\"Command\":\"APPEND\",\"Key\":\"held\",\"Arguments\":[\"x\"]}", null, ct).ConfigureAwait(false)).ExpectError(400, "CommandError", "command");
            Check.True(command.Body.Contains("is open by", StringComparison.Ordinal), "says why: " + command.Body);
            (await JsonAsync(fs, "/command", "{\"Command\":\"GET\",\"Key\":\"held\"}", holder, ct).ConfigureAwait(false)).Expect(200, "the holder's command");
            FsApiReply batch = (await JsonAsync(fs, "/transaction", "{\"Commands\":[{\"Command\":\"SET\",\"Key\":\"free\",\"Arguments\":[\"1\"]},{\"Command\":\"GET\",\"Key\":\"held\"}]}", null, ct).ConfigureAwait(false)).Expect(200, "transaction");
            Check.True(batch.Json.GetProperty("Replies")[1].GetRawText().Contains("is open by", StringComparison.Ordinal), "the refused entry: " + batch.Body);

            using (ClientWebSocket ws = await AnalyticsTestApi.WebsocketAsync(server, ct).ConfigureAwait(false))
            {
                JsonElement read = await AnalyticsTestApi.WsCallAsync(ws, "{\"RequestId\":\"r\",\"Operation\":\"ObjectRead\",\"Container\":\"" + fs.Container + "\",\"Key\":\"held\"}", ct).ConfigureAwait(false);
                Check.True(read.GetRawText().Contains(_Conflict, StringComparison.Ordinal), "WebSocket read: " + read.GetRawText());
                JsonElement delete = await AnalyticsTestApi.WsCallAsync(ws, "{\"RequestId\":\"w\",\"Operation\":\"ObjectWrite\",\"Container\":\"" + fs.Container + "\",\"Key\":\"held\",\"DataBase64\":\"eA==\"}", ct).ConfigureAwait(false);
                Check.True(delete.GetRawText().Contains(_Conflict, StringComparison.Ordinal), "WebSocket write: " + delete.GetRawText());
            }
            string mcp = await AnalyticsTestApi.McpHttpAsync(server, "pepperx_object_read", "{\"container\":\"" + fs.Container + "\",\"key\":\"held\"}", ct).ConfigureAwait(false);
            Check.True(mcp.Contains(_Conflict, StringComparison.Ordinal), "MCP read: " + mcp);
            mcp = await AnalyticsTestApi.McpHttpAsync(server, "pepperx_object_write", "{\"container\":\"" + fs.Container + "\",\"key\":\"held\",\"dataBase64\":\"eA==\"}", ct).ConfigureAwait(false);
            Check.True(mcp.Contains(_Conflict, StringComparison.Ordinal), "MCP write: " + mcp);

            (await CloseAsync(fs, open, ct).ConfigureAwait(false)).Expect(204, "close");
            Check.Equal("data", (await ObjectAsync(fs, HttpMethod.Get, "held", null, null, ct).ConfigureAwait(false)).Expect(200, "read").Body, "nothing changed");
        }

        private static async Task BatchAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            long id = await NewFileAsync(fs, "d/held", "data", ct).ConfigureAwait(false);
            await NewFileAsync(fs, "d/free", "data", ct).ConfigureAwait(false);
            await fs.NewFolderAsync("e", ct).ConfigureAwait(false);
            (await fs.PostAsync("/link", "{\"ObjectId\":" + id + ",\"TargetPath\":\"e/other\"}", ct).ConfigureAwait(false)).Expect(201, "link");
            // Only SMB opens can deny deletes (RFC 8881 9.7).
            IClusterCifsStateStore smb = server.Server.FileState!.Smb;
            string instance = _SmbInstance + "-" + Guid.NewGuid().ToString("N");
            await smb.RegisterInstanceAsync(instance, TimeSpan.FromMinutes(5), new FsTestBreakHandler(instance), ct).ConfigureAwait(false);
            OpenCifsSharedFileState state = await smb.GetFileStateAsync(new OpenCifsSharedFileKey(await ContainerIdAsync(fs, ct).ConfigureAwait(false), (ulong)id), ct).ConfigureAwait(false);
            OpenCifsSharedOpen open = Open(instance, 0);
            string holder = open.ClientGuid.ToString("N");
            Check.True(await smb.TryReplaceFileStateAsync(state, state.WithOpen(open), ct).ConfigureAwait(false), "an open that shares nothing");
            const string all = "{\"Entries\":[{\"Path\":\"d\"},{\"Path\":\"e\"}]}";

            FsApiReply zip = (await JsonAsync(fs, "/fs/zip", all, null, ct).ConfigureAwait(false)).Expect(200, "archive");
            Check.True(zip.Body.Contains("NOT INCLUDED.txt", StringComparison.Ordinal), "says what is left out");
            zip = (await JsonAsync(fs, "/fs/zip", all, holder, ct).ConfigureAwait(false)).Expect(200, "the holder's archive");
            Check.False(zip.Body.Contains("NOT INCLUDED.txt", StringComparison.Ordinal), "nothing left out");

            FsApiReply deleted = (await JsonAsync(fs, "/fs/delete", all, null, ct).ConfigureAwait(false)).Expect(200, "delete");
            Check.Equal(1L, deleted.Long("Deleted"), "the free file: " + deleted.Body);
            Check.Equal("d/held ShareModeConflict,e/other ShareModeConflict", String.Join(",", deleted.Json.GetProperty("Failures").EnumerateArray().Select(f => f.GetProperty("Path").GetString() + " " + f.GetProperty("Error").GetString()).OrderBy(f => f, StringComparer.Ordinal)), "both names of the open file");
            Check.Equal("data", (await ObjectAsync(fs, HttpMethod.Get, "d/held", null, holder, ct).ConfigureAwait(false)).Expect(200, "read").Body, "it stays");
            deleted = (await JsonAsync(fs, "/fs/delete", all, holder, ct).ConfigureAwait(false)).Expect(200, "the holder's delete");
            Check.Equal(4L, deleted.Long("Deleted"), "both names and folders: " + deleted.Body);
            Check.Equal(0L, deleted.Long("Failed"), "nothing left");
            await smb.UnregisterInstanceAsync(instance, ct).ConfigureAwait(false);
        }

        private static async Task WardenAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            long nfsFile = await NewFileAsync(fs, "over-nfs", "n", ct).ConfigureAwait(false);
            long smbFile = await NewFileAsync(fs, "over-smb", "s", ct).ConfigureAwait(false);
            string id = "warden-" + Guid.NewGuid().ToString("N");
            string client = id + "|laptop";
            string guid = Guid.NewGuid().ToString("N");
            string nfs = await RegisterAsync(fs, id, "Nfs", ct).ConfigureAwait(false);
            string smb = await RegisterAsync(fs, id, "Smb", ct).ConfigureAwait(false);

            await StateAsync(fs, id + "/nfs", new { Operation = "SetClient", ClientId = client, Identity = "warden:t1:laptop", ClientProtocol = "nfs4", ExpiresInMs = 600000 }, nfs, ct).ConfigureAwait(false);
            await StateAsync(fs, id + "/nfs", new { Operation = "AddOpen", Container = fs.Container, ObjectId = nfsFile, ClientId = client, OpenId = id + "|o1", OpenOwner = "laptop", Access = 3, Deny = 3, Sequence = 1 }, nfs, ct).ConfigureAwait(false);
            long version = (await StateAsync(fs, id + "/smb", new { Operation = "Read", Container = fs.Container, ObjectId = smbFile }, smb, ct).ConfigureAwait(false)).Long("Version");
            await StateAsync(fs, id + "/smb", new
            {
                Operation = "Replace",
                Container = fs.Container,
                ObjectId = smbFile,
                Version = version,
                Sequence = 1,
                Opens = new object[] { new { OpenId = id + "|o2", DesiredAccess = 3, ShareAccess = 0, ClientGuid = guid } },
                Locks = Array.Empty<object>()
            }, smb, ct).ConfigureAwait(false);

            using (AmazonS3Client s3 = S3(server))
            using (RawResp resp = await AnalyticsTestApi.RespAsync(server, ct).ConfigureAwait(false))
            {
                await resp.CommandAsync("PEPPERX.SELECT", fs.Container).ConfigureAwait(false);
                Dictionary<string, string> holders = new Dictionary<string, string>(StringComparer.Ordinal) { ["over-nfs"] = client, ["over-smb"] = guid };
                foreach (KeyValuePair<string, string> file in holders)
                {
                    FsApiReply refused = (await ObjectAsync(fs, HttpMethod.Get, file.Key, null, null, ct).ConfigureAwait(false)).ExpectError(409, _Conflict, file.Key + ": read");
                    Check.Equal(file.Value, refused.Json.GetProperty("Context").GetProperty("Holder").GetString(), file.Key + ": the holder");
                    (await ObjectAsync(fs, HttpMethod.Put, file.Key, "x", null, ct).ConfigureAwait(false)).ExpectError(409, _Conflict, file.Key + ": write");
                    await RefusedAsync(file.Key + ": S3 put", () => s3.PutObjectAsync(new PutObjectRequest { BucketName = fs.Container, Key = file.Key, ContentBody = "x" }, ct)).ConfigureAwait(false);
                    Check.True((await resp.CommandAsync("SET", file.Key, "x").ConfigureAwait(false)).StartsWith(_RespError, StringComparison.Ordinal), file.Key + ": RESP");
                    // A request forwarded for the client that holds the open: by its name, or as a caller that checks itself, as Warden's
                    // file servers are.
                    (await ObjectAsync(fs, HttpMethod.Put, file.Key, "own", file.Value, ct).ConfigureAwait(false)).Expect(201, file.Key + ": the holder's own write");
                    Check.Equal("own", (await ObjectAsync(fs, HttpMethod.Get, file.Key, null, Constants.FileClientEnforced, ct).ConfigureAwait(false)).Expect(200, "forwarded by its server").Body, "content");
                }
                (await ObjectAsync(fs, HttpMethod.Delete, "over-smb", null, null, ct).ConfigureAwait(false)).ExpectError(409, _Conflict, "delete");
            }
            foreach (KeyValuePair<string, string> held in new Dictionary<string, string>(StringComparer.Ordinal) { ["Nfs"] = nfs, ["Smb"] = smb })
            {
                using (HttpRequestMessage leave = new HttpRequestMessage(HttpMethod.Delete, "/v1.0/fs/state/instances/" + id + "?protocol=" + held.Key))
                {
                    leave.Headers.Add(_StateTokenHeader, held.Value);
                    using (HttpResponseMessage left = await fs.Http.SendAsync(leave, ct).ConfigureAwait(false)) Check.Equal(204, (int)left.StatusCode, "the server leaves: " + held.Key);
                }
            }
            (await ObjectAsync(fs, HttpMethod.Delete, "over-smb", null, null, ct).ConfigureAwait(false)).Expect(204, "delete after the server left");
        }

        private static async Task BehindDelegationAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            long id = await NewFileAsync(fs, "held", "data", ct).ConfigureAwait(false);
            string delegated = await ClientAsync(fs, ct).ConfigureAwait(false);
            string opener = await ClientAsync(fs, ct).ConfigureAwait(false);
            string open = await OpenAsync(fs, id, opener, "Read", "Write", ct).ConfigureAwait(false);
            // The two reads do not conflict, so both are held; asked about a write, the state answers with the delegation first.
            (await fs.PostAsync("/state/grants", "{\"ObjectId\":" + id + ",\"ClientId\":\"" + delegated + "\",\"Kind\":\"ReadDelegation\"}", ct).ConfigureAwait(false)).Expect(201, "a read delegation");
            FsApiReply refused = (await ObjectAsync(fs, HttpMethod.Put, "held", "x", null, ct).ConfigureAwait(false)).ExpectError(409, _Conflict, "write");
            Check.Equal(opener, refused.Json.GetProperty("Context").GetProperty("Holder").GetString(), "the open's client");
            (await fs.WriteAsync(id, 0, Encoding.ASCII.GetBytes("x"), true, ct).ConfigureAwait(false)).ExpectError(409, _Conflict, "over the filesystem API too");
            (await CloseAsync(fs, open, ct).ConfigureAwait(false)).Expect(204, "close");
            (await ObjectAsync(fs, HttpMethod.Put, "held", "y", null, ct).ConfigureAwait(false)).Expect(201, "write after the close");
        }

        private static async Task ClosedAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            long id = await NewFileAsync(fs, "a", "1", ct).ConfigureAwait(false);
            await NewFileAsync(fs, "b", "2", ct).ConfigureAwait(false);
            (await fs.PostAsync("/link", "{\"ObjectId\":" + id + ",\"TargetPath\":\"a2\"}", ct).ConfigureAwait(false)).Expect(201, "link");
            string holder = await ClientAsync(fs, ct).ConfigureAwait(false);
            string open = await OpenAsync(fs, id, holder, "Read", "Write", ct).ConfigureAwait(false);
            Check.Equal("1", (await ObjectAsync(fs, HttpMethod.Get, "a", null, null, ct).ConfigureAwait(false)).Expect(200, "reads are shared").Body, "content");
            (await ObjectAsync(fs, HttpMethod.Put, "a2", "x", null, ct).ConfigureAwait(false)).ExpectError(409, _Conflict, "a write through the other name");
            (await ObjectAsync(fs, HttpMethod.Put, "b", "3", null, ct).ConfigureAwait(false)).Expect(201, "another file");
            (await ObjectAsync(fs, HttpMethod.Put, "new", "4", null, ct).ConfigureAwait(false)).Expect(201, "a new file");
            (await CloseAsync(fs, open, ct).ConfigureAwait(false)).Expect(204, "close");
            (await ObjectAsync(fs, HttpMethod.Put, "a2", "x", null, ct).ConfigureAwait(false)).Expect(201, "write after the close");
        }

        private static async Task ClientLapsesBeforeNodeAsync(FsApiClient fs, RestTestServer server, CancellationToken ct)
        {
            // The client renewed last a little before the controller did, and the controller died: as for its locks (FP16), its opens count
            // until the grace period begins.
            long id = await NewFileAsync(fs, "f", "1", ct).ConfigureAwait(false);
            string holder = await ClientAsync(fs, ct).ConfigureAwait(false);
            await OpenAsync(fs, id, holder, "Read", "Write", ct).ConfigureAwait(false);
            const string lapse = "WITH c AS (UPDATE fs_clients SET expires_utc = now() - make_interval(secs => @p1) WHERE client_key IN " +
                "(SELECT o.client_key FROM fs_opens o JOIN fs_share_reservations s ON s.open_id = o.id WHERE s.object_id = @p0) RETURNING instance_id), " +
                "i AS (UPDATE fs_state_instances i SET expires_utc = now() + make_interval(secs => i.lease_ms / 2000.0) FROM c WHERE i.protocol = 'Nfs' AND i.instance_id = c.instance_id RETURNING 1) " +
                "SELECT count(*) FROM i;";
            Check.Equal(1L, await LapseAsync(server, lapse, id, 1.0, ct).ConfigureAwait(false), "the client's lease ends a second ago, the controller's later");
            (await ObjectAsync(fs, HttpMethod.Put, "f", "x", null, ct).ConfigureAwait(false)).ExpectError(409, _Conflict, "while the controller may be the one that died");
            await LapseAsync(server, lapse, id, 3600.0, ct).ConfigureAwait(false);
            (await ObjectAsync(fs, HttpMethod.Put, "f", "x", null, ct).ConfigureAwait(false)).Expect(201, "a client that went silent long before its controller renewed is gone");
        }

        private static async Task<long> LapseAsync(RestTestServer server, string sql, long objectId, double secondsAgo, CancellationToken ct)
        {
            await using (NpgsqlConnection connection = new NpgsqlConnection(server.Settings!.Database.BuildConnectionString()))
            {
                await connection.OpenAsync(ct).ConfigureAwait(false);
                await using (NpgsqlCommand cmd = new NpgsqlCommand(sql, connection))
                {
                    cmd.Parameters.AddWithValue("p0", objectId);
                    cmd.Parameters.AddWithValue("p1", secondsAgo);
                    return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
                }
            }
        }

        // The same operations with and without the checks, first with nothing open and then with an open of another file in the container.
        private static async Task RoundTripsAsync(DurableNodePair nodes, CancellationToken ct)
        {
            string container = nodes.Container.Name;
            // Whatever the first use of the container costs is not measured.
            await MeasureAsync(nodes, "warm", null, null, ct).ConfigureAwait(false);
            List<KeyValuePair<string, int>> baseline = await MeasureAsync(nodes, "plain", null, null, ct).ConfigureAwait(false);
            RequireNoMore(baseline, await MeasureAsync(nodes, "checked", String.Empty, baseline, ct).ConfigureAwait(false), "nothing open");

            await UnifiedStorageSuite.WriteAsync(nodes.Stack1, container, "elsewhere", "x", ct).ConfigureAwait(false);
            long objectId = Convert.ToInt64(await DurableTestHelper.ScalarAsync(nodes.Stack1.Db, "SELECT object_id FROM extents WHERE container_id = @p0 AND state = 'Active' AND object_key = @p1;", ct, nodes.Container.Id, Encoding.UTF8.GetBytes("elsewhere")).ConfigureAwait(false), CultureInfo.InvariantCulture);
            await using (FileStateService state = FileStateService.Create(nodes.Stack1.Db, nodes.Stack1.Settings, "share-trips-" + Guid.NewGuid().ToString("N")))
            {
                string instance = "share-trips-" + Guid.NewGuid().ToString("N");
                await state.Smb.RegisterInstanceAsync(instance, TimeSpan.FromMinutes(5), new FsTestBreakHandler(instance), ct).ConfigureAwait(false);
                OpenCifsSharedFileKey key = new OpenCifsSharedFileKey(nodes.Container.Id, (ulong)objectId);
                OpenCifsSharedFileState file = await state.Smb.GetFileStateAsync(key, ct).ConfigureAwait(false);
                Check.True(await state.Smb.TryReplaceFileStateAsync(file, file.WithOpen(Open(instance, 0)), ct).ConfigureAwait(false), "an open that shares nothing");
                RequireNoMore(baseline, await MeasureAsync(nodes, "other", String.Empty, baseline, ct).ConfigureAwait(false), "another file is open");
                await state.Smb.UnregisterInstanceAsync(instance, ct).ConfigureAwait(false);
            }
        }

        private static async Task<List<KeyValuePair<string, int>>> MeasureAsync(DurableNodePair nodes, string prefix, string? client, List<KeyValuePair<string, int>>? goal, CancellationToken ct)
        {
            // Work a write leaves behind, such as the snapshot writer's, is sometimes counted with the next operation: the least of a few counts,
            // and of more while one is over the goal.
            List<KeyValuePair<string, int>> least = await MeasureOnceAsync(nodes, prefix + "0", client, ct).ConfigureAwait(false);
            for (int run = 1; run < _Runs || (goal != null && run < _MostRuns && !Within(least, goal)); run++)
            {
                List<KeyValuePair<string, int>> again = await MeasureOnceAsync(nodes, prefix + run.ToString(CultureInfo.InvariantCulture), client, ct).ConfigureAwait(false);
                for (int i = 0; i < least.Count; i++) least[i] = new KeyValuePair<string, int>(least[i].Key, Math.Min(least[i].Value, again[i].Value));
            }
            StringBuilder line = new StringBuilder();
            foreach (KeyValuePair<string, int> trips in least) line.Append(trips.Key).Append('=').Append(trips.Value).Append("; ");
            Console.WriteLine("[FsShareModes] " + prefix + ": " + line);
            return least;
        }

        private static bool Within(List<KeyValuePair<string, int>> trips, List<KeyValuePair<string, int>> goal)
        {
            for (int i = 0; i < trips.Count; i++) if (trips[i].Value > goal[i].Value) return false;
            return true;
        }

        private static void RequireNoMore(List<KeyValuePair<string, int>> baseline, List<KeyValuePair<string, int>> trips, string what)
        {
            for (int i = 0; i < trips.Count; i++) Check.True(trips[i].Value <= baseline[i].Value, what + ": " + trips[i].Key + " takes " + trips[i].Value + " round trips, not " + baseline[i].Value);
        }

        private static async Task<List<KeyValuePair<string, int>>> MeasureOnceAsync(DurableNodePair nodes, string prefix, string? client, CancellationToken ct)
        {
            List<KeyValuePair<string, int>> trips = new List<KeyValuePair<string, int>>();
            string container = nodes.Container.Name;
            async Task CountAsync(string what, Func<Task> call)
            {
                using (ShareModeScope? scope = client == null ? null : ShareModeScope.Begin(client))
                using (StatementCounter counter = new StatementCounter())
                {
                    await call().ConfigureAwait(false);
                    trips.Add(new KeyValuePair<string, int>(what, counter.Count));
                }
            }
            Task CommandAsync(params string[] args)
            {
                DataTypeContext context = nodes.Context();
                context.ShareClient = client;
                return EngineScript.ExecuteAsync(nodes.Engine1, context, args, ct);
            }

            string o = prefix + "-object";
            string h = prefix + "-hash";
            await CountAsync("PUT new", () => UnifiedStorageSuite.WriteAsync(nodes.Stack1, container, o, "one", ct)).ConfigureAwait(false);
            await CountAsync("PUT", () => UnifiedStorageSuite.WriteAsync(nodes.Stack1, container, o, "two", ct)).ConfigureAwait(false);
            await CountAsync("GET", () => UnifiedStorageSuite.ReadAllAsync(nodes.Stack1, container, o, ct)).ConfigureAwait(false);
            await CountAsync("DELETE", () => nodes.Stack1.Deletes.DeleteAsync(container, o, ct)).ConfigureAwait(false);
            await CountAsync("SET new", () => CommandAsync("SET", o, "1")).ConfigureAwait(false);
            await CountAsync("SET", () => CommandAsync("SET", o, "2")).ConfigureAwait(false);
            await CountAsync("GET command", () => CommandAsync("GET", o)).ConfigureAwait(false);
            await CountAsync("HSET new", () => CommandAsync("HSET", h, "f", "1")).ConfigureAwait(false);
            await CountAsync("HSET", () => CommandAsync("HSET", h, "f", "2")).ConfigureAwait(false);
            await CountAsync("HGET", () => CommandAsync("HGET", h, "f")).ConfigureAwait(false);
            await CountAsync("RENAME", () => CommandAsync("RENAME", h, h + "2")).ConfigureAwait(false);
            await CountAsync("DEL", () => CommandAsync("DEL", o, h + "2")).ConfigureAwait(false);
            return trips;
        }

        private static async Task<long> NewFileAsync(FsApiClient fs, string path, string text, CancellationToken ct)
        {
            (await ObjectAsync(fs, HttpMethod.Put, path, text, null, ct).ConfigureAwait(false)).Expect(201, "write " + path);
            return await IdAsync(fs, path, ct).ConfigureAwait(false);
        }

        private static async Task<long> IdAsync(FsApiClient fs, string path, CancellationToken ct)
        {
            return (await fs.GetAsync("/resolve?path=" + Uri.EscapeDataString(path), ct).ConfigureAwait(false)).Expect(200, "resolve " + path).Json.GetProperty("Object").GetProperty("ObjectId").GetInt64();
        }

        private static async Task<string> ContainerIdAsync(FsApiClient fs, CancellationToken ct)
        {
            using (JsonDocument container = JsonDocument.Parse(await fs.Http.GetStringAsync("/v1.0/containers/" + fs.Container, ct).ConfigureAwait(false))) return container.RootElement.GetProperty("Id").GetString()!;
        }

        private static async Task<string> ClientAsync(FsApiClient fs, CancellationToken ct)
        {
            string client = "c-" + Guid.NewGuid().ToString("N");
            (await fs.PostAsync("/state/clients", "{\"ClientId\":\"" + client + "\",\"Protocol\":\"Nfs\"}", ct).ConfigureAwait(false)).Expect(201, "client");
            return client;
        }

        private static async Task<string> OpenAsync(FsApiClient fs, long id, string client, string access, string deny, CancellationToken ct)
        {
            return (await fs.PostAsync("/state/opens", "{\"ObjectId\":" + id + ",\"ClientId\":\"" + client + "\",\"Access\":\"" + access + "\",\"Deny\":\"" + deny + "\"}", ct).ConfigureAwait(false)).Expect(201, "open").Str("OpenId")!;
        }

        private static Task<FsApiReply> CloseAsync(FsApiClient fs, string open, CancellationToken ct)
        {
            return fs.SendAsync(HttpMethod.Delete, "/state/opens/" + Uri.EscapeDataString(open), null, ct);
        }

        private static async Task<FsApiReply> ObjectAsync(FsApiClient fs, HttpMethod method, string key, string? text, string? client, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, "/v1.0/containers/" + fs.Container + "/object?key=" + Uri.EscapeDataString(key)))
            {
                if (text != null) request.Content = new StringContent(text, Encoding.UTF8, "text/plain");
                if (client != null) request.Headers.Add(Constants.FileClientHeader, client);
                using (HttpResponseMessage response = await fs.Http.SendAsync(request, ct).ConfigureAwait(false)) return await FsApiReply.FromAsync(response, ct).ConfigureAwait(false);
            }
        }

        private static async Task<FsApiReply> JsonAsync(FsApiClient fs, string path, string json, string? client, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "/v1.0/containers/" + fs.Container + path))
            {
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");
                if (client != null) request.Headers.Add(Constants.FileClientHeader, client);
                using (HttpResponseMessage response = await fs.Http.SendAsync(request, ct).ConfigureAwait(false)) return await FsApiReply.FromAsync(response, ct).ConfigureAwait(false);
            }
        }

        private static async Task<string> RegisterAsync(FsApiClient fs, string id, string protocol, CancellationToken ct)
        {
            string secret = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
            return (await InstanceAsync(fs, HttpMethod.Put, id, new { Protocol = protocol, Secret = secret, LeaseSeconds = 120 }, null, ct).ConfigureAwait(false)).Expect(200, "register " + protocol).Str("Token")!;
        }

        private static async Task<FsApiReply> StateAsync(FsApiClient fs, string path, object body, string token, CancellationToken ct)
        {
            FsApiReply reply = (await InstanceAsync(fs, HttpMethod.Post, path, body, token, ct).ConfigureAwait(false)).Expect(200, path);
            Check.True(!reply.Body.Contains("Conflict", StringComparison.Ordinal), path + ": " + reply.Body);
            return reply;
        }

        private static async Task<FsApiReply> InstanceAsync(FsApiClient fs, HttpMethod method, string path, object body, string? token, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, "/v1.0/fs/state/instances/" + path))
            {
                request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
                if (token != null) request.Headers.Add(_StateTokenHeader, token);
                using (HttpResponseMessage response = await fs.Http.SendAsync(request, ct).ConfigureAwait(false)) return await FsApiReply.FromAsync(response, ct).ConfigureAwait(false);
            }
        }

        private static OpenCifsSharedOpen Open(string instance, uint share)
        {
            return new OpenCifsSharedOpen("smb-" + Guid.NewGuid().ToString("N"), instance, _ReadData, share, false, Smb2OplockLevel.None, Guid.NewGuid(), null, Smb2LeaseState.None, false, false);
        }

        private static AmazonS3Client S3(RestTestServer server)
        {
            return new AmazonS3Client(new BasicAWSCredentials("pepperx", "pepperx"), new AmazonS3Config
            {
                ServiceURL = server.S3ServiceUrl,
                ForcePathStyle = true,
                UseHttp = true,
                MaxErrorRetry = 0,
                AuthenticationRegion = "us-west-1",
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
            });
        }

        #endregion
    }
}
