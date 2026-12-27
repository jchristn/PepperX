namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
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
    using OpenCIFS.Client;
    using OpenCIFS.Protocol;
    using OpenNFS.Client;
    using OpenNFS.Protocol.V41.Generated;
    using OpenNFS.Server.Delegations;
    using OpenNFS.Server.State;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.FileState;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Settings;
    using PepperX.Server;
    using Test.Shared.FileProtocols;
    using Test.Shared.Suites.EngineContract;
    using Touchstone.Core;

    /// <summary>
    /// NFSv4 delegations, cluster-wide (archive/FILE_PROTOCOLS_PLAN.md FP13): given out to clients that can be called back, when no conflicting
    /// state exists on any node; returned before a change over any protocol, on any node, is answered; clients that do not answer, dead
    /// nodes, withdrawn exports; and what a write costs when nothing is delegated.
    /// </summary>
    public static class NfsDelegationSuite
    {
        #region Public-Members

        /// <summary>
        /// Cases skipped on the Memory target, with the reason.
        /// </summary>
        public static IReadOnlyDictionary<string, string> MemorySkips { get; } = new Dictionary<string, string>
        {
            { "NewExport", _OneNode },
            { "NodesOthers", _OneNode },
            { "NodesFiles", _OneNode },
            { "NodesOpens", _OneNode },
            { "NodesLateFlush", _OneNode },
            { "NodesNoAnswer", _OneNode },
            { "NodesNfsOff", _OneNode },
            { "DeadNode", _OneNode },
            { "Cost", "Memory mode sends no statements" }
        };

        #endregion

        #region Private-Members

        private const string _SuiteId = "NfsDelegation";
        private const string _OneNode = "Two controllers on one database exist only in Durable mode";
        private const string _Loopback = "127.0.0.1";
        private const uint _Read = 1;
        private const uint _Write = 2;
        private const uint _Both = 3;
        private const int _MinimumLeaseSeconds = 15;
        private const int _ShortRecallSeconds = 2;
        private const int _CostRuns = 50;
        private const int _SettleMs = 25;
        private static readonly TimeSpan _Soon = TimeSpan.FromSeconds(10);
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
                displayName: "File protocols: NFSv4 delegations, recalled from every protocol and node",
                cases: new List<TestCaseDescriptor>
                {
                    Case("Grants", "NFSv4.1 and 4.2 clients get read delegations for opens that only read, and no write delegations", GrantsAsync),
                    Case("NoBackChannel", "A client that cannot be called back gets no delegation, and works", NoBackChannelAsync),
                    Case("Version40", "An NFSv4.0 client gets a delegation only with a callback address that answers, and returns it when recalled", Version40Async),
                    Case("NotGranted", "Nothing is delegated while another client writes, denies reads, or locks bytes, over any protocol", NotGrantedAsync),
                    Case("ObjectWrites", "REST, S3, WebSocket, and MCP writes, copies, and deletes recall a delegation", ObjectWritesAsync),
                    Case("DataTypeCommands", "RESP writes, MULTI, and scripts recall a delegation; reads do not", DataTypeCommandsAsync),
                    Case("Files", "The filesystem API's and NFSv3 clients' writes, attributes, renames, and removals recall a delegation", FilesAsync),
                    Case("Smb", "SMB opens to write, writes, renames, and deletes recall a delegation; opens to read do not", SmbAsync),
                    Case("Opens", "An NFSv4 open to write is told to wait until the delegation is returned", OpensAsync),
                    Case("Locks", "Exclusive locks over NLM, the filesystem API, and SMB recall a delegation", LocksAsync),
                    Case("Background", "Expiry, a snapshot rollback, and a folder rename recall delegations", BackgroundAsync),
                    Case("Buffered", "The commit of buffered writes leaves the delegations of its own node, whose clients read the buffer", BufferedAsync),
                    Case("NoAnswer", "A client that does not answer holds a write up for the recall timeout at most", NoAnswerAsync),
                    Case("Withdrawn", "A changed or deleted export takes its delegations back", WithdrawnAsync),
                    Case("NewExport", "A new export delegates nothing until every node knows of it", NewExportAsync),
                    Case("NodesOthers", "REST and data-type changes on one node recall a delegation held on another", NodesOthersAsync),
                    Case("NodesFiles", "NFS and SMB changes on one node recall a delegation held on another", NodesFilesAsync),
                    Case("NodesOpens", "NFSv4.0 and 4.1 opens to write on one node recall a delegation held on another", NodesOpensAsync),
                    Case("NodesLateFlush", "Writes buffered on one node recall the delegation another node gave out meanwhile, when they commit", NodesLateFlushAsync),
                    Case("NodesNoAnswer", "A client of another node that does not answer, and one whose node died", NodesNoAnswerAsync),
                    Case("NodesNfsOff", "A node with NFS off recalls the delegations of the others", NodesNfsOffAsync),
                    Case("DeadNode", "A dead node's delegations end with its lease, and its clients reclaim their opens on another", DeadNodeAsync),
                    DurableNodePair.Case(_SuiteId, "Cost", "Cost Writes take no round trip more in a container without an export, two at most in an exported one, and an export adds none to a share", CostAsync)
                });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string caseId, string displayName, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(_SuiteId, caseId, caseId + " " + displayName, body);
        }

        // Every protocol on one node.
        private static async Task<RestTestServer> StartAsync(CancellationToken ct, Action<PepperXSettings>? more = null)
        {
            RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, true, true, true, settings =>
            {
                NfsNodeSuite.EnableNfs(settings);
                SmbCachingSuite.Enable(settings);
                more?.Invoke(settings);
            }, ct).ConfigureAwait(false);
            await server.Server.SmbAccounts!.CreateAsync(new SmbAccountRequest { Name = SmbCachingSuite.User, Password = SmbCachingSuite.Password }, ct).ConfigureAwait(false);
            return server;
        }

        // A container that is shared and exported, with docs/f.txt.
        private static async Task<string> ContainerAsync(PepperXServer server, HttpClient http, CancellationToken ct)
        {
            string container = await SmbCachingSuite.ShareAsync(server, http, ct).ConfigureAwait(false);
            await ExportAsync(server, container, ct).ConfigureAwait(false);
            await SmbCachingSuite.PutAsync(http, container, "docs/f.txt", "v1", ct).ConfigureAwait(false);
            return container;
        }

        private static Task<NfsExport> ExportAsync(PepperXServer server, string container, CancellationToken ct)
        {
            return server.NfsExports!.CreateAsync(new NfsExportRequest { Name = container, ContainerName = container, ClientNetworks = new List<string> { _Loopback }, Squash = NfsSquashEnum.None }, ct);
        }

        private static Task<NfsDelegationHolder> HoldAsync(RestTestServer server, string container, CancellationToken ct, NfsRecallAnswerEnum answer = NfsRecallAnswerEnum.Return)
        {
            return NfsDelegationHolder.ConnectAsync(server.Server, server.Settings!.Nfs.Port, container, ct, answer);
        }

        private static Task<NfsTestMount> MountAsync(PepperXSettings settings, string container, CancellationToken ct)
        {
            return NfsTestMount.MountAsync(_Loopback, settings.Nfs.Port, settings.Nfs.MountPort, "/" + container, 0, 0, ct);
        }

        private static Task<SmbTestClient> SmbAsync(PepperXSettings settings, string container, CancellationToken ct)
        {
            return SmbTestClient.ConnectAsync(settings.Smb.Port, container, SmbCachingSuite.User, SmbCachingSuite.Password, ct);
        }

        private static async Task<long> ObjectIdAsync(PepperXServer server, string container, string path, CancellationToken ct)
        {
            return (await server.FileSystem!.ResolveAsync(container, path, false, ct).ConfigureAwait(false)).Object.ObjectId;
        }

        private static async Task<string> ContainerIdAsync(PepperXServer server, string container, CancellationToken ct)
        {
            return (await server.NfsExports!.ServedAsync(ct).ConfigureAwait(false)).First(export => export.ContainerName == container).ContainerId;
        }

        private static void None(List<string> stale)
        {
            Check.True(stale.Count == 0, "no delegation outlives a change (" + stale.Count + "): " + String.Join(" | ", stale));
        }

        // Runs one change after another against a delegation of docs/f.txt.
        private static Func<string, Func<Task>, Task> Trier(NfsDelegationHolder holder, HttpClient http, string container, List<string> stale, CancellationToken ct, string path = "docs/f.txt")
        {
            return async (what, change) =>
            {
                // The client still has a delegation that was not recalled, and gets no other: what follows would only wait for one.
                if (stale.Count > 0) return;
                string? failure = await holder.TryAsync(what, path, change, ct).ConfigureAwait(false);
                if (failure != null) stale.Add(failure);
                await SmbCachingSuite.PutAsync(http, container, path, "again", ct).ConfigureAwait(false);
            };
        }

        private static async Task GrantsAsync(CancellationToken ct)
        {
            await using NfsNode node = await NfsNode.StartAsync(ct).ConfigureAwait(false);
            for (uint minor = 1; minor <= 2; minor++)
            {
                await using NfsDelegationHolder a = await NfsDelegationHolder.ConnectAsync(node.Server.Server, node.NfsPort, node.Container, ct, NfsRecallAnswerEnum.Return, minor).ConfigureAwait(false);
                NfsDelegatedOpen held = await a.HoldAsync("docs/readme.txt", ct).ConfigureAwait(false);
                Check.False(held.IsWrite, "v4." + minor + ": a read delegation");
                Check.Equal(1, await a.StoredAsync(ct).ConfigureAwait(false), "v4." + minor + ": the state store has it");
                Check.Equal("readme", (await a.Client.ReadAsync(held, ct, held.Delegation).ConfigureAwait(false)).Text, "v4." + minor + ": the client reads under it");

                await using NfsDelegationHolder b = await NfsDelegationHolder.ConnectAsync(node.Server.Server, node.NfsPort, node.Container, ct, NfsRecallAnswerEnum.Return, minor).ConfigureAwait(false);
                NfsDelegatedOpen other = await b.HoldAsync("docs/readme.txt", ct).ConfigureAwait(false);
                Check.Equal(2, await a.StoredAsync(ct).ConfigureAwait(false), "v4." + minor + ": two clients may read");
                Check.Equal(nfsstat4.NFS4_OK, await a.Client.ReturnAsync(held, ct).ConfigureAwait(false), "a return");
                Check.Equal(nfsstat4.NFS4_OK, await b.Client.ReturnAsync(other, ct).ConfigureAwait(false), "the other's");
                Check.Equal(0, await a.StoredAsync(ct).ConfigureAwait(false), "v4." + minor + ": none is left");

                foreach (uint access in new uint[] { _Write, _Both })
                {
                    NfsDelegatedOpen writes = await a.Client.OpenAsync(node.ExportName + "/docs/readme.txt", access, ct).ConfigureAwait(false);
                    Check.Equal(nfsstat4.NFS4_OK, writes.Status, "an open for " + access);
                    Check.True(writes.Delegation == null, "v4." + minor + ": no write delegation for access " + access);
                    await a.Client.CloseAsync(writes, ct).ConfigureAwait(false);
                }
            }
        }

        private static async Task NoBackChannelAsync(CancellationToken ct)
        {
            await using NfsNode node = await NfsNode.StartAsync(ct).ConfigureAwait(false);
            await using NfsDelegationHolder reachable = await NfsDelegationHolder.ConnectAsync(node.Server.Server, node.NfsPort, node.Container, ct).ConfigureAwait(false);
            await reachable.HoldAsync("docs/readme.txt", ct).ConfigureAwait(false);
            await using NfsDelegationClient without = await NfsDelegationClient.ConnectAsync(node.NfsPort, ct, backChannel: false).ConfigureAwait(false);
            await using NfsDelegationClient silent = await NfsDelegationClient.ConnectAsync(node.NfsPort, ct, answer: NfsRecallAnswerEnum.Silent).ConfigureAwait(false);
            foreach (NfsDelegationClient client in new NfsDelegationClient[] { without, silent })
            {
                string which = ReferenceEquals(client, without) ? "without a back channel" : "whose back channel is silent";
                NfsDelegatedOpen open = await client.OpenAsync(node.ExportName + "/docs/readme.txt", _Read, ct).ConfigureAwait(false);
                Check.Equal(nfsstat4.NFS4_OK, open.Status, "an open of a client " + which);
                Check.True(open.Delegation == null, "a client " + which + " gets no delegation");
                Check.Equal("readme", (await client.ReadAsync(open, ct).ConfigureAwait(false)).Text, "a client " + which + " reads");
                await client.CloseAsync(open, ct).ConfigureAwait(false);
            }
        }

        private static async Task Version40Async(CancellationToken ct)
        {
            await using NfsNode node = await NfsNode.StartAsync(ct).ConfigureAwait(false);
            await using NfsTestMount mount = await node.MountAsync(0, 0, ct).ConfigureAwait(false);
            await using NfsTestMount returning = await node.MountAsync(0, 0, ct).ConfigureAwait(false);
            await using NfsV40CallbackListener listener = new NfsV40CallbackListener();
            TaskCompletionSource<OpenNfsV40Status> returned = new TaskCompletionSource<OpenNfsV40Status>(TaskCreationOptions.RunContinuationsAsynchronously);

            NfsV40TestClient plain = await NfsV40TestClient.StartAsync(mount.Client, "plain40", node.ExportName + "/docs", ct).ConfigureAwait(false);
            (OpenNfsV40Status status, OpenNfsV40StateId? state) = await plain.OpenAsync("readme.txt", OpenNfsV40ShareAccess.Read, OpenNfsV40ShareDeny.None, ct).ConfigureAwait(false);
            Check.Equal(OpenNfsV40Status.Ok, status, "an open without a callback address");
            Check.True(plain.Delegation == null, "a client without a callback address gets no delegation");
            NfsV40TestClient unreachable = await NfsV40TestClient.StartAsync(mount.Client, "unreachable40", node.ExportName + "/docs", ct, "127.0.0.1.0.1").ConfigureAwait(false);
            await unreachable.OpenAsync("readme.txt", OpenNfsV40ShareAccess.Read, OpenNfsV40ShareDeny.None, ct).ConfigureAwait(false);
            Check.True(unreachable.Delegation == null, "a client behind an address nobody answers at gets none either");

            NfsV40TestClient called = await NfsV40TestClient.StartAsync(mount.Client, "called40", node.ExportName + "/docs", ct, listener.UniversalAddress).ConfigureAwait(false);
            bool granted = await TestWait.UntilAsync(async () =>
            {
                (OpenNfsV40Status opened, OpenNfsV40StateId? held) = await called.OpenAsync("readme.txt", OpenNfsV40ShareAccess.Read, OpenNfsV40ShareDeny.None, ct).ConfigureAwait(false);
                return called.Delegation != null;
            }, ct, _Soon).ConfigureAwait(false);
            Check.True(granted, "a client whose callback address answers gets one");
            Check.Equal(OpenNfsV40DelegationType.Read, called.Delegation!.DelegationType, "a read delegation");
            listener.OnRecall = async (file, stateId) => returned.TrySetResult((await returning.Client.Files.ReturnDelegationV40Async(file, called.Delegation!.StateId, ct).ConfigureAwait(false)).Status);
            Stopwatch watch = Stopwatch.StartNew();
            await NfsNodeSuite.PutObjectAsync(node, "docs/readme.txt", "after", ct).ConfigureAwait(false);
            Check.True(returned.Task.IsCompleted, "the write waited for the return");
            Check.Equal(OpenNfsV40Status.Ok, await returned.Task.ConfigureAwait(false), "DELEGRETURN");
            SmbCachingSuite.Between(watch.Elapsed, 0, 5, "the write");
        }

        private static async Task NotGrantedAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(ct).ConfigureAwait(false);
            string container = await ContainerAsync(server.Server, server.Client, ct).ConfigureAwait(false);
            PepperXSettings settings = server.Settings!;
            await using NfsDelegationHolder a = await HoldAsync(server, container, ct).ConfigureAwait(false);
            await using NfsDelegationClient other = await NfsDelegationClient.ConnectAsync(settings.Nfs.Port, ct).ConfigureAwait(false);
            await using SmbTestClient smb = await SmbAsync(settings, container, ct).ConfigureAwait(false);
            await using SmbLeaseHolder leases = await SmbCachingSuite.HoldAsync(server.Server, settings, container, ct).ConfigureAwait(false);
            await using NfsTestMount mount = await MountAsync(settings, container, ct).ConfigureAwait(false);
            await using NfsLockClient nlm = await NfsLockClient.ConnectAsync(_Loopback, settings.Nfs.LockManagerPort, ct).ConfigureAwait(false);
            byte[] handle = (await mount.HandleAsync("docs/f.txt", ct).ConfigureAwait(false)).Handle!;
            long id = await ObjectIdAsync(server.Server, container, "docs/f.txt", ct).ConfigureAwait(false);
            string path = container + "/docs/f.txt";
            List<string> wrong = new List<string>();
            async Task WhileAsync(string what, Func<Task> end, bool granted = false)
            {
                NfsDelegatedOpen open = await a.Client.OpenAsync(path, _Read, ct).ConfigureAwait(false);
                if (open.Status == nfsstat4.NFS4_OK)
                {
                    await a.Client.CloseAsync(open, ct).ConfigureAwait(false);
                    if (open.Delegation != null != granted) wrong.Add(what + (granted ? " kept a file from being delegated" : " did not keep a file from being delegated"));
                    if (open.Delegation != null) await a.Client.ReturnAsync(open, ct).ConfigureAwait(false);
                }
                await end().ConfigureAwait(false);
                // And afterwards it is.
                await a.Client.ReturnAsync(await a.HoldAsync("docs/f.txt", ct).ConfigureAwait(false), ct).ConfigureAwait(false);
            }

            NfsDelegatedOpen writer = await other.OpenAsync(path, _Write, ct).ConfigureAwait(false);
            await WhileAsync("another NFSv4 client's open to write", () => other.CloseAsync(writer, ct)).ConfigureAwait(false);
            OpenCifsClientOpenHandle open = await smb.OpenAsync("docs/f.txt", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
            await WhileAsync("an SMB open to write", () => smb.Connection.CloseAsync(open, false, ct)).ConfigureAwait(false);
            OpenCifsClientOpenHandle read = await smb.OpenAsync("docs/f.txt", SmbTestClient.ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
            await WhileAsync("an SMB open to read", () => smb.Connection.CloseAsync(read, false, ct), true).ConfigureAwait(false);
            Smb2LeaseState reads = Smb2LeaseState.ReadCaching | Smb2LeaseState.HandleCaching;
            OpenCifsClientOpenHandle caching = await leases.OpenAsync("docs/f.txt", reads, ct).ConfigureAwait(false);
            await WhileAsync("an SMB lease to cache reads", () => leases.CloseAsync(caching, ct), true).ConfigureAwait(false);
            OpenCifsClientOpenHandle back = await leases.OpenAsync("docs/f.txt", reads | Smb2LeaseState.WriteCaching, ct).ConfigureAwait(false);
            await WhileAsync("an SMB lease to cache writes", () => leases.CloseAsync(back, ct)).ConfigureAwait(false);
            Check.Equal(OpenNfsNlmV4Status.Granted, await nlm.LockAsync(handle, "host", 1, 0, 10, true, false, ct).ConfigureAwait(false), "an NLM lock");
            await WhileAsync("an exclusive NLM lock", () => nlm.UnlockAsync(handle, "host", 1, 0, 10, ct)).ConfigureAwait(false);
            Check.Equal(OpenNfsNlmV4Status.Granted, await nlm.LockAsync(handle, "host", 1, 0, 10, false, false, ct).ConfigureAwait(false), "a shared NLM lock");
            await WhileAsync("a shared NLM lock", () => nlm.UnlockAsync(handle, "host", 1, 0, 10, ct), true).ConfigureAwait(false);
            FileLock held = await server.Server.FileSystem!.AcquireLockAsync(container, new FileLockRequest { ObjectId = id, ClientId = "api", Owner = "o" }, ct).ConfigureAwait(false);
            await WhileAsync("an exclusive lock of the filesystem API", () => server.Server.FileSystem!.ReleaseLockAsync(container, held.LockId, ct)).ConfigureAwait(false);
            FileOpen denies = await server.Server.FileSystem!.OpenAsync(container, new FileOpenRequest { ObjectId = id, ClientId = "api", Access = FileShareModeEnum.Both }, ct).ConfigureAwait(false);
            await WhileAsync("an open to write of the filesystem API", () => server.Server.FileSystem!.CloseAsync(container, denies.OpenId, ct)).ConfigureAwait(false);
            Check.True(wrong.Count == 0, String.Join(" | ", wrong));
        }

        private static async Task ObjectWritesAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(ct).ConfigureAwait(false);
            HttpClient http = server.Client;
            string container = await ContainerAsync(server.Server, http, ct).ConfigureAwait(false);
            await SmbCachingSuite.PutAsync(http, container, "docs/source.txt", "source", ct).ConfigureAwait(false);
            await using NfsDelegationHolder a = await HoldAsync(server, container, ct).ConfigureAwait(false);
            List<string> stale = new List<string>();
            Func<string, Func<Task>, Task> tryAsync = Trier(a, http, container, stale, ct);

            await tryAsync("a REST write", () => SmbCachingSuite.PutAsync(http, container, "docs/f.txt", "v2", ct)).ConfigureAwait(false);
            await tryAsync("a REST delete", () => SmbCachingSuite.DeleteAsync(http, container, "docs/f.txt", ct)).ConfigureAwait(false);
            string? read = await a.TryAsync("a REST read", "docs/f.txt", () => SmbCachingSuite.GetAsync(http, container, "docs/f.txt", ct), ct, true).ConfigureAwait(false);
            if (read != null) stale.Add(read);

            AmazonS3Config config = new AmazonS3Config { ServiceURL = server.S3ServiceUrl, ForcePathStyle = true, AuthenticationRegion = "us-east-1" };
            using (AmazonS3Client s3 = new AmazonS3Client(new BasicAWSCredentials("pepperx", "pepperx"), config))
            {
                await tryAsync("an S3 write", () => s3.PutObjectAsync(new PutObjectRequest { BucketName = container, Key = "docs/f.txt", ContentBody = "s3" }, ct)).ConfigureAwait(false);
                await tryAsync("an S3 copy", () => s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = container, SourceKey = "docs/source.txt", DestinationBucket = container, DestinationKey = "docs/f.txt" }, ct)).ConfigureAwait(false);
                await tryAsync("an S3 multipart upload", async () =>
                {
                    InitiateMultipartUploadResponse started = await s3.InitiateMultipartUploadAsync(container, "docs/f.txt", ct).ConfigureAwait(false);
                    UploadPartResponse part = await s3.UploadPartAsync(new UploadPartRequest { BucketName = container, Key = "docs/f.txt", UploadId = started.UploadId, PartNumber = 1, InputStream = new MemoryStream(SmbCachingSuite.Bytes("part")) }, ct).ConfigureAwait(false);
                    await s3.CompleteMultipartUploadAsync(new Amazon.S3.Model.CompleteMultipartUploadRequest { BucketName = container, Key = "docs/f.txt", UploadId = started.UploadId, PartETags = new List<PartETag> { new PartETag(1, part.ETag) } }, ct).ConfigureAwait(false);
                }).ConfigureAwait(false);
                await tryAsync("an S3 delete", () => s3.DeleteObjectAsync(container, "docs/f.txt", ct)).ConfigureAwait(false);
            }

            using (ClientWebSocket ws = await AnalyticsTestApi.WebsocketAsync(server, ct).ConfigureAwait(false))
            {
                await tryAsync("a WebSocket write", async () =>
                {
                    JsonElement reply = await AnalyticsTestApi.WsCallAsync(ws, "{\"RequestId\":\"1\",\"Operation\":\"ObjectWrite\",\"Container\":\"" + container + "\",\"Key\":\"docs/f.txt\",\"Body\":{\"DataBase64\":\"d3M=\"}}", ct).ConfigureAwait(false);
                    Check.True(reply.GetProperty("Success").GetBoolean(), "WebSocket write: " + reply.GetRawText());
                }).ConfigureAwait(false);
            }

            await tryAsync("an MCP write", async () =>
            {
                string reply = await AnalyticsTestApi.McpTcpAsync(server, "pepperx_object_write", "{\"container\":\"" + container + "\",\"key\":\"docs/f.txt\",\"dataBase64\":\"aGk=\"}", ct).ConfigureAwait(false);
                Check.False(reply.Contains("\"isError\":true", StringComparison.Ordinal), "MCP write: " + reply);
            }).ConfigureAwait(false);
            None(stale);
        }

        private static async Task DataTypeCommandsAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(ct).ConfigureAwait(false);
            string container = await ContainerAsync(server.Server, server.Client, ct).ConfigureAwait(false);
            await using NfsDelegationHolder a = await HoldAsync(server, container, ct).ConfigureAwait(false);
            List<string> stale = new List<string>();
            using (RawResp resp = await AnalyticsTestApi.RespAsync(server, ct).ConfigureAwait(false))
            {
                Check.Equal("+OK\r\n", await resp.CommandAsync("PEPPERX.SELECT", container).ConfigureAwait(false), "PEPPERX.SELECT");
                async Task RunAsync(params string[] command)
                {
                    string reply = await resp.CommandAsync(command).ConfigureAwait(false);
                    Check.False(reply.StartsWith('-'), String.Join(' ', command) + ": " + reply);
                }
                Func<string, Func<Task>, Task> tryAsync = Trier(a, server.Client, container, stale, ct);
                await tryAsync("SET", () => RunAsync("SET", "docs/f.txt", "v2")).ConfigureAwait(false);
                await tryAsync("APPEND", () => RunAsync("APPEND", "docs/f.txt", "more")).ConfigureAwait(false);
                await tryAsync("DEL", () => RunAsync("DEL", "docs/f.txt")).ConfigureAwait(false);
                await tryAsync("RENAME", () => RunAsync("RENAME", "docs/f.txt", "docs/g.txt")).ConfigureAwait(false);
                await tryAsync("MULTI", async () =>
                {
                    await RunAsync("MULTI").ConfigureAwait(false);
                    await RunAsync("SET", "docs/f.txt", "multi").ConfigureAwait(false);
                    await RunAsync("EXEC").ConfigureAwait(false);
                }).ConfigureAwait(false);
                await tryAsync("a script", () => RunAsync("EVAL", "return redis.call('SET', KEYS[1], 'script')", "1", "docs/f.txt")).ConfigureAwait(false);
                string? read = await a.TryAsync("GET", "docs/f.txt", () => RunAsync("GET", "docs/f.txt"), ct, true).ConfigureAwait(false);
                if (read != null) stale.Add(read);
            }
            None(stale);
        }

        private static async Task FilesAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(ct).ConfigureAwait(false);
            HttpClient http = server.Client;
            string container = await ContainerAsync(server.Server, http, ct).ConfigureAwait(false);
            await using NfsDelegationHolder a = await HoldAsync(server, container, ct).ConfigureAwait(false);
            await using NfsTestMount nfs = await MountAsync(server.Settings!, container, ct).ConfigureAwait(false);
            List<string> stale = new List<string>();
            Func<string, Func<Task>, Task> tryAsync = Trier(a, http, container, stale, ct);
            await tryAsync("a rename away", () => SmbCachingSuite.MoveAsync(http, container, "docs/f.txt", "docs/moved.txt", ct)).ConfigureAwait(false);
            await tryAsync("a rename over it", () => SmbCachingSuite.MoveAsync(http, container, "docs/moved.txt", "docs/f.txt", ct, true)).ConfigureAwait(false);
            await tryAsync("a truncation", async () => await server.Server.FileData!.SetSizeAsync(await ObjectIdAsync(server.Server, container, "docs/f.txt", ct).ConfigureAwait(false), 1, ct).ConfigureAwait(false)).ConfigureAwait(false);
            await tryAsync("new attributes", async () => await server.Server.FileSystem!.UpdateAttributesAsync(container, await ObjectIdAsync(server.Server, container, "docs/f.txt", ct).ConfigureAwait(false), new FileAttributesUpdate { Mode = "0600" }, null, ct).ConfigureAwait(false)).ConfigureAwait(false);
            await tryAsync("an NFSv3 write", async () => Ok(await nfs.WriteAsync("docs/f.txt", 0, SmbCachingSuite.Bytes("v3"), OpenNfsWriteStability.Unstable, ct).ConfigureAwait(false))).ConfigureAwait(false);
            await tryAsync("a stable NFSv3 write", async () => Ok(await nfs.WriteAsync("docs/f.txt", 0, SmbCachingSuite.Bytes("v3"), OpenNfsWriteStability.FileSync, ct).ConfigureAwait(false))).ConfigureAwait(false);
            await tryAsync("an NFSv3 SETATTR", async () => Ok(await nfs.SetAttributesAsync("docs/f.txt", new OpenNfsV3SetAttributes(mode: 384U), ct).ConfigureAwait(false))).ConfigureAwait(false);
            await tryAsync("an NFSv3 rename", async () => Ok(await nfs.RenameAsync("docs/f.txt", "docs/g.txt", ct).ConfigureAwait(false))).ConfigureAwait(false);
            await tryAsync("an NFSv3 remove", async () => Ok(await nfs.RemoveAsync("docs/f.txt", ct).ConfigureAwait(false))).ConfigureAwait(false);
            string? read = await a.TryAsync("an NFSv3 read", "docs/f.txt", () => nfs.ReadAllAsync("docs/f.txt", ct), ct, true).ConfigureAwait(false);
            if (read != null) stale.Add(read);
            None(stale);
        }

        private static void Ok(NfsTestResult result)
        {
            Check.Equal(OpenNfsV3Status.Ok, result.Status, "NFSv3");
        }

        private static async Task SmbAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(ct).ConfigureAwait(false);
            string container = await ContainerAsync(server.Server, server.Client, ct).ConfigureAwait(false);
            await using NfsDelegationHolder a = await HoldAsync(server, container, ct).ConfigureAwait(false);
            await using SmbTestClient smb = await SmbAsync(server.Settings!, container, ct).ConfigureAwait(false);
            List<string> stale = new List<string>();
            await SmbChangesAsync(Trier(a, server.Client, container, stale, ct), smb, ct).ConfigureAwait(false);
            string? read = await a.TryAsync("an SMB read", "docs/f.txt", () => smb.Share.Files.ReadAllBytesAsync("docs\\f.txt", ct), ct, true).ConfigureAwait(false);
            if (read != null) stale.Add(read);
            None(stale);
        }

        private static async Task SmbChangesAsync(Func<string, Func<Task>, Task> tryAsync, SmbTestClient smb, CancellationToken ct)
        {
            await tryAsync("an SMB open to write", async () =>
            {
                OpenCifsClientOpenHandle open = await smb.OpenAsync("docs/f.txt", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
                await smb.Connection.CloseAsync(open, false, ct).ConfigureAwait(false);
            }).ConfigureAwait(false);
            await tryAsync("an SMB open that nobody else may read beside", async () =>
            {
                OpenCifsClientOpenHandle open = await smb.OpenAsync("docs/f.txt", SmbTestClient.ReadOnly, SmbTestClient.ShareNone, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
                await smb.Connection.CloseAsync(open, false, ct).ConfigureAwait(false);
            }).ConfigureAwait(false);
            await tryAsync("an SMB write", () => smb.WriteAtAsync("docs/f.txt", 0, SmbCachingSuite.Bytes("smb"), ct)).ConfigureAwait(false);
            await tryAsync("an SMB rename", () => smb.Share.Files.RenameAsync("docs\\f.txt", "docs\\g" + Guid.NewGuid().ToString("N") + ".txt", cancellationToken: ct)).ConfigureAwait(false);
            await tryAsync("an SMB delete", () => smb.Share.Files.DeleteAsync("docs\\f.txt", ct)).ConfigureAwait(false);
        }

        // Opens until the server no longer says to wait; tells how often it did.
        private static async Task<int> OpenAsync(NfsDelegationClient client, string path, CancellationToken ct)
        {
            Stopwatch watch = Stopwatch.StartNew();
            int waits = 0;
            while (true)
            {
                NfsDelegatedOpen open = await client.OpenAsync(path, _Write, ct).ConfigureAwait(false);
                if (open.Status == nfsstat4.NFS4_OK)
                {
                    await client.CloseAsync(open, ct).ConfigureAwait(false);
                    SmbCachingSuite.Between(watch.Elapsed, 0, 5, "an open that waits for a delegation");
                    return waits;
                }
                Check.Equal(nfsstat4.NFS4ERR_DELAY, open.Status, "an open to write of a delegated file");
                waits++;
                Check.True(watch.Elapsed < TimeSpan.FromSeconds(30), "the open is still told to wait after " + watch.Elapsed);
                await Task.Delay(50, ct).ConfigureAwait(false);
            }
        }

        private static async Task<int> OpenAsync(NfsV40TestClient client, CancellationToken ct)
        {
            Stopwatch watch = Stopwatch.StartNew();
            int waits = 0;
            while (true)
            {
                (OpenNfsV40Status status, OpenNfsV40StateId? state) = await client.OpenAsync("f.txt", OpenNfsV40ShareAccess.Write, OpenNfsV40ShareDeny.None, ct).ConfigureAwait(false);
                if (status == OpenNfsV40Status.Ok)
                {
                    SmbCachingSuite.Between(watch.Elapsed, 0, 5, "an NFSv4.0 open that waits for a delegation");
                    await client.CloseAsync(state!.FileHandle.ToArray(), state, ct).ConfigureAwait(false);
                    return waits;
                }
                Check.Equal(OpenNfsV40Status.Delay, status, "an NFSv4.0 open to write of a delegated file");
                waits++;
                Check.True(watch.Elapsed < TimeSpan.FromSeconds(30), "the NFSv4.0 open is still told to wait after " + watch.Elapsed);
                await Task.Delay(50, ct).ConfigureAwait(false);
            }
        }

        private static async Task OpensAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(ct).ConfigureAwait(false);
            string container = await ContainerAsync(server.Server, server.Client, ct).ConfigureAwait(false);
            await using NfsDelegationHolder a = await HoldAsync(server, container, ct).ConfigureAwait(false);
            await using NfsDelegationClient b = await NfsDelegationClient.ConnectAsync(server.Settings!.Nfs.Port, ct).ConfigureAwait(false);
            await using NfsTestMount mount = await MountAsync(server.Settings!, container, ct).ConfigureAwait(false);
            NfsV40TestClient c = await NfsV40TestClient.StartAsync(mount.Client, "opens40", container + "/docs", ct).ConfigureAwait(false);
            long id = await ObjectIdAsync(server.Server, container, "docs/f.txt", ct).ConfigureAwait(false);
            List<string> stale = new List<string>();
            Func<string, Func<Task>, Task> tryAsync = Trier(a, server.Client, container, stale, ct);
            await tryAsync("an NFSv4.1 open to write", () => OpenAsync(b, container + "/docs/f.txt", ct)).ConfigureAwait(false);
            await tryAsync("an NFSv4.0 open to write", () => OpenAsync(c, ct)).ConfigureAwait(false);
            await tryAsync("an open to write of the filesystem API", async () =>
            {
                FileOpen open = await server.Server.FileSystem!.OpenAsync(container, new FileOpenRequest { ObjectId = id, ClientId = "api", Access = FileShareModeEnum.Write }, ct).ConfigureAwait(false);
                await server.Server.FileSystem!.CloseAsync(container, open.OpenId, ct).ConfigureAwait(false);
            }).ConfigureAwait(false);
            None(stale);
        }

        private static async Task LocksAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(ct).ConfigureAwait(false);
            string container = await ContainerAsync(server.Server, server.Client, ct).ConfigureAwait(false);
            PepperXSettings settings = server.Settings!;
            await using NfsDelegationHolder a = await HoldAsync(server, container, ct).ConfigureAwait(false);
            await using NfsTestMount mount = await MountAsync(settings, container, ct).ConfigureAwait(false);
            await using NfsLockClient nlm = await NfsLockClient.ConnectAsync(_Loopback, settings.Nfs.LockManagerPort, ct).ConfigureAwait(false);
            await using SmbTestClient smb = await SmbAsync(settings, container, ct).ConfigureAwait(false);
            byte[] handle = (await mount.HandleAsync("docs/f.txt", ct).ConfigureAwait(false)).Handle!;
            long id = await ObjectIdAsync(server.Server, container, "docs/f.txt", ct).ConfigureAwait(false);
            OpenCifsClientOpenHandle open = await smb.OpenAsync("docs/f.txt", SmbTestClient.ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
            List<string> stale = new List<string>();
            async Task TryAsync(string what, Func<Task> take, Func<Task> release, bool kept = false)
            {
                string? failure = await a.TryAsync(what, "docs/f.txt", take, ct, kept).ConfigureAwait(false);
                if (failure != null) stale.Add(failure);
                await release().ConfigureAwait(false);
            }
            async Task NlmAsync(bool exclusive)
            {
                Check.Equal(OpenNfsNlmV4Status.Granted, await nlm.LockAsync(handle, "host", 1, 0, 10, exclusive, false, ct).ConfigureAwait(false), "an NLM lock");
            }
            Smb2LockElement[] Range(Smb2LockFlags flags) => new Smb2LockElement[] { new Smb2LockElement { Offset = 50, Length = 5, Flags = flags } };
            FileLock? held = null;
            await TryAsync("an exclusive NLM lock", () => NlmAsync(true), () => nlm.UnlockAsync(handle, "host", 1, 0, 10, ct)).ConfigureAwait(false);
            await TryAsync("a shared NLM lock", () => NlmAsync(false), () => nlm.UnlockAsync(handle, "host", 1, 0, 10, ct), true).ConfigureAwait(false);
            await TryAsync("an exclusive lock of the filesystem API", async () => held = await server.Server.FileSystem!.AcquireLockAsync(container, new FileLockRequest { ObjectId = id, ClientId = "api", Owner = "o" }, ct).ConfigureAwait(false),
                () => server.Server.FileSystem!.ReleaseLockAsync(container, held!.LockId, ct)).ConfigureAwait(false);
            await TryAsync("an exclusive SMB lock", () => smb.Connection.LockAsync(open, Range(Smb2LockFlags.ExclusiveLock | Smb2LockFlags.FailImmediately), ct), () => smb.Connection.LockAsync(open, Range(Smb2LockFlags.Unlock), ct)).ConfigureAwait(false);
            await smb.Connection.CloseAsync(open, false, ct).ConfigureAwait(false);
            None(stale);
        }

        private static async Task BackgroundAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(ct, settings => settings.Expiry.SweepIntervalSeconds = 1).ConfigureAwait(false);
            HttpClient http = server.Client;
            string container = await ContainerAsync(server.Server, http, ct).ConfigureAwait(false);
            await SmbCachingSuite.SendAsync(http, HttpMethod.Post, "/v1.0/containers/" + container + "/snapshots", "{\"Name\":\"base\"}", ct).ConfigureAwait(false);
            await SmbCachingSuite.PutAsync(http, container, "docs/f.txt", "v2", ct).ConfigureAwait(false);
            await using NfsDelegationHolder a = await HoldAsync(server, container, ct).ConfigureAwait(false);
            List<string> stale = new List<string>();
            Func<string, Func<Task>, Task> tryAsync = Trier(a, http, container, stale, ct);
            await tryAsync("a rollback", () => SmbCachingSuite.SendAsync(http, HttpMethod.Post, "/v1.0/containers/" + container + "/snapshots/base/rollback", "{\"PreserveCurrent\":false}", ct)).ConfigureAwait(false);
            await tryAsync("a folder rename", () => SmbCachingSuite.MoveAsync(http, container, "docs", "moved", ct)).ConfigureAwait(false);
            None(stale);
            await SmbCachingSuite.CommandAsync(http, container, "docs/f.txt", "PEXPIRE", ct, "2000").ConfigureAwait(false);
            await a.HoldAsync("docs/f.txt", ct).ConfigureAwait(false);
            int recalls = a.Client.Recalls;
            // The file's handle is stale by then, so the client is told and nobody waits for it.
            Check.True(await TestWait.UntilAsync(() => Task.FromResult(a.Client.Recalls > recalls), ct, _Soon).ConfigureAwait(false), "expiry recalls a delegation");

            await SmbCachingSuite.PutAsync(http, container, "docs/g.txt", "v1", ct).ConfigureAwait(false);
            await a.HoldAsync("docs/g.txt", ct).ConfigureAwait(false);
            a.Client.Answer = NfsRecallAnswerEnum.Keep;
            CachingRecall gone = new CachingRecall(await ContainerIdAsync(server.Server, container, ct).ConfigureAwait(false), await ObjectIdAsync(server.Server, container, "docs/g.txt", ct).ConfigureAwait(false),
                CachingConflictEnum.Write, TimeSpan.FromSeconds(10)) { IsGone = true };
            Stopwatch watch = Stopwatch.StartNew();
            await server.Server.FileState!.NfsCaching.RecallAsync(gone, ct).ConfigureAwait(false);
            SmbCachingSuite.Between(watch.Elapsed, 0, 2, "the recall for an object that is gone");
        }

        private static async Task BufferedAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(ct, settings => settings.Files.WriteBackMaxAgeMs = FilesSettings.MaxWriteBackAgeMs).ConfigureAwait(false);
            string container = await ContainerAsync(server.Server, server.Client, ct).ConfigureAwait(false);
            await using NfsDelegationHolder a = await HoldAsync(server, container, ct).ConfigureAwait(false);
            await using NfsTestMount nfs = await MountAsync(server.Settings!, container, ct).ConfigureAwait(false);
            await a.HoldAsync("docs/f.txt", ct).ConfigureAwait(false);
            Ok(await nfs.WriteAsync("docs/f.txt", 0, SmbCachingSuite.Bytes("buffered"), OpenNfsWriteStability.Unstable, ct).ConfigureAwait(false));
            Check.Equal(1, a.Client.Recalls, "the write recalled the delegation when it came in");
            Check.Equal(0, await a.StoredAsync(ct).ConfigureAwait(false), "and waited for it");
            NfsDelegatedOpen again = await a.HoldAsync("docs/f.txt", ct).ConfigureAwait(false);
            Check.Equal("buffered", (await a.Client.ReadAsync(again, ct, again.Delegation).ConfigureAwait(false)).Text, "a new delegation covers what is in the buffer");
            Stopwatch watch = Stopwatch.StartNew();
            await server.Server.FileData!.FlushAllAsync(ct).ConfigureAwait(false);
            SmbCachingSuite.Between(watch.Elapsed, 0, 3, "the commit");
            Check.Equal(1, a.Client.Recalls, "the commit changes nothing for this client");
            Check.Equal("buffered", (await a.Client.ReadAsync(again, ct, again.Delegation).ConfigureAwait(false)).Text, "after the commit");
        }

        private static async Task NoAnswerAsync(CancellationToken ct)
        {
            await using RestTestServer server = await StartAsync(ct, settings => settings.Files.RecallTimeoutSeconds = _ShortRecallSeconds).ConfigureAwait(false);
            string container = await ContainerAsync(server.Server, server.Client, ct).ConfigureAwait(false);
            await using SmbTestClient smb = await SmbAsync(server.Settings!, container, ct).ConfigureAwait(false);
            await using NfsDelegationHolder a = await HoldAsync(server, container, ct).ConfigureAwait(false);
            NfsDelegatedOpen held = await a.HoldAsync("docs/f.txt", ct).ConfigureAwait(false);
            a.Client.Answer = NfsRecallAnswerEnum.Keep;
            Stopwatch watch = Stopwatch.StartNew();
            await SmbCachingSuite.PutAsync(server.Client, container, "docs/f.txt", "v2", ct).ConfigureAwait(false);
            SmbCachingSuite.Between(watch.Elapsed, _ShortRecallSeconds - 0.5, _ShortRecallSeconds + 3, "the write");
            Check.Equal(0, await a.StoredAsync(ct).ConfigureAwait(false), "the delegation is revoked");
            Check.Equal("v2", await SmbCachingSuite.GetAsync(server.Client, container, "docs/f.txt", ct).ConfigureAwait(false), "the write");
            watch.Restart();
            await SmbCachingSuite.PutAsync(server.Client, container, "docs/f.txt", "v3", ct).ConfigureAwait(false);
            await smb.WriteAtAsync("docs/f.txt", 0, SmbCachingSuite.Bytes("v4"), ct).ConfigureAwait(false);
            SmbCachingSuite.Between(watch.Elapsed, 0, 2, "the next writes");
            Check.Equal("v4", (await a.Client.ReadAsync(held, ct, held.Delegation).ConfigureAwait(false)).Text, "a read of the client that does reach the server");
        }

        private static async Task WithdrawnAsync(CancellationToken ct)
        {
            await using NfsNode node = await NfsNode.StartAsync(ct).ConfigureAwait(false);
            await using NfsDelegationHolder a = await NfsDelegationHolder.ConnectAsync(node.Server.Server, node.NfsPort, node.Container, ct).ConfigureAwait(false);
            string? changed = await a.TryAsync("a changed export", "docs/readme.txt", async () =>
            {
                await node.Server.Server.NfsExports!.UpdateAsync(node.ExportId, new NfsExportRequest { Name = node.ExportName, ContainerName = node.Container, ClientNetworks = new List<string> { _Loopback }, Squash = NfsSquashEnum.None, ReadOnly = true }, ct).ConfigureAwait(false);
                await TestWait.UntilAsync(async () => await a.StoredAsync(ct).ConfigureAwait(false) == 0, ct, TimeSpan.FromSeconds(4)).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
            Check.True(changed == null, changed ?? String.Empty);
            await a.HoldAsync("docs/readme.txt", ct).ConfigureAwait(false);
            int recalls = a.Client.Recalls;
            await node.Server.Server.NfsExports!.DeleteAsync(node.ExportId, ct).ConfigureAwait(false);
            // Its handles are stale now, so the client is told and cannot answer.
            Check.True(await TestWait.UntilAsync(() => Task.FromResult(a.Client.Recalls > recalls), ct, TimeSpan.FromSeconds(4)).ConfigureAwait(false), "a deleted export recalls a delegation");
        }

        private static async Task NewExportAsync(CancellationToken ct)
        {
            await using NfsNode node = await NfsNode.StartAsync(ct).ConfigureAwait(false);
            await using NfsDelegationHolder a = await NfsDelegationHolder.ConnectAsync(node.Server.Server, node.NfsPort, node.Container, ct).ConfigureAwait(false);
            await a.HoldAsync("docs/readme.txt", ct).ConfigureAwait(false);
            string container = "new" + Guid.NewGuid().ToString("N").Substring(0, 12);
            await NfsNode.CreateContainerAsync(node.Server.Client, container, ct).ConfigureAwait(false);
            await SmbCachingSuite.PutAsync(node.Server.Client, container, "f.txt", "v1", ct).ConfigureAwait(false);
            await ExportAsync(node.Server.Server, container, ct).ConfigureAwait(false);
            Stopwatch watch = Stopwatch.StartNew();
            NfsDelegatedOpen first = await a.Client.OpenAsync(container + "/f.txt", _Read, ct).ConfigureAwait(false);
            Check.Equal(nfsstat4.NFS4_OK, first.Status, "the first open");
            Check.True(first.Delegation == null, "nothing is delegated at first");
            NfsDelegatedOpen next = first;
            bool granted = await TestWait.UntilAsync(async () =>
            {
                await a.Client.CloseAsync(next, ct).ConfigureAwait(false);
                next = await a.Client.OpenAsync(container + "/f.txt", _Read, ct).ConfigureAwait(false);
                return next.Delegation != null;
            }, ct, _Soon).ConfigureAwait(false);
            Check.True(granted, "later it is");
            Check.True(watch.Elapsed >= PostgresqlCachingGrantIndex.NewShareWait - TimeSpan.FromMilliseconds(200), "after " + watch.Elapsed);
        }

        private static async Task<TwoNodeCluster> TwoNodesAsync(CancellationToken ct, Action<PepperXSettings>? more = null)
        {
            TwoNodeCluster cluster = await TwoNodeCluster.StartAsync(settings =>
            {
                NfsNodeSuite.EnableNfs(settings);
                SmbCachingSuite.Enable(settings);
                settings.Files.LockLeaseSeconds = _MinimumLeaseSeconds;
                more?.Invoke(settings);
            }, ct).ConfigureAwait(false);
            await cluster.NodeA.SmbAccounts!.CreateAsync(new SmbAccountRequest { Name = SmbCachingSuite.User, Password = SmbCachingSuite.Password }, ct).ConfigureAwait(false);
            return cluster;
        }

        // The holder's node has served its exports already, so it reads a new one only after a while: longer than any other node.
        private static async Task<NfsDelegationHolder> HoldOnAsync(PepperXServer server, PepperXSettings settings, string container, CancellationToken ct, string? name = null)
        {
            NfsDelegationHolder holder = await NfsDelegationHolder.ConnectAsync(server, settings.Nfs.Port, container, ct, name: name).ConfigureAwait(false);
            await holder.Client.ReturnAsync(await holder.HoldAsync("docs/f.txt", ct).ConfigureAwait(false), ct).ConfigureAwait(false);
            return holder;
        }

        private static async Task NodesOthersAsync(CancellationToken ct)
        {
            await using TwoNodeCluster cluster = await TwoNodesAsync(ct).ConfigureAwait(false);
            using HttpClient http = SmbCachingSuite.Rest(cluster.SettingsB);
            using HttpClient holding = SmbCachingSuite.Rest(cluster.SettingsA);
            string container = await ContainerAsync(cluster.NodeA, holding, ct).ConfigureAwait(false);
            await using NfsDelegationHolder a = await HoldOnAsync(cluster.NodeA, cluster.SettingsA, container, ct).ConfigureAwait(false);
            List<string> stale = new List<string>();
            Func<string, Func<Task>, Task> tryAsync = Trier(a, http, container, stale, ct);
            await tryAsync("a REST write", () => SmbCachingSuite.PutAsync(http, container, "docs/f.txt", "v2", ct)).ConfigureAwait(false);
            NfsDelegatedOpen held = await a.HoldAsync("docs/f.txt", ct).ConfigureAwait(false);
            Check.Equal("again", (await a.Client.ReadAsync(held, ct, held.Delegation).ConfigureAwait(false)).Text, "a new delegation covers what the other node wrote");
            await a.Client.ReturnAsync(held, ct).ConfigureAwait(false);
            await tryAsync("a command", () => SmbCachingSuite.CommandAsync(http, container, "docs/f.txt", "APPEND", ct, "x")).ConfigureAwait(false);
            await tryAsync("a rename", () => SmbCachingSuite.MoveAsync(http, container, "docs/f.txt", "docs/g.txt", ct)).ConfigureAwait(false);
            await tryAsync("a delete", () => SmbCachingSuite.DeleteAsync(http, container, "docs/f.txt", ct)).ConfigureAwait(false);
            None(stale);
        }

        private static async Task NodesFilesAsync(CancellationToken ct)
        {
            await using TwoNodeCluster cluster = await TwoNodesAsync(ct).ConfigureAwait(false);
            using HttpClient http = SmbCachingSuite.Rest(cluster.SettingsA);
            string container = await ContainerAsync(cluster.NodeA, http, ct).ConfigureAwait(false);
            await cluster.NodeB.Smb!.RefreshAsync(ct).ConfigureAwait(false);
            await using NfsDelegationHolder a = await HoldOnAsync(cluster.NodeA, cluster.SettingsA, container, ct).ConfigureAwait(false);
            await using (NfsDelegationHolder ready = await HoldOnAsync(cluster.NodeB, cluster.SettingsB, container, ct).ConfigureAwait(false))
            {
                // Node B serves the export now.
            }
            await using SmbTestClient smb = await SmbAsync(cluster.SettingsB, container, ct).ConfigureAwait(false);
            await using NfsTestMount nfs = await MountAsync(cluster.SettingsB, container, ct).ConfigureAwait(false);
            List<string> stale = new List<string>();
            Func<string, Func<Task>, Task> tryAsync = Trier(a, http, container, stale, ct);
            await tryAsync("a stable NFSv3 write", async () => Ok(await nfs.WriteAsync("docs/f.txt", 0, SmbCachingSuite.Bytes("v3"), OpenNfsWriteStability.FileSync, ct).ConfigureAwait(false))).ConfigureAwait(false);
            await tryAsync("an NFSv3 SETATTR", async () => Ok(await nfs.SetAttributesAsync("docs/f.txt", new OpenNfsV3SetAttributes(mode: 384U), ct).ConfigureAwait(false))).ConfigureAwait(false);
            await tryAsync("an NFSv3 remove", async () => Ok(await nfs.RemoveAsync("docs/f.txt", ct).ConfigureAwait(false))).ConfigureAwait(false);
            await SmbChangesAsync(tryAsync, smb, ct).ConfigureAwait(false);
            None(stale);
        }

        private static async Task NodesOpensAsync(CancellationToken ct)
        {
            await using TwoNodeCluster cluster = await TwoNodesAsync(ct).ConfigureAwait(false);
            using HttpClient http = SmbCachingSuite.Rest(cluster.SettingsA);
            string container = await ContainerAsync(cluster.NodeA, http, ct).ConfigureAwait(false);
            await using NfsDelegationHolder a = await HoldOnAsync(cluster.NodeA, cluster.SettingsA, container, ct).ConfigureAwait(false);
            await using NfsDelegationHolder b = await HoldOnAsync(cluster.NodeB, cluster.SettingsB, container, ct).ConfigureAwait(false);
            await using NfsTestMount mount = await MountAsync(cluster.SettingsB, container, ct).ConfigureAwait(false);
            NfsV40TestClient c = await NfsV40TestClient.StartAsync(mount.Client, "nodes40", container + "/docs", ct).ConfigureAwait(false);
            List<string> stale = new List<string>();
            Func<string, Func<Task>, Task> tryAsync = Trier(a, http, container, stale, ct);
            await tryAsync("an NFSv4.1 open to write", async () => Check.True(await OpenAsync(b.Client, container + "/docs/f.txt", ct).ConfigureAwait(false) > 0, "it was told to wait")).ConfigureAwait(false);
            await tryAsync("an NFSv4.0 open to write", async () => Check.True(await OpenAsync(c, ct).ConfigureAwait(false) > 0, "it was told to wait")).ConfigureAwait(false);
            None(stale);
            NfsDelegatedOpen writer = await b.Client.OpenAsync(container + "/docs/f.txt", _Both, ct).ConfigureAwait(false);
            Check.Equal(nfsstat4.NFS4_OK, writer.Status, "an open on node B");
            NfsDelegatedOpen reader = await a.Client.OpenAsync(container + "/docs/f.txt", _Read, ct).ConfigureAwait(false);
            Check.Equal(nfsstat4.NFS4_OK, reader.Status, "an open on node A");
            Check.True(reader.Delegation == null, "node A delegates nothing that a client of node B writes");
        }

        private static async Task NodesLateFlushAsync(CancellationToken ct)
        {
            await using TwoNodeCluster cluster = await TwoNodesAsync(ct, settings => settings.Files.WriteBackMaxAgeMs = FilesSettings.MaxWriteBackAgeMs).ConfigureAwait(false);
            using HttpClient http = SmbCachingSuite.Rest(cluster.SettingsA);
            string container = await ContainerAsync(cluster.NodeA, http, ct).ConfigureAwait(false);
            await using NfsTestMount writer = await MountAsync(cluster.SettingsA, container, ct).ConfigureAwait(false);
            await using NfsDelegationHolder b = await HoldOnAsync(cluster.NodeB, cluster.SettingsB, container, ct).ConfigureAwait(false);
            Ok(await writer.WriteAsync("docs/f.txt", 0, SmbCachingSuite.Bytes("v2"), OpenNfsWriteStability.Unstable, ct).ConfigureAwait(false));
            // Node B delegates what is committed; the write is still in node A's buffer.
            string? failure = await b.TryAsync("the commit of a buffered write", "docs/f.txt", () => cluster.NodeA.FileData!.FlushAllAsync(ct), ct).ConfigureAwait(false);
            Check.True(failure == null, failure ?? String.Empty);
        }

        private static async Task NodesNoAnswerAsync(CancellationToken ct)
        {
            await using TwoNodeCluster cluster = await TwoNodesAsync(ct, settings => settings.Files.RecallTimeoutSeconds = _ShortRecallSeconds).ConfigureAwait(false);
            using HttpClient http = SmbCachingSuite.Rest(cluster.SettingsB);
            string container = await ContainerAsync(cluster.NodeA, http, ct).ConfigureAwait(false);
            await SmbCachingSuite.PutAsync(http, container, "docs/g.txt", "v1", ct).ConfigureAwait(false);
            await SmbCachingSuite.PutAsync(http, container, "docs/h.txt", "v1", ct).ConfigureAwait(false);
            NfsDelegationHolder a = await HoldOnAsync(cluster.NodeA, cluster.SettingsA, container, ct).ConfigureAwait(false);
            await using NfsDelegationHolder b = await HoldOnAsync(cluster.NodeB, cluster.SettingsB, container, ct).ConfigureAwait(false);
            await a.HoldAsync("docs/f.txt", ct).ConfigureAwait(false);
            await a.HoldAsync("docs/g.txt", ct).ConfigureAwait(false);
            await a.HoldAsync("docs/h.txt", ct).ConfigureAwait(false);
            a.Client.Answer = NfsRecallAnswerEnum.Keep;
            Stopwatch watch = Stopwatch.StartNew();
            await SmbCachingSuite.PutAsync(http, container, "docs/f.txt", "v2", ct).ConfigureAwait(false);
            SmbCachingSuite.Between(watch.Elapsed, _ShortRecallSeconds - 0.5, _ShortRecallSeconds + 3, "a write on the other node");
            Check.Equal(2, await a.StoredAsync(ct).ConfigureAwait(false), "the delegation is revoked");

            // An NFSv4 open of the other node does not wait for the client's lease either.
            watch.Restart();
            while ((await b.Client.OpenAsync(container + "/docs/h.txt", _Write, ct).ConfigureAwait(false)).Status == nfsstat4.NFS4ERR_DELAY) await Task.Delay(100, ct).ConfigureAwait(false);
            SmbCachingSuite.Between(watch.Elapsed, _ShortRecallSeconds - 0.5, _ShortRecallSeconds + 4, "an NFSv4 open on the other node");

            await cluster.NodeA.Nfs!.DisposeAsync().ConfigureAwait(false);
            await cluster.NodeA.FileState!.DisposeAsync().ConfigureAwait(false);
            watch.Restart();
            await SmbCachingSuite.PutAsync(http, container, "docs/g.txt", "v2", ct).ConfigureAwait(false);
            SmbCachingSuite.Between(watch.Elapsed, 0, _ShortRecallSeconds + 3, "a write while the dead node's lease still runs");
            await a.DisposeAsync().ConfigureAwait(false);
        }

        private static async Task NodesNfsOffAsync(CancellationToken ct)
        {
            int nodes = 0;
            await using TwoNodeCluster cluster = await TwoNodesAsync(ct, settings => settings.Nfs.Enabled = Interlocked.Increment(ref nodes) == 1).ConfigureAwait(false);
            Check.True(cluster.SettingsA.Nfs.Enabled && !cluster.SettingsB.Nfs.Enabled, "NFS is on on node A only");
            using HttpClient http = SmbCachingSuite.Rest(cluster.SettingsB);
            string container = await ContainerAsync(cluster.NodeA, http, ct).ConfigureAwait(false);
            await using NfsDelegationHolder a = await HoldOnAsync(cluster.NodeA, cluster.SettingsA, container, ct).ConfigureAwait(false);
            List<string> stale = new List<string>();
            // Also before anything is delegated: a delegation of the last moment is not known here yet.
            string id = await ContainerIdAsync(cluster.NodeA, container, ct).ConfigureAwait(false);
            PostgresqlCachingGrantIndex index = new PostgresqlCachingGrantIndex(cluster.NodeB.DurableEngine!.Pg.DataSource);
            Check.True(await index.MayHoldAsync(id, FileStateProtocolEnum.Smb, ct).ConfigureAwait(false), "a node without NFS knows that the container is exported");
            await Trier(a, http, container, stale, ct)("a REST write on a node without NFS", () => SmbCachingSuite.PutAsync(http, container, "docs/f.txt", "v2", ct)).ConfigureAwait(false);
            None(stale);
        }

        private static async Task DeadNodeAsync(CancellationToken ct)
        {
            await using TwoNodeCluster cluster = await TwoNodesAsync(ct).ConfigureAwait(false);
            using HttpClient http = SmbCachingSuite.Rest(cluster.SettingsB);
            string container = await ContainerAsync(cluster.NodeA, http, ct).ConfigureAwait(false);
            await SmbCachingSuite.PutAsync(http, container, "docs/g.txt", "v1", ct).ConfigureAwait(false);
            NfsDelegationHolder a = await HoldOnAsync(cluster.NodeA, cluster.SettingsA, container, ct, "survivor").ConfigureAwait(false);
            await using (NfsDelegationHolder ready = await HoldOnAsync(cluster.NodeB, cluster.SettingsB, container, ct).ConfigureAwait(false))
            {
                // Node B serves the export now.
            }
            await a.HoldAsync("docs/f.txt", ct).ConfigureAwait(false);
            NfsDelegatedOpen open = await a.Client.OpenAsync(container + "/docs/g.txt", _Read, ct).ConfigureAwait(false);
            Check.True(open.Delegation != null, "a delegation with an open");
            await SmbCachingSuite.PutAsync(http, container, "docs/h.txt", "v1", ct).ConfigureAwait(false);
            NfsDelegatedOpen other = await a.Client.OpenAsync(container + "/docs/h.txt", _Read, ct).ConfigureAwait(false);
            Check.True(other.Delegation != null, "a delegation with a second open");
            string id = await ContainerIdAsync(cluster.NodeA, container, ct).ConfigureAwait(false);
            DateTime killed = DateTime.UtcNow;
            await cluster.NodeA.Nfs!.DisposeAsync().ConfigureAwait(false);
            await cluster.NodeA.FileState!.DisposeAsync().ConfigureAwait(false);
            await a.DisposeAsync().ConfigureAwait(false);
            await TestWait.UntilUtcAsync(killed.AddSeconds(_MinimumLeaseSeconds + 1), ct).ConfigureAwait(false);
            Stopwatch watch = Stopwatch.StartNew();
            await SmbCachingSuite.PutAsync(http, container, "docs/f.txt", "v2", ct).ConfigureAwait(false);
            SmbCachingSuite.Between(watch.Elapsed, 0, 3, "a write after the dead node's lease lapsed");

            bool grace = await TestWait.UntilAsync(async () => (await cluster.NodeB.FileState!.Nfs.GetGracePeriodAsync(ct).ConfigureAwait(false))?.IsActive(DateTimeOffset.UtcNow) == true, ct, TimeSpan.FromSeconds(_MinimumLeaseSeconds)).ConfigureAwait(false);
            Check.True(grace, "the other node started a grace period");
            await using NfsDelegationClient back = await NfsDelegationClient.ConnectAsync(cluster.SettingsB.Nfs.Port, ct, "survivor", reclaimed: false).ConfigureAwait(false);
            NfsDelegatedOpen reclaimed = await back.ReclaimAsync(open.File, _Read, ct).ConfigureAwait(false);
            Check.Equal(nfsstat4.NFS4_OK, reclaimed.Status, "the open is reclaimed on the other node");
            Check.True(reclaimed.Delegation == null || reclaimed.RecallAtOnce, "its delegation is to be returned at once: the file may have changed meanwhile");
            nfsstat4 returned = reclaimed.Delegation == null ? nfsstat4.NFS4_OK : await back.ReturnAsync(reclaimed, ct).ConfigureAwait(false);
            Check.True(returned == nfsstat4.NFS4_OK || (returned == nfsstat4.NFS4ERR_BAD_STATEID && back.Recalls > 0), "it is returned, now or when it was recalled: " + returned + ", " + back.Recalls);
            Check.Equal("v1", (await back.ReadAsync(reclaimed, ct).ConfigureAwait(false)).Text, "a read under the reclaimed open");

            // A client that claims the other kind is told to return it, and no node counts it.
            back.Answer = NfsRecallAnswerEnum.Keep;
            NfsDelegatedOpen claimed = await back.ReclaimAsync(other.File, _Read, ct, open_delegation_type4.OPEN_DELEGATE_WRITE).ConfigureAwait(false);
            Check.Equal(nfsstat4.NFS4_OK, claimed.Status, "the second open is reclaimed");
            Check.True(claimed.Delegation == null || claimed.RecallAtOnce, "a write delegation is to be returned at once");
            IReadOnlyList<NfsStateDelegation> stored = await cluster.NodeB.FileState!.Nfs.ListDelegationsAsync(id, null, 100, ct).ConfigureAwait(false);
            Check.True(stored.All(held => held.Kind == NfsDelegationKind.Read), "no write delegation is recorded");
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
            Console.WriteLine("[NfsDelegation] " + what + ": " + String.Join("; ", _CostNames.Select((name, i) => name + " " + least[i] + " round trips, median " + milliseconds[i].ToString("0.00", CultureInfo.InvariantCulture) + " ms")));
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
                    int[] plain = await CostOnceAsync(nodes, "no export", ct).ConfigureAwait(false);
                    await DurableTestHelper.ExecAsync(db, "INSERT INTO smb_shares (id, name, name_folded, container_id, path, folder_object_id, client_networks, read_only, guest_access, encryption, write_through_always, created_utc, last_update_utc) " +
                        "SELECT 'shr_' || id, id, lower(id), id, '', root_object_id, '{}', false, 'None', 'Off', false, now(), now() FROM containers WHERE id = @p0;", ct, nodes.Container.Id).ConfigureAwait(false);
                    await Task.Delay(PostgresqlCachingGrantIndex.NewShareWait, ct).ConfigureAwait(false);
                    int[] shared = await CostOnceAsync(nodes, "shared", ct).ConfigureAwait(false);
                    await db.NfsExports!.CreateAsync(new NfsExport { Id = "exp_cost", Name = "cost", ContainerId = nodes.Container.Id, ClientNetworks = new List<string> { _Loopback } }, ct).ConfigureAwait(false);
                    await Task.Delay(PostgresqlCachingGrantIndex.NewShareWait, ct).ConfigureAwait(false);
                    int[] both = await CostOnceAsync(nodes, "shared and exported", ct).ConfigureAwait(false);
                    await DurableTestHelper.ExecAsync(db, "DELETE FROM smb_shares;", ct).ConfigureAwait(false);
                    await Task.Delay(PostgresqlCachingGrantIndex.NewShareWait, ct).ConfigureAwait(false);
                    int[] exported = await CostOnceAsync(nodes, "exported", ct).ConfigureAwait(false);
                    for (int i = 0; i < _CostNames.Length; i++)
                    {
                        Check.True(plain[i] <= off[i], _CostNames[i] + " in a container without an export: " + plain[i] + " round trips, not " + off[i]);
                        Check.True(exported[i] <= off[i] + 2, _CostNames[i] + " in an exported container: " + exported[i] + " round trips, not " + off[i] + " and two");
                        Check.True(both[i] <= shared[i], _CostNames[i] + " in a container that is shared and exported: " + both[i] + " round trips, not " + shared[i]);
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
