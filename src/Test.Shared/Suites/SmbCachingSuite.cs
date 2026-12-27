namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Net.WebSockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.Runtime;
    using Amazon.S3;
    using Amazon.S3.Model;
    using OpenCIFS.Client;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;
    using OpenNFS.Client;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.FileState;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Settings;
    using PepperX.Server;
    using Test.Shared.Suites.EngineContract;
    using Test.Shared.FileProtocols;
    using Touchstone.Core;
    using FileAttributes = OpenCIFS.Protocol.FileAttributes;

    /// <summary>
    /// SMB oplocks and leases, cluster-wide (archive/FILE_PROTOCOLS_PLAN.md FP13): a write, delete, or rename over any protocol, on any
    /// node, breaks what an SMB client caches before it is answered, so no client reads stale data after it completes. File leases,
    /// oplocks, and directory leases; clients that do not answer; dead nodes; and what a write costs when nothing is cached.
    /// </summary>
    public static class SmbCachingSuite
    {
        #region Public-Members

        /// <summary>
        /// Cases skipped on the Memory target, with the reason.
        /// </summary>
        public static IReadOnlyDictionary<string, string> MemorySkips { get; } = new Dictionary<string, string>
        {
            { "NodesSmb", _OneNode },
            { "NodesOthers", _OneNode },
            { "NodesDirectory", _OneNode },
            { "NodesLateFlush", _OneNode },
            { "DeadNode", _OneNode },
            { "NodesNoAnswer", _OneNode },
            { "NodesSmbOff", _OneNode },
            { "Cost", "Memory mode sends no statements" }
        };

        #endregion

        #region Private-Members

        private const string _SuiteId = "SmbCaching";
        private const string _OneNode = "Two controllers on one database exist only in Durable mode";
        internal const string User = "alice";
        internal const string Password = "correct-horse-battery";
        private const string _Json = "application/json";
        private const int _MinimumLeaseSeconds = 15;
        // DELETE, READ_ATTRIBUTES, and SYNCHRONIZE.
        private const uint _RenameAccess = 0x00110080U;
        private const int _ShortRecallSeconds = 2;
        private const int _SettleMs = 25;
        private const int _CostRuns = 50;
        private const Smb2LeaseState _Rh = Smb2LeaseState.ReadCaching | Smb2LeaseState.HandleCaching;
        private const Smb2LeaseState _Rwh = _Rh | Smb2LeaseState.WriteCaching;
        private static readonly TimeSpan _Heard = TimeSpan.FromSeconds(10);
        private static readonly string[] _CostNames = new string[] { "PUT", "SET", "HSET" };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite (Durable target; retarget for Memory with <see cref="MemorySkips"/>).
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "File protocols: SMB oplocks and leases, broken from every protocol and node",
                cases: new List<TestCaseDescriptor>
                {
                    Case("SameNodeSmb", "SMB clients of one node break each other's leases and oplocks", SameNodeSmbAsync),
                    Case("ObjectWrites", "REST, S3, WebSocket, and MCP writes, copies, and deletes break a lease", ObjectWritesAsync),
                    Case("DataTypeCommands", "RESP writes, MULTI, scripts, and structured values break a lease; reads do not", DataTypeCommandsAsync),
                    Case("FileApi", "The filesystem API's writes, truncation, copies, renames, and removals break a lease", FileApiAsync),
                    Case("Nfs", "NFS writes, renames, and removals break a lease", NfsAsync),
                    Case("Oplocks", "Batch, exclusive, and level II oplocks are broken by an object write", OplocksAsync),
                    Case("WriteCachingFlushes", "A client's cached writes arrive before the write that broke its lease", WriteCachingFlushesAsync),
                    Case("OwnWrites", "What a client writes, closes, and flushes itself does not take its own lease away", OwnWritesAsync),
                    Case("FolderRename", "A folder renamed or removed over REST breaks the leases of the files in it", FolderRenameAsync),
                    Case("Background", "Expiry and a snapshot rollback break leases", BackgroundAsync),
                    Case("Directory", "A directory lease is broken by every protocol's changes in the folder, and by no other", DirectoryAsync),
                    Case("NodesSmb", "SMB clients of two nodes break each other's leases, and read what was written", NodesSmbAsync),
                    Case("NodesOthers", "REST, RESP, and filesystem API changes on one node break a lease held on another", NodesOthersAsync),
                    Case("NodesDirectory", "Changes on one node break a directory lease held on another", NodesDirectoryAsync),
                    Case("NodesLateFlush", "Writes buffered on one node break the lease another node granted meanwhile, when they commit", NodesLateFlushAsync),
                    Case("DeadNode", "A dead node's grants stop holding up writers when its lease lapses", DeadNodeAsync),
                    Case("NoAnswer", "A client that does not answer holds a write up for the recall timeout at most, and its lease is revoked", NoAnswerAsync),
                    Case("NodesNoAnswer", "The same from another node, and for a node that died but has not lapsed", NodesNoAnswerAsync),
                    Case("NodesSmbOff", "A node with SMB off breaks the leases of the others", NodesSmbOffAsync),
                    Case("Setting", "Files.RecallTimeoutSeconds is clamped, and refused out of range", SettingAsync),
                    DurableNodePair.Case(_SuiteId, "Cost", "Cost Writes take no round trip more in a container without a share, and two at most in one where nothing is cached", CostAsync)
                });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string caseId, string displayName, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(_SuiteId, caseId, caseId + " " + displayName, body);
        }

        internal static int FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        internal static void Enable(PepperXSettings settings)
        {
            settings.Smb.Enabled = true;
            settings.Smb.Hostname = "127.0.0.1";
            settings.Smb.Port = FreePort();
        }

        internal static byte[] Bytes(string text)
        {
            return Encoding.UTF8.GetBytes(text);
        }

        private static async Task<RestTestServer> StartAsync(CancellationToken ct, Action<PepperXSettings>? more = null)
        {
            RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, true, true, true, settings =>
            {
                Enable(settings);
                more?.Invoke(settings);
            }, ct).ConfigureAwait(false);
            await server.Server.SmbAccounts!.CreateAsync(new SmbAccountRequest { Name = User, Password = Password }, ct).ConfigureAwait(false);
            return server;
        }

        internal static async Task<string> ShareAsync(PepperXServer server, HttpClient http, CancellationToken ct)
        {
            string container = "cache-" + Guid.NewGuid().ToString("N").Substring(0, 12);
            await SendAsync(http, HttpMethod.Put, "/v1.0/containers", "{\"Name\":\"" + container + "\"}", ct).ConfigureAwait(false);
            await server.SmbShares!.CreateAsync(new SmbShareRequest { Name = container, ContainerName = container, ClientNetworks = new List<string> { "127.0.0.0/8" }, Accounts = new List<string> { User } }, ct).ConfigureAwait(false);
            await server.Smb!.RefreshAsync(ct).ConfigureAwait(false);
            return container;
        }

        internal static async Task<string> SendAsync(HttpClient http, HttpMethod method, string path, string? json, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, path))
            {
                if (json != null) request.Content = new StringContent(json, Encoding.UTF8, _Json);
                using (HttpResponseMessage response = await http.SendAsync(request, ct).ConfigureAwait(false))
                {
                    string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    if ((int)response.StatusCode >= 300) throw new InvalidOperationException(method + " " + path + " answered " + (int)response.StatusCode + ": " + body);
                    return body;
                }
            }
        }

        internal static async Task PutAsync(HttpClient http, string container, string key, string text, CancellationToken ct)
        {
            using (ByteArrayContent content = new ByteArrayContent(Bytes(text)))
            using (HttpResponseMessage response = await http.PutAsync("/v1.0/containers/" + container + "/object?key=" + Uri.EscapeDataString(key), content, ct).ConfigureAwait(false))
            {
                if ((int)response.StatusCode >= 300) throw new InvalidOperationException("PUT " + key + " answered " + (int)response.StatusCode);
            }
        }

        internal static Task DeleteAsync(HttpClient http, string container, string key, CancellationToken ct)
        {
            return SendAsync(http, HttpMethod.Delete, "/v1.0/containers/" + container + "/object?key=" + Uri.EscapeDataString(key), null, ct);
        }

        internal static Task<string> GetAsync(HttpClient http, string container, string key, CancellationToken ct)
        {
            return SendAsync(http, HttpMethod.Get, "/v1.0/containers/" + container + "/object?key=" + Uri.EscapeDataString(key), null, ct);
        }

        internal static async Task CommandAsync(HttpClient http, string container, string key, string command, CancellationToken ct, params string[] arguments)
        {
            await SendAsync(http, HttpMethod.Post, "/v1.0/containers/" + container + "/command?key=" + Uri.EscapeDataString(key), JsonSerializer.Serialize(new { Command = command, Arguments = arguments }), ct).ConfigureAwait(false);
        }

        internal static Task MoveAsync(HttpClient http, string container, string from, string to, CancellationToken ct, bool replace = false)
        {
            return SendAsync(http, HttpMethod.Post, "/v1.0/containers/" + container + "/fs/rename", JsonSerializer.Serialize(new { SourcePath = from, TargetPath = to, Replace = replace }), ct);
        }

        internal static Task<SmbLeaseHolder> HoldAsync(PepperXServer server, PepperXSettings settings, string container, CancellationToken ct)
        {
            return SmbLeaseHolder.ConnectAsync(server, settings.Smb.Port, container, User, Password, ct);
        }

        private static async Task<SmbFolderHolder> HoldFolderAsync(PepperXServer server, string container, CancellationToken ct)
        {
            string? containerId = null;
            foreach (SmbShare share in await server.SmbShares!.ListAsync(ct).ConfigureAwait(false))
                if (String.Equals(share.ContainerName, container, StringComparison.Ordinal)) containerId = share.ContainerId;
            SmbFolderHolder holder = await SmbFolderHolder.ConnectAsync(server, container, containerId!, ct).ConfigureAwait(false);
            // The holder does not wait before it takes its first lease, as a node does, for every node to have learned of the share.
            await Task.Delay(PostgresqlCachingGrantIndex.NewShareWait, ct).ConfigureAwait(false);
            return holder;
        }

        private static async Task SameNodeSmbAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(ct).ConfigureAwait(false);
            string container = await ShareAsync(server.Server, server.Client, ct).ConfigureAwait(false);
            await using SmbLeaseHolder a = await HoldAsync(server.Server, server.Settings!, container, ct).ConfigureAwait(false);
            await using SmbTestClient b = await SmbTestClient.ConnectAsync(server.Settings!.Smb.Port, container, User, Password, ct).ConfigureAwait(false);
            await PutAsync(server.Client, container, "f.txt", "v1", ct).ConfigureAwait(false);
            await a.BrokenByAsync("another client's open", "f.txt", _Rwh, () => b.Share.Files.ReadAllBytesAsync("f.txt", ct), ct, _Rh).ConfigureAwait(false);
            await a.BrokenByAsync("another client's write", "f.txt", _Rh, () => b.WriteAtAsync("f.txt", 0, Bytes("v2"), ct), ct).ConfigureAwait(false);
            FileStateStatistics none = await server.Server.FileState!.Smb.ReadStatisticsAsync(ct).ConfigureAwait(false);
            Check.Equal(0L, (long)none.CachingGrants, "a closed file leaves no grant");
            OpenCifsClientOpenHandle held = await a.OpenAsync("f.txt", _Rh, ct).ConfigureAwait(false);
            FileStateStatistics one = await server.Server.FileState!.Smb.ReadStatisticsAsync(ct).ConfigureAwait(false);
            Check.Equal(1L, (long)one.CachingGrants, "the state store has the grant");
            await a.CloseAsync(held, ct).ConfigureAwait(false);
        }

        private static async Task ObjectWritesAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(ct).ConfigureAwait(false);
            HttpClient http = server.Client;
            string container = await ShareAsync(server.Server, http, ct).ConfigureAwait(false);
            await PutAsync(http, container, "docs/f.txt", "v1", ct).ConfigureAwait(false);
            await PutAsync(http, container, "docs/source.txt", "source", ct).ConfigureAwait(false);
            await using SmbLeaseHolder a = await HoldAsync(server.Server, server.Settings!, container, ct).ConfigureAwait(false);
            List<string> stale = new List<string>();
            async Task TryAsync(string what, Func<Task> change)
            {
                string? failure = await a.TryAsync(what, "docs/f.txt", _Rh, change, ct).ConfigureAwait(false);
                if (failure != null) stale.Add(failure);
                await PutAsync(http, container, "docs/f.txt", "again", ct).ConfigureAwait(false);
            }

            await TryAsync("a REST write", () => PutAsync(http, container, "docs/f.txt", "v2", ct)).ConfigureAwait(false);
            await TryAsync("a REST delete", () => DeleteAsync(http, container, "docs/f.txt", ct)).ConfigureAwait(false);

            AmazonS3Config config = new AmazonS3Config { ServiceURL = server.S3ServiceUrl, ForcePathStyle = true, AuthenticationRegion = "us-east-1" };
            using (AmazonS3Client s3 = new AmazonS3Client(new BasicAWSCredentials("pepperx", "pepperx"), config))
            {
                await TryAsync("an S3 write", () => s3.PutObjectAsync(new PutObjectRequest { BucketName = container, Key = "docs/f.txt", ContentBody = "s3" }, ct)).ConfigureAwait(false);
                await TryAsync("an S3 copy", () => s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = container, SourceKey = "docs/source.txt", DestinationBucket = container, DestinationKey = "docs/f.txt" }, ct)).ConfigureAwait(false);
                await TryAsync("an S3 multipart upload", async () =>
                {
                    InitiateMultipartUploadResponse started = await s3.InitiateMultipartUploadAsync(container, "docs/f.txt", ct).ConfigureAwait(false);
                    UploadPartResponse part = await s3.UploadPartAsync(new UploadPartRequest { BucketName = container, Key = "docs/f.txt", UploadId = started.UploadId, PartNumber = 1, InputStream = new System.IO.MemoryStream(Bytes("part")) }, ct).ConfigureAwait(false);
                    await s3.CompleteMultipartUploadAsync(new Amazon.S3.Model.CompleteMultipartUploadRequest { BucketName = container, Key = "docs/f.txt", UploadId = started.UploadId, PartETags = new List<PartETag> { new PartETag(1, part.ETag) } }, ct).ConfigureAwait(false);
                }).ConfigureAwait(false);
                await TryAsync("an S3 delete", () => s3.DeleteObjectAsync(container, "docs/f.txt", ct)).ConfigureAwait(false);
                await TryAsync("an S3 batch delete", () => s3.DeleteObjectsAsync(new DeleteObjectsRequest { BucketName = container, Objects = new List<KeyVersion> { new KeyVersion { Key = "docs/f.txt" } } }, ct)).ConfigureAwait(false);
            }

            using (ClientWebSocket ws = await AnalyticsTestApi.WebsocketAsync(server, ct).ConfigureAwait(false))
            {
                string data = Convert.ToBase64String(Bytes("ws"));
                await TryAsync("a WebSocket write", async () =>
                {
                    JsonElement reply = await AnalyticsTestApi.WsCallAsync(ws, "{\"RequestId\":\"1\",\"Operation\":\"ObjectWrite\",\"Container\":\"" + container + "\",\"Key\":\"docs/f.txt\",\"Body\":{\"DataBase64\":\"" + data + "\"}}", ct).ConfigureAwait(false);
                    Check.True(reply.GetProperty("Success").GetBoolean(), "WebSocket write: " + reply.GetRawText());
                }).ConfigureAwait(false);
                await TryAsync("a WebSocket delete", async () =>
                {
                    JsonElement reply = await AnalyticsTestApi.WsCallAsync(ws, "{\"RequestId\":\"2\",\"Operation\":\"ObjectDelete\",\"Container\":\"" + container + "\",\"Key\":\"docs/f.txt\"}", ct).ConfigureAwait(false);
                    Check.True(reply.GetProperty("Success").GetBoolean(), "WebSocket delete: " + reply.GetRawText());
                }).ConfigureAwait(false);
            }

            await TryAsync("an MCP write", async () =>
            {
                string reply = await AnalyticsTestApi.McpTcpAsync(server, "pepperx_object_write", "{\"container\":\"" + container + "\",\"key\":\"docs/f.txt\",\"dataBase64\":\"aGk=\"}", ct).ConfigureAwait(false);
                Check.False(reply.Contains("\"isError\":true", StringComparison.Ordinal), "MCP write: " + reply);
            }).ConfigureAwait(false);
            await TryAsync("an MCP delete", async () =>
            {
                string reply = await AnalyticsTestApi.McpTcpAsync(server, "pepperx_object_delete", "{\"container\":\"" + container + "\",\"key\":\"docs/f.txt\"}", ct).ConfigureAwait(false);
                Check.False(reply.Contains("\"isError\":true", StringComparison.Ordinal), "MCP delete: " + reply);
            }).ConfigureAwait(false);
            None(stale);
        }

        private static void None(List<string> stale)
        {
            Check.True(stale.Count == 0, "no lease outlives a change (" + stale.Count + "): " + String.Join(" | ", stale));
        }

        private static async Task DataTypeCommandsAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(ct).ConfigureAwait(false);
            HttpClient http = server.Client;
            string container = await ShareAsync(server.Server, http, ct).ConfigureAwait(false);
            await PutAsync(http, container, "f", "v1", ct).ConfigureAwait(false);
            await using SmbLeaseHolder a = await HoldAsync(server.Server, server.Settings!, container, ct).ConfigureAwait(false);
            List<string> stale = new List<string>();
            using (RawResp resp = await AnalyticsTestApi.RespAsync(server, ct).ConfigureAwait(false))
            {
                Check.Equal("+OK\r\n", await resp.CommandAsync("PEPPERX.SELECT", container).ConfigureAwait(false), "PEPPERX.SELECT");
                async Task RunAsync(params string[] command)
                {
                    string reply = await resp.CommandAsync(command).ConfigureAwait(false);
                    Check.False(reply.StartsWith('-'), String.Join(' ', command) + ": " + reply);
                }
                async Task TryAsync(string what, Func<Task> change)
                {
                    string? failure = await a.TryAsync(what, "f", _Rh, change, ct).ConfigureAwait(false);
                    if (failure != null) stale.Add(failure);
                    await RunAsync("SET", "f", "again").ConfigureAwait(false);
                }
                await TryAsync("SET", () => RunAsync("SET", "f", "v2")).ConfigureAwait(false);
                await TryAsync("APPEND", () => RunAsync("APPEND", "f", "more")).ConfigureAwait(false);
                await TryAsync("SETRANGE", () => RunAsync("SETRANGE", "f", "1", "x")).ConfigureAwait(false);
                await TryAsync("DEL", () => RunAsync("DEL", "f")).ConfigureAwait(false);
                await TryAsync("RENAME", () => RunAsync("RENAME", "f", "g")).ConfigureAwait(false);
                await TryAsync("RENAME over it", () => RunAsync("RENAME", "g", "f")).ConfigureAwait(false);
                await TryAsync("a structured value in its place", async () =>
                {
                    await RunAsync("DEL", "f").ConfigureAwait(false);
                    await RunAsync("SADD", "f", "m").ConfigureAwait(false);
                }).ConfigureAwait(false);
                await TryAsync("MULTI", async () =>
                {
                    await RunAsync("MULTI").ConfigureAwait(false);
                    await RunAsync("SET", "other", "1").ConfigureAwait(false);
                    await RunAsync("SET", "f", "multi").ConfigureAwait(false);
                    await RunAsync("EXEC").ConfigureAwait(false);
                }).ConfigureAwait(false);
                await TryAsync("a script", () => RunAsync("EVAL", "return redis.call('SET', KEYS[1], 'script')", "1", "f")).ConfigureAwait(false);
                string? read = await a.TryAsync("GET", "f", _Rh, () => RunAsync("GET", "f"), ct, _Rh, 0).ConfigureAwait(false);
                Check.True(read == null, "reads leave a read lease alone: " + read);
                await TryAsync("FLUSHDB", () => RunAsync("FLUSHDB")).ConfigureAwait(false);
            }
            None(stale);
        }

        private static async Task FileApiAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(ct).ConfigureAwait(false);
            HttpClient http = server.Client;
            string container = await ShareAsync(server.Server, http, ct).ConfigureAwait(false);
            await PutAsync(http, container, "d/f.txt", "v1", ct).ConfigureAwait(false);
            await PutAsync(http, container, "d/other.txt", "other", ct).ConfigureAwait(false);
            await using SmbLeaseHolder a = await HoldAsync(server.Server, server.Settings!, container, ct).ConfigureAwait(false);
            List<string> stale = new List<string>();
            async Task TryAsync(string what, Func<Task> change)
            {
                string? failure = await a.TryAsync(what, "d/f.txt", _Rh, change, ct).ConfigureAwait(false);
                if (failure != null) stale.Add(failure);
                await PutAsync(http, container, "d/f.txt", "again", ct).ConfigureAwait(false);
            }
            await TryAsync("a removal", () => server.Server.Namespace!.RemoveAsync(container, "d/f.txt", ct)).ConfigureAwait(false);
            await TryAsync("a rename away", () => MoveAsync(http, container, "d/f.txt", "d/moved.txt", ct)).ConfigureAwait(false);
            await TryAsync("a rename over it", () => MoveAsync(http, container, "d/moved.txt", "d/f.txt", ct, true)).ConfigureAwait(false);
            await TryAsync("a buffered write", async () =>
            {
                long id = await a.ObjectIdAsync("d/f.txt", ct).ConfigureAwait(false);
                await server.Server.FileData!.WriteAsync(id, 0, Bytes("buffered"), FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);
            }).ConfigureAwait(false);
            await TryAsync("a truncation", async () =>
            {
                long id = await a.ObjectIdAsync("d/f.txt", ct).ConfigureAwait(false);
                await server.Server.FileData!.SetSizeAsync(id, 1, ct).ConfigureAwait(false);
            }).ConfigureAwait(false);
            await TryAsync("a range copy", async () =>
            {
                long id = await a.ObjectIdAsync("d/f.txt", ct).ConfigureAwait(false);
                long source = await a.ObjectIdAsync("d/other.txt", ct).ConfigureAwait(false);
                await server.Server.FileData!.CopyAsync(source, 0, id, 0, 5, ct).ConfigureAwait(false);
            }).ConfigureAwait(false);
            None(stale);
        }

        private static async Task NfsAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(ct, NfsNodeSuite.EnableNfs).ConfigureAwait(false);
            HttpClient http = server.Client;
            string container = await ShareAsync(server.Server, http, ct).ConfigureAwait(false);
            await PutAsync(http, container, "d/f.txt", "v1", ct).ConfigureAwait(false);
            NfsExport export = await server.Server.NfsExports!.CreateAsync(new NfsExportRequest { Name = container, ContainerName = container, ClientNetworks = new List<string> { "127.0.0.1" }, Squash = NfsSquashEnum.None }, ct).ConfigureAwait(false);
            await using NfsTestMount nfs = await NfsTestMount.MountAsync("127.0.0.1", server.Settings!.Nfs.Port, server.Settings!.Nfs.MountPort, "/" + export.Name, 0, 0, ct).ConfigureAwait(false);
            await using SmbLeaseHolder a = await HoldAsync(server.Server, server.Settings!, container, ct).ConfigureAwait(false);
            List<string> stale = new List<string>();
            async Task TryAsync(string what, Func<Task> change, Smb2LeaseState lease = _Rh, Smb2LeaseState left = Smb2LeaseState.None)
            {
                string? failure = await a.TryAsync(what, "d/f.txt", lease, change, ct, left).ConfigureAwait(false);
                if (failure != null) stale.Add(failure);
                await PutAsync(http, container, "d/f.txt", "again", ct).ConfigureAwait(false);
            }
            await TryAsync("an NFS write", () => nfs.WriteAsync("d/f.txt", 0, Bytes("nfs"), OpenNfsWriteStability.Unstable, ct)).ConfigureAwait(false);
            await TryAsync("a stable NFS write", () => nfs.WriteAsync("d/f.txt", 0, Bytes("nfs"), OpenNfsWriteStability.FileSync, ct)).ConfigureAwait(false);
            await TryAsync("an NFS read of a file whose writes are cached", () => nfs.ReadAllAsync("d/f.txt", ct), _Rwh, _Rh).ConfigureAwait(false);
            await TryAsync("an NFS rename", () => nfs.RenameAsync("d/f.txt", "d/g.txt", ct)).ConfigureAwait(false);
            await TryAsync("an NFS remove", () => nfs.RemoveAsync("d/f.txt", ct)).ConfigureAwait(false);
            None(stale);
        }

        private static async Task OplocksAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(ct).ConfigureAwait(false);
            HttpClient http = server.Client;
            string container = await ShareAsync(server.Server, http, ct).ConfigureAwait(false);
            await PutAsync(http, container, "f.txt", "v1", ct).ConfigureAwait(false);
            foreach (Smb2OplockLevel level in new Smb2OplockLevel[] { Smb2OplockLevel.Batch, Smb2OplockLevel.Exclusive, Smb2OplockLevel.LevelII })
            {
                await using SmbLeaseHolder a = await HoldAsync(server.Server, server.Settings!, container, ct).ConfigureAwait(false);
                OpenCifsClientOpenHandle held = await a.OpenOplockAsync("f.txt", level, ct).ConfigureAwait(false);
                long id = await a.ObjectIdAsync("f.txt", ct).ConfigureAwait(false);
                Task<OpenCifsClientOplockBreakNotification> notice = a.Client.Connection.WaitForOplockBreakAsync(ct);
                await PutAsync(http, container, "f.txt", "after " + level, ct).ConfigureAwait(false);
                Check.Equal(Smb2LeaseState.None, await a.CachingAsync(id, ct).ConfigureAwait(false), level + ": nothing is cached when the write is answered");
                Check.Equal(Smb2OplockLevel.None, (await notice.WaitAsync(_Heard, ct).ConfigureAwait(false)).NewOplockLevel, level + ": the client was told");
                await a.CloseAsync(held, ct).ConfigureAwait(false);
            }
        }

        private static async Task WriteCachingFlushesAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(ct).ConfigureAwait(false);
            HttpClient http = server.Client;
            string container = await ShareAsync(server.Server, http, ct).ConfigureAwait(false);
            await PutAsync(http, container, "f.txt", "v1", ct).ConfigureAwait(false);
            await using SmbLeaseHolder a = await HoldAsync(server.Server, server.Settings!, container, ct).ConfigureAwait(false);
            // The client writes back on the lease's connection before it acknowledges, as Windows does. The test client acknowledges
            // by itself, so the write goes first and stays in the node's buffer; the REST write must land on top of it.
            OpenCifsClientOpenHandle held = await a.OpenAsync("f.txt", _Rwh, ct).ConfigureAwait(false);
            await a.Client.Connection.WriteAsync(held, Bytes("cached and long"), 0, ct).ConfigureAwait(false);
            Task<OpenCifsClientLeaseBreakNotification> notice = a.Client.Connection.WaitForLeaseBreakAsync(ct);
            await PutAsync(http, container, "f.txt", "rest", ct).ConfigureAwait(false);
            Check.True((await notice.WaitAsync(_Heard, ct).ConfigureAwait(false)).WasAcknowledged, "the client acknowledged");
            await a.CloseAsync(held, ct).ConfigureAwait(false);
            await server.Server.FileData!.FlushAllAsync(ct).ConfigureAwait(false);
            Check.Equal("rest", await GetAsync(http, container, "f.txt", ct).ConfigureAwait(false), "the later write wins, whole");
        }

        private static async Task OwnWritesAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(ct).ConfigureAwait(false);
            string container = await ShareAsync(server.Server, server.Client, ct).ConfigureAwait(false);
            await PutAsync(server.Client, container, "docs/own.txt", "v1", ct).ConfigureAwait(false);
            await using SmbLeaseHolder a = await HoldAsync(server.Server, server.Settings!, container, ct).ConfigureAwait(false);
            OpenCifsClientOpenHandle open = await a.OpenAsync("docs/own.txt", _Rwh, ct).ConfigureAwait(false);
            long id = await a.ObjectIdAsync("docs/own.txt", ct).ConfigureAwait(false);
            List<string> lost = new List<string>();
            async Task KeptAsync(string what)
            {
                Smb2LeaseState left = await a.CachingAsync(id, ct).ConfigureAwait(false);
                if (left != _Rwh) lost.Add(what + " left " + left);
            }
            await a.Client.Connection.WriteAsync(open, Bytes("v2"), 0, ct).ConfigureAwait(false);
            await KeptAsync("a write").ConfigureAwait(false);
            // The write time is recorded about a second later, and the data by the age flusher.
            await Task.Delay(3000, ct).ConfigureAwait(false);
            await KeptAsync("the write time").ConfigureAwait(false);
            await Task.Delay(4000, ct).ConfigureAwait(false);
            await KeptAsync("the age flush").ConfigureAwait(false);
            await a.Client.Connection.WriteAsync(open, Bytes("v3"), 0, ct).ConfigureAwait(false);
            await a.Client.Connection.FlushAsync(open, ct).ConfigureAwait(false);
            await KeptAsync("a flush").ConfigureAwait(false);
            None(lost);
            await a.CloseAsync(open, ct).ConfigureAwait(false);
        }

        private static async Task FolderRenameAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(ct).ConfigureAwait(false);
            HttpClient http = server.Client;
            string container = await ShareAsync(server.Server, http, ct).ConfigureAwait(false);
            await PutAsync(http, container, "top/deep/f.txt", "v1", ct).ConfigureAwait(false);
            await PutAsync(http, container, "topper/f.txt", "v1", ct).ConfigureAwait(false);
            await using SmbLeaseHolder a = await HoldAsync(server.Server, server.Settings!, container, ct).ConfigureAwait(false);
            await using SmbLeaseHolder beside = await HoldAsync(server.Server, server.Settings!, container, ct).ConfigureAwait(false);
            OpenCifsClientOpenHandle left = await beside.OpenAsync("topper/f.txt", _Rh, ct).ConfigureAwait(false);
            long leftId = await beside.ObjectIdAsync("topper/f.txt", ct).ConfigureAwait(false);
            string? failure = await a.TryAsync("a folder rename", "top/deep/f.txt", _Rh, () => MoveAsync(http, container, "top", "moved", ct), ct).ConfigureAwait(false);
            Check.True(failure == null, failure ?? String.Empty);
            Check.Equal(_Rh, await beside.CachingAsync(leftId, ct).ConfigureAwait(false), "a file beside the folder keeps its lease");
            await beside.CloseAsync(left, ct).ConfigureAwait(false);
        }

        private static async Task BackgroundAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(ct, settings => settings.Expiry.SweepIntervalSeconds = 1).ConfigureAwait(false);
            HttpClient http = server.Client;
            string container = await ShareAsync(server.Server, http, ct).ConfigureAwait(false);
            await PutAsync(http, container, "f.txt", "v1", ct).ConfigureAwait(false);
            await SendAsync(http, HttpMethod.Post, "/v1.0/containers/" + container + "/snapshots", "{\"Name\":\"base\"}", ct).ConfigureAwait(false);
            await PutAsync(http, container, "f.txt", "v2", ct).ConfigureAwait(false);
            await using SmbLeaseHolder a = await HoldAsync(server.Server, server.Settings!, container, ct).ConfigureAwait(false);
            string? rollback = await a.TryAsync("a rollback", "f.txt", _Rh, () => SendAsync(http, HttpMethod.Post, "/v1.0/containers/" + container + "/snapshots/base/rollback", "{\"PreserveCurrent\":false}", ct), ct).ConfigureAwait(false);
            Check.True(rollback == null, rollback ?? String.Empty);
            string? expiry = await a.TryAsync("expiry", "f.txt", _Rh, async () =>
            {
                long id = await a.ObjectIdAsync("f.txt", ct).ConfigureAwait(false);
                await CommandAsync(http, container, "f.txt", "PEXPIRE", ct, "300").ConfigureAwait(false);
                // Nobody asks for the object: the sweeper finds it.
                await TestWait.UntilAsync(async () => await a.CachingAsync(id, ct).ConfigureAwait(false) == Smb2LeaseState.None, ct, _Heard).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
            Check.True(expiry == null, expiry ?? String.Empty);
        }

        private static async Task DirectoryAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(ct, NfsNodeSuite.EnableNfs).ConfigureAwait(false);
            HttpClient http = server.Client;
            string container = await ShareAsync(server.Server, http, ct).ConfigureAwait(false);
            await PutAsync(http, container, "docs/f.txt", "v1", ct).ConfigureAwait(false);
            await PutAsync(http, container, "far/f.txt", "v1", ct).ConfigureAwait(false);
            await using SmbFolderHolder a = await HoldFolderAsync(server.Server, container, ct).ConfigureAwait(false);
            await using SmbTestClient b = await SmbTestClient.ConnectAsync(server.Settings!.Smb.Port, container, User, Password, ct).ConfigureAwait(false);
            List<string> stale = new List<string>();
            async Task TryAsync(string what, string folder, Func<Task> change)
            {
                string? failure = await a.TryAsync(what, folder, change, ct, false, what.Contains("SMB", StringComparison.Ordinal)).ConfigureAwait(false);
                if (failure != null) stale.Add(failure);
            }
            await TryAsync("a REST create", "docs", () => PutAsync(http, container, "docs/new.txt", "1", ct)).ConfigureAwait(false);
            await TryAsync("a REST write of a listed file", "docs", () => PutAsync(http, container, "docs/f.txt", "longer", ct)).ConfigureAwait(false);
            await TryAsync("a REST delete", "docs", () => DeleteAsync(http, container, "docs/new.txt", ct)).ConfigureAwait(false);
            await TryAsync("a write that makes a folder", String.Empty, () => PutAsync(http, container, "made/deep/x.txt", "1", ct)).ConfigureAwait(false);
            await TryAsync("a delete that takes a folder", String.Empty, () => DeleteAsync(http, container, "made/deep/x.txt", ct)).ConfigureAwait(false);
            await TryAsync("a rename out", "docs", () => MoveAsync(http, container, "docs/f.txt", "far/g.txt", ct)).ConfigureAwait(false);
            await TryAsync("a rename in", "docs", () => MoveAsync(http, container, "far/g.txt", "docs/f.txt", ct)).ConfigureAwait(false);
            await TryAsync("a data-type command", "docs", () => CommandAsync(http, container, "docs/tags", "SADD", ct, "m")).ConfigureAwait(false);
            await TryAsync("another SMB client's create", "docs", () => b.Share.Files.WriteAllBytesAsync("docs\\smb.txt", Bytes("1"), ct)).ConfigureAwait(false);
            await TryAsync("another SMB client's delete", "docs", () => b.Share.Files.DeleteAsync("docs\\smb.txt", ct)).ConfigureAwait(false);
            // OpenCIFS refuses the rename while a handle in the folder is open: one that a client only caches must be asked for first.
            await PutAsync(http, container, "tree/a/b/f.txt", "1", ct).ConfigureAwait(false);
            await TryAsync("another SMB client's rename of the folder above", "tree/a/b", async () =>
            {
                OpenCifsClientOpenHandle folder = await b.OpenAsync("tree/a", _RenameAccess, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct, Smb2OplockLevel.None, Smb2CreateOptions.DirectoryFile).ConfigureAwait(false);
                await b.Connection.SetRenameAsync(folder, "tree\\moved", false, ct).ConfigureAwait(false);
                await b.Connection.CloseAsync(folder, false, ct).ConfigureAwait(false);
            }).ConfigureAwait(false);
            NfsExport export = await server.Server.NfsExports!.CreateAsync(new NfsExportRequest { Name = container, ContainerName = container, ClientNetworks = new List<string> { "127.0.0.1" }, Squash = NfsSquashEnum.None }, ct).ConfigureAwait(false);
            await using (NfsTestMount nfs = await NfsTestMount.MountAsync("127.0.0.1", server.Settings!.Nfs.Port, server.Settings!.Nfs.MountPort, "/" + export.Name, 0, 0, ct).ConfigureAwait(false))
            {
                await TryAsync("an NFS create", "docs", () => nfs.CreateFileAsync("docs/nfs.txt", ct)).ConfigureAwait(false);
                await TryAsync("an NFS rename", "docs", () => nfs.RenameAsync("docs/nfs.txt", "docs/nfs2.txt", ct)).ConfigureAwait(false);
                await TryAsync("an NFS link", "docs", () => nfs.LinkAsync("docs/nfs2.txt", "docs/linked.txt", ct)).ConfigureAwait(false);
                await TryAsync("an NFS remove", "docs", () => nfs.RemoveAsync("docs/nfs2.txt", ct)).ConfigureAwait(false);
                await TryAsync("an NFS mkdir", "docs", () => nfs.MakeDirectoryAsync("docs/sub", ct)).ConfigureAwait(false);
                await TryAsync("an NFS rmdir", "docs", () => nfs.RemoveDirectoryAsync("docs/sub", ct)).ConfigureAwait(false);
            }
            None(stale);
            string? kept = await a.TryAsync("a write elsewhere", "docs", () => PutAsync(http, container, "far/f.txt", "2", ct), ct, true).ConfigureAwait(false);
            Check.True(kept == null, "a folder that did not change keeps its lease: " + kept);
        }

        private static async Task<TwoNodeCluster> TwoNodesAsync(CancellationToken ct, Action<PepperXSettings>? more = null)
        {
            TwoNodeCluster cluster = await TwoNodeCluster.StartAsync(settings =>
            {
                Enable(settings);
                settings.Files.LockLeaseSeconds = _MinimumLeaseSeconds;
                more?.Invoke(settings);
            }, ct).ConfigureAwait(false);
            await cluster.NodeA.SmbAccounts!.CreateAsync(new SmbAccountRequest { Name = User, Password = Password }, ct).ConfigureAwait(false);
            return cluster;
        }

        internal static HttpClient Rest(PepperXSettings settings)
        {
            return new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + settings.Rest.Port) };
        }

        private static async Task NodesSmbAsync(CancellationToken ct)
        {
            await using TwoNodeCluster cluster = await TwoNodesAsync(ct).ConfigureAwait(false);
            using HttpClient http = Rest(cluster.SettingsA);
            string container = await ShareAsync(cluster.NodeA, http, ct).ConfigureAwait(false);
            await cluster.NodeB.Smb!.RefreshAsync(ct).ConfigureAwait(false);
            await PutAsync(http, container, "f.txt", "v1", ct).ConfigureAwait(false);
            await using SmbLeaseHolder a = await HoldAsync(cluster.NodeA, cluster.SettingsA, container, ct).ConfigureAwait(false);
            await using SmbTestClient b = await SmbTestClient.ConnectAsync(cluster.SettingsB.Smb.Port, container, User, Password, ct).ConfigureAwait(false);
            await a.BrokenByAsync("a write on the other node", "f.txt", _Rh, () => b.WriteAtAsync("f.txt", 0, Bytes("v2"), ct), ct).ConfigureAwait(false);

            // What the holder wrote, and only then gave its lease up, is there for the client of the other node.
            OpenCifsClientOpenHandle held = await a.OpenAsync("f.txt", _Rwh, ct).ConfigureAwait(false);
            await a.Client.Connection.WriteAsync(held, Bytes("v3"), 0, ct).ConfigureAwait(false);
            Task<OpenCifsClientLeaseBreakNotification> notice = a.Client.Connection.WaitForLeaseBreakAsync(ct);
            OpenCifsClientOpenHandle reader = await b.OpenAsync("f.txt", SmbTestClient.ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
            await notice.WaitAsync(_Heard, ct).ConfigureAwait(false);
            Check.Equal("v3", Encoding.UTF8.GetString(await b.Connection.ReadAsync(reader, 100, 0, 0, ct).ConfigureAwait(false)), "the other node reads what was written under the lease");
            await b.Connection.CloseAsync(reader, false, ct).ConfigureAwait(false);
            await a.CloseAsync(held, ct).ConfigureAwait(false);
        }

        private static async Task NodesOthersAsync(CancellationToken ct)
        {
            await using TwoNodeCluster cluster = await TwoNodesAsync(ct).ConfigureAwait(false);
            using HttpClient http = Rest(cluster.SettingsB);
            using HttpClient holding = Rest(cluster.SettingsA);
            string container = await ShareAsync(cluster.NodeA, holding, ct).ConfigureAwait(false);
            await PutAsync(http, container, "f.txt", "v1", ct).ConfigureAwait(false);
            await using SmbLeaseHolder a = await HoldAsync(cluster.NodeA, cluster.SettingsA, container, ct).ConfigureAwait(false);
            List<string> stale = new List<string>();
            async Task TryAsync(string what, Func<Task> change)
            {
                string? failure = await a.TryAsync(what, "f.txt", _Rh, change, ct).ConfigureAwait(false);
                if (failure != null) stale.Add(failure);
                await PutAsync(http, container, "f.txt", "again", ct).ConfigureAwait(false);
            }
            await TryAsync("a REST write", () => PutAsync(http, container, "f.txt", "v2", ct)).ConfigureAwait(false);
            await TryAsync("a command", () => CommandAsync(http, container, "f.txt", "APPEND", ct, "x")).ConfigureAwait(false);
            await TryAsync("a rename", () => MoveAsync(http, container, "f.txt", "g.txt", ct)).ConfigureAwait(false);
            await TryAsync("a delete", () => DeleteAsync(http, container, "f.txt", ct)).ConfigureAwait(false);
            await TryAsync("the commit of a file write", async () =>
            {
                long id = await a.ObjectIdAsync("f.txt", ct).ConfigureAwait(false);
                await cluster.NodeB.FileData!.WriteAsync(id, 0, Bytes("nfs"), FileWriteStabilityEnum.Unstable, ct).ConfigureAwait(false);
                // No other node sees it before, with or without a cache.
                await cluster.NodeB.FileData!.CommitAsync(id, ct).ConfigureAwait(false);
            }).ConfigureAwait(false);
            None(stale);
        }

        private static async Task NodesDirectoryAsync(CancellationToken ct)
        {
            await using TwoNodeCluster cluster = await TwoNodesAsync(ct).ConfigureAwait(false);
            using HttpClient http = Rest(cluster.SettingsB);
            string container = await ShareAsync(cluster.NodeA, http, ct).ConfigureAwait(false);
            await cluster.NodeB.Smb!.RefreshAsync(ct).ConfigureAwait(false);
            await PutAsync(http, container, "docs/f.txt", "v1", ct).ConfigureAwait(false);
            await using SmbFolderHolder a = await HoldFolderAsync(cluster.NodeA, container, ct).ConfigureAwait(false);
            await using SmbTestClient b = await SmbTestClient.ConnectAsync(cluster.SettingsB.Smb.Port, container, User, Password, ct).ConfigureAwait(false);
            List<string> stale = new List<string>();
            async Task TryAsync(string what, Func<Task> change)
            {
                string? failure = await a.TryAsync(what, "docs", change, ct, false, what.Contains("SMB", StringComparison.Ordinal)).ConfigureAwait(false);
                if (failure != null) stale.Add(failure);
            }
            await TryAsync("a REST create", () => PutAsync(http, container, "docs/new.txt", "1", ct)).ConfigureAwait(false);
            await TryAsync("a REST rename", () => MoveAsync(http, container, "docs/new.txt", "docs/newer.txt", ct)).ConfigureAwait(false);
            await TryAsync("a REST delete", () => DeleteAsync(http, container, "docs/newer.txt", ct)).ConfigureAwait(false);
            await TryAsync("an SMB create", () => b.Share.Files.WriteAllBytesAsync("docs\\smb.txt", Bytes("1"), ct)).ConfigureAwait(false);
            await TryAsync("an SMB delete", () => b.Share.Files.DeleteAsync("docs\\smb.txt", ct)).ConfigureAwait(false);
            None(stale);
        }

        private static async Task NodesLateFlushAsync(CancellationToken ct)
        {
            await using TwoNodeCluster cluster = await TwoNodesAsync(ct, settings => settings.Files.WriteBackMaxAgeMs = FilesSettings.MaxWriteBackAgeMs).ConfigureAwait(false);
            using HttpClient http = Rest(cluster.SettingsA);
            string container = await ShareAsync(cluster.NodeA, http, ct).ConfigureAwait(false);
            await cluster.NodeB.Smb!.RefreshAsync(ct).ConfigureAwait(false);
            await PutAsync(http, container, "f.txt", "v1", ct).ConfigureAwait(false);
            await using SmbTestClient writer = await SmbTestClient.ConnectAsync(cluster.SettingsA.Smb.Port, container, User, Password, ct).ConfigureAwait(false);
            await using SmbLeaseHolder b = await HoldAsync(cluster.NodeB, cluster.SettingsB, container, ct).ConfigureAwait(false);
            OpenCifsClientOpenHandle open = await writer.OpenAsync("f.txt", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
            await writer.Connection.WriteAsync(open, Bytes("v2"), 0, ct).ConfigureAwait(false);
            // Node B grants a lease over what is committed; the write is still in node A's buffer.
            await b.BrokenByAsync("the commit of a buffered write", "f.txt", _Rh, () => cluster.NodeA.FileData!.FlushAllAsync(ct), ct).ConfigureAwait(false);
            await writer.Connection.CloseAsync(open, false, ct).ConfigureAwait(false);
        }

        private static async Task DeadNodeAsync(CancellationToken ct)
        {
            await using TwoNodeCluster cluster = await TwoNodesAsync(ct).ConfigureAwait(false);
            using HttpClient http = Rest(cluster.SettingsB);
            string container = await ShareAsync(cluster.NodeA, http, ct).ConfigureAwait(false);
            await PutAsync(http, container, "f.txt", "v1", ct).ConfigureAwait(false);
            SmbLeaseHolder a = await HoldAsync(cluster.NodeA, cluster.SettingsA, container, ct).ConfigureAwait(false);
            await a.OpenAsync("f.txt", _Rwh, ct).ConfigureAwait(false);
            long id = await a.ObjectIdAsync("f.txt", ct).ConfigureAwait(false);
            DateTime killed = DateTime.UtcNow;
            await cluster.NodeA.Smb!.AbortAsync().ConfigureAwait(false);
            await cluster.NodeA.FileState!.DisposeAsync().ConfigureAwait(false);
            await a.DisposeAsync().ConfigureAwait(false);
            await TestWait.UntilUtcAsync(killed.AddSeconds(_MinimumLeaseSeconds + 1), ct).ConfigureAwait(false);
            Stopwatch watch = Stopwatch.StartNew();
            await PutAsync(http, container, "f.txt", "v2", ct).ConfigureAwait(false);
            Check.True(watch.Elapsed < TimeSpan.FromSeconds(3), "a write does not wait for a node whose lease lapsed: " + watch.Elapsed);
            CifsFileView view = await cluster.NodeB.FileState!.Smb.ReadAsync(new OpenCifsSharedFileKey(a.ContainerId, (ulong)id), ct).ConfigureAwait(false);
            Check.True(view.State.Opens.All(open => open.EffectiveCaching == Smb2LeaseState.None), "nothing is cached any more");
        }

        internal static void Between(TimeSpan took, double least, double most, string what)
        {
            Check.True(took.TotalSeconds >= least && took.TotalSeconds < most, what + " took " + took.TotalSeconds.ToString("0.00", CultureInfo.InvariantCulture) + " s, not " + least.ToString(CultureInfo.InvariantCulture) + " to " + most.ToString(CultureInfo.InvariantCulture));
        }

        // The OpenCIFS client answers a break only while something reads its connection: a test that does not wait for one has a client that ignores it.
        private static async Task NoAnswerAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(ct, settings => settings.Files.RecallTimeoutSeconds = _ShortRecallSeconds).ConfigureAwait(false);
            string container = await ShareAsync(server.Server, server.Client, ct).ConfigureAwait(false);
            await PutAsync(server.Client, container, "f.txt", "v1", ct).ConfigureAwait(false);
            await using SmbLeaseHolder a = await HoldAsync(server.Server, server.Settings!, container, ct).ConfigureAwait(false);
            await a.OpenAsync("f.txt", _Rwh, ct).ConfigureAwait(false);
            long id = await a.ObjectIdAsync("f.txt", ct).ConfigureAwait(false);
            Stopwatch watch = Stopwatch.StartNew();
            await PutAsync(server.Client, container, "f.txt", "v2", ct).ConfigureAwait(false);
            Between(watch.Elapsed, _ShortRecallSeconds - 0.5, _ShortRecallSeconds + 3, "the write");
            Check.Equal(Smb2LeaseState.None, await a.CachingAsync(id, ct).ConfigureAwait(false), "the lease is revoked");
            Check.Equal("v2", await GetAsync(server.Client, container, "f.txt", ct).ConfigureAwait(false), "the write");
            watch.Restart();
            await PutAsync(server.Client, container, "f.txt", "v3", ct).ConfigureAwait(false);
            Between(watch.Elapsed, 0, 1, "the next write");
        }

        private static async Task NodesNoAnswerAsync(CancellationToken ct)
        {
            await using TwoNodeCluster cluster = await TwoNodesAsync(ct, settings => settings.Files.RecallTimeoutSeconds = _ShortRecallSeconds).ConfigureAwait(false);
            using HttpClient http = Rest(cluster.SettingsB);
            string container = await ShareAsync(cluster.NodeA, http, ct).ConfigureAwait(false);
            await PutAsync(http, container, "f.txt", "v1", ct).ConfigureAwait(false);
            await PutAsync(http, container, "g.txt", "v1", ct).ConfigureAwait(false);
            SmbLeaseHolder a = await HoldAsync(cluster.NodeA, cluster.SettingsA, container, ct).ConfigureAwait(false);
            await a.OpenAsync("f.txt", _Rwh, ct).ConfigureAwait(false);
            await a.OpenAsync("g.txt", _Rwh, ct).ConfigureAwait(false);
            long f = await a.ObjectIdAsync("f.txt", ct).ConfigureAwait(false);
            long g = await a.ObjectIdAsync("g.txt", ct).ConfigureAwait(false);
            Stopwatch watch = Stopwatch.StartNew();
            await PutAsync(http, container, "f.txt", "v2", ct).ConfigureAwait(false);
            Between(watch.Elapsed, _ShortRecallSeconds - 0.5, _ShortRecallSeconds + 3, "a write on the other node");
            Check.Equal(Smb2LeaseState.None, await a.CachingAsync(f, ct).ConfigureAwait(false), "the lease is revoked");

            await cluster.NodeA.Smb!.AbortAsync().ConfigureAwait(false);
            await cluster.NodeA.FileState!.DisposeAsync().ConfigureAwait(false);
            watch.Restart();
            await PutAsync(http, container, "g.txt", "v2", ct).ConfigureAwait(false);
            Between(watch.Elapsed, 0, _ShortRecallSeconds + 3, "a write while the dead node's lease still runs");
            CifsFileView view = await cluster.NodeB.FileState!.Smb.ReadAsync(new OpenCifsSharedFileKey(a.ContainerId, (ulong)g), ct).ConfigureAwait(false);
            Check.True(view.State.Opens.All(open => open.EffectiveCaching == Smb2LeaseState.None), "the dead node's lease is revoked");
            await a.DisposeAsync().ConfigureAwait(false);
        }

        private static async Task NodesSmbOffAsync(CancellationToken ct)
        {
            int nodes = 0;
            await using TwoNodeCluster cluster = await TwoNodesAsync(ct, settings => settings.Smb.Enabled = Interlocked.Increment(ref nodes) == 1).ConfigureAwait(false);
            Check.True(cluster.SettingsA.Smb.Enabled && !cluster.SettingsB.Smb.Enabled, "SMB is on on node A only");
            using HttpClient http = Rest(cluster.SettingsB);
            string container = await ShareAsync(cluster.NodeA, http, ct).ConfigureAwait(false);
            await PutAsync(http, container, "f.txt", "v1", ct).ConfigureAwait(false);
            await using SmbLeaseHolder a = await HoldAsync(cluster.NodeA, cluster.SettingsA, container, ct).ConfigureAwait(false);
            await a.BrokenByAsync("a REST write on a node without SMB", "f.txt", _Rh, () => PutAsync(http, container, "f.txt", "v2", ct), ct).ConfigureAwait(false);
            await a.BrokenByAsync("a RESP command on a node without SMB", "f.txt", _Rwh, () => CommandAsync(http, container, "f.txt", "SET", ct, "v3"), ct).ConfigureAwait(false);
        }

        private static async Task SettingAsync(CancellationToken ct)
        {
            FilesSettings files = new FilesSettings();
            Check.Equal(15, files.RecallTimeoutSeconds, "default");
            files.RecallTimeoutSeconds = 0;
            Check.Equal(FilesSettings.MinRecallTimeoutSeconds, files.RecallTimeoutSeconds, "clamped up");
            files.RecallTimeoutSeconds = 1000;
            Check.Equal(FilesSettings.MaxRecallTimeoutSeconds, files.RecallTimeoutSeconds, "clamped down");

            await using RestTestServer server = await StartAsync(ct).ConfigureAwait(false);
            await SendAsync(server.Client, HttpMethod.Put, "/v1.0/admin/settings", "{\"FilesRecallTimeoutSeconds\":7}", ct).ConfigureAwait(false);
            Check.Equal(7, server.Settings!.Files.RecallTimeoutSeconds, "changed live");
            using (HttpResponseMessage refused = await server.Client.PutAsync("/v1.0/admin/settings", new StringContent("{\"FilesRecallTimeoutSeconds\":91}", Encoding.UTF8, _Json), ct).ConfigureAwait(false))
                Check.Equal(400, (int)refused.StatusCode, "out of range");
            Check.Equal(7, server.Settings!.Files.RecallTimeoutSeconds, "unchanged");
        }

        // Statements of one write of each kind: the least of many, as the refresh of the shared containers is sometimes counted too. The time is printed only.
        private static async Task<int[]> CostOnceAsync(DurableNodePair nodes, string what, CancellationToken ct)
        {
            int[] least = new int[_CostNames.Length];
            double[] milliseconds = new double[_CostNames.Length];
            string key = "cost-" + Guid.NewGuid().ToString("N");
            Func<Task>[] calls = new Func<Task>[]
            {
                () => UnifiedStorageSuite.WriteAsync(nodes.Stack1, nodes.Container.Name, key, "two", ct),
                () => EngineScript.ExecuteAsync(nodes.Engine1, nodes.Context(), new string[] { "SET", key + "-s", "1" }, ct),
                () => EngineScript.ExecuteAsync(nodes.Engine1, nodes.Context(), new string[] { "HSET", key + "-h", "f", "1" }, ct)
            };
            for (int i = 0; i < calls.Length; i++)
            {
                await calls[i]().ConfigureAwait(false);
                least[i] = Int32.MaxValue;
                List<double> times = new List<double>();
                for (int run = 0; run < _CostRuns; run++)
                {
                    using (StatementCounter counter = new StatementCounter())
                    {
                        Stopwatch watch = Stopwatch.StartNew();
                        await calls[i]().ConfigureAwait(false);
                        times.Add(watch.Elapsed.TotalMilliseconds);
                        // The replaced file is reclaimed in the background: always counted, not only when the write is slow.
                        await Task.Delay(_SettleMs, ct).ConfigureAwait(false);
                        least[i] = Math.Min(least[i], counter.Count);
                    }
                }
                times.Sort();
                milliseconds[i] = times[times.Count / 2];
            }
            Console.WriteLine("[SmbCaching] " + what + ": " + String.Join("; ", _CostNames.Select((name, i) => name + " " + least[i] + " round trips, median " + milliseconds[i].ToString("0.00", CultureInfo.InvariantCulture) + " ms")));
            return least;
        }

        private static async Task CostAsync(DurableNodePair nodes, CancellationToken ct)
        {
            IMetadataDatabaseDriver db = nodes.Stack1.Db;
            CachingGrantService? before = db.CachingGrants;
            try
            {
                db.CachingGrants = null;
                await CostOnceAsync(nodes, "warm", ct).ConfigureAwait(false);
                int[] off = await CostOnceAsync(nodes, "no recall", ct).ConfigureAwait(false);
                await using (FileStateService state = FileStateService.Create(db, nodes.Stack1.Settings, "cost-" + Guid.NewGuid().ToString("N")))
                {
                    int[] unshared = await CostOnceAsync(nodes, "no share", ct).ConfigureAwait(false);
                    await DurableTestHelper.ExecAsync(db, "INSERT INTO smb_shares (id, name, name_folded, container_id, path, folder_object_id, client_networks, read_only, guest_access, encryption, write_through_always, created_utc, last_update_utc) " +
                        "SELECT 'shr_' || id, id, lower(id), id, '', root_object_id, '{}', false, 'None', 'Off', false, now(), now() FROM containers WHERE id = @p0;", ct, nodes.Container.Id).ConfigureAwait(false);
                    await Task.Delay(PostgresqlCachingGrantIndex.NewShareWait, ct).ConfigureAwait(false);
                    int[] shared = await CostOnceAsync(nodes, "shared", ct).ConfigureAwait(false);
                    for (int i = 0; i < _CostNames.Length; i++)
                    {
                        Check.True(unshared[i] <= off[i], _CostNames[i] + " in a container without a share: " + unshared[i] + " round trips, not " + off[i]);
                        Check.True(shared[i] <= off[i] + 2, _CostNames[i] + " in a shared container: " + shared[i] + " round trips, not " + off[i] + " and two");
                    }
                }
            }
            finally
            {
                db.CachingGrants = before;
            }
        }

        #endregion
    }
}
