namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Security.Cryptography.X509Certificates;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Client;
    using OpenNFS.Protocol.V41.Generated;
    using OpenNFS.Rpc.Transport.Tls;
    using OpenNFS.Server;
    using OpenNFS.Server.State;
    using PepperX.Core.Enums;
    using PepperX.Core.FileState;
    using PepperX.Core.Models;
    using PepperX.Core.Nfs;
    using PepperX.Core.Requests;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using Test.Shared.FileProtocols;
    using Test.Shared.Suites.Warden;
    using Touchstone.Core;

    /// <summary>
    /// NFS on a node (archive/FILE_PROTOCOLS_PLAN.md FP7), through the OpenNFS client against a node started in the test process:
    /// export management over REST, mounting, data and COMMIT, cross-protocol reads, client networks, read-only, squash,
    /// mode bits from AUTH_SYS, folder times, persistent handles across nodes, NLM locks on one node and across two, and
    /// grace and reclaim after a node holding a lock dies. The Linux kernel client checks are in tests/files/linux-nfs.
    /// </summary>
    public static partial class NfsNodeSuite
    {
        #region Public-Members

        /// <summary>
        /// Suite ID.
        /// </summary>
        public const string SuiteId = "NfsNode";

        /// <summary>
        /// Cases skipped on the Memory target, with the reason.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> MemorySkips = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "T-NFS-10", "Two nodes on one database exist only in Durable mode" },
            { "T-NFS-12", "Two nodes on one database exist only in Durable mode" },
            { "T-NFS-13", "Grace after a node dies needs two nodes on one database (Durable mode)" },
            { "T-NFS-16", "Two nodes on one database exist only in Durable mode" },
            { "T-NFS-32", "A node that tells another's clients needs two nodes on one database (Durable mode)" },
            { "T-NFS-24", "Two nodes on one database exist only in Durable mode; T-NFS-30 covers one node in both modes" }
        };

        #endregion

        #region Private-Members

        private const string _Loopback = "127.0.0.1";
        private const uint _User = 1000;
        private const uint _Group = 1000;
        private const uint _Other = 2000;
        private const uint _Nobody = 65534;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite (Durable target; retarget for Memory with <see cref="MemorySkips"/>).
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            NfsFileTreeWriter.EnsureRegistered();
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case("T-NFS-01", "Exports over REST: create with warnings, list, read, replace, delete, and every validation error", ExportsRestAsync),
                Case("T-NFS-02", "Mount, create, write UNSTABLE, COMMIT, read back, list, rename, and remove", MountReadWriteAsync),
                Case("T-NFS-03", "Cross-protocol: an NFS write after COMMIT reads over REST; a REST write reads over NFS", CrossProtocolAsync),
                Case("T-NFS-04b", "A client an export refuses over NFSv4 is named in the log, once for each export", RefusalLogAsync),
                Case("T-NFS-04", "Client networks: MOUNT refuses an address outside them; narrowing an export refuses a mounted client", ClientNetworksAsync),
                Case("T-NFS-05", "A read-only export refuses writes and namespace changes with ROFS", ReadOnlyAsync),
                Case("T-NFS-06", "Squash: Root maps root to the anonymous ids, All maps everyone, None keeps root", SquashAsync),
                Case("T-NFS-07", "Mode bits from AUTH_SYS: search, create, read, chmod, chown, and sticky folders; off with Files.EnforceModeBits", ModeBitsAsync),
                Case("T-NFS-08", "A folder's modification and change times move on create, remove, and rename", FolderTimesAsync),
                Case("T-NFS-09", "Handles: a forged or truncated handle is refused; a removed object's handle is stale", HandlesAsync),
                Case("T-NFS-10", "Handles are the same on another node on the same database, and survive an export rename", HandlesAcrossNodesAsync),
                Case("T-NFS-11", "NLM locks on one node: a conflicting owner is denied, released locks are granted", LocksOneNodeAsync),
                Case("T-NFS-12", "NLM locks conflict across two nodes on one database", LocksTwoNodesAsync),
                Case("T-NFS-13", "A node dies holding a lock: the other node enters grace, refuses new locks, and grants the reclaim", GraceReclaimAsync),
                Case("T-NFS-24", "A node whose instance lease lapsed while it ran registers again: its clients reclaim, and its later locks hold on the other node", LapsedInstanceAsync),
                new TestCaseDescriptor(SuiteId, "T-NFS-25", "T-NFS-25 A WRITE that finds the write-back buffer full is answered try again later (JUKEBOX, DELAY), and is taken once it drained", FullBufferAsync),
                Case("T-NFS-30", "The only node, held up past its lease, registers again: its clients reclaim their locks in the grace period, and nobody else gets them", LapsedAloneAsync),
                Case("T-NFS-27", "A file removed, or replaced by a rename, while an NFSv4 client holds it open works until the last close", UnlinkWhileOpenAsync),
                Case("T-NFS-28", "Creating a folder or a symbolic link whose name is taken says so, over NFSv3 and NFSv4.0", NameTakenAsync),
                Case("T-NFS-29", "A refused lock names its holder in at most 20 bytes, besides the client ID of an NFSv4 holder: Linux answers EIO to a longer one", LockHolderAsync),
                Case("T-NFS-31", "Asking for a file while its writes are being committed gives the size with the writes, never the one before", SizeDuringCommitAsync),
                Case("T-NFS-32", "A node dies: the other tells the NFSv3 clients that held locks through it, once, until each answers", NotifyClientsAsync),
                Case("T-NFS-33", "An NFSv3 client says over UDP that it restarted: its locks go when Nfs.EnableNsmUdp is on, and stay when it is off", NsmUdpAsync),
                Case("T-NFS-34", "The settings of NFSv3 status monitoring: defaults and checks", NsmSettingsAsync),
                Case("T-NFS-35", "ACCESS and the NFSv4 OPEN go by the mode bits, NFSv3 attributes name the owner, and FSSTAT reports the storage", AccessAsync),
                Case("T-NFS-36", "Behind a load balancer that sends PROXY v1 or v2 headers the client's own address counts, and only a trusted one may name it", ProxyAsync),
                Case("T-NFS-37", "rpcbind names the ports of NFS, MOUNT, NLM, and NSM; when its port is taken NFS is served without", RpcBindAsync),
                Case("T-NFS-38", "An NFSv4.0 client that only reads and writes keeps its open and its lock for longer than Files.LockLeaseSeconds", LongWriteV40Async),
                Case("T-NFS-14", "Hard links and symbolic links over NFS, in both modes", LinksAsync),
                Case("T-NFS-15", "A folder's change attribute moves when REST, data-type commands, or another protocol add or remove a name in it", OtherProtocolFolderTimesAsync),
                Case("T-NFS-16", "Across two nodes: a file's and its folder's change attributes move for changes made on the other node, also when its clock is behind", ChangeAttributeAcrossNodesAsync),
                Case("T-NFS-17", "Settings over REST: Hostname and the PROXY header timeout are set, shown, and checked; the filehandle secret is neither", SettingsRestAsync),
                new TestCaseDescriptor(SuiteId, "T-NFS-18", "T-NFS-18 RPC-with-TLS with a certificate the client verifies: MOUNT, NFS, and NLM work, cleartext cannot mount an export with RequireTls, and an untrusted certificate is refused", TlsAsync, skipReason: WardenNfsFixture.TlsSkip)
            };
            return new TestSuiteDescriptor(SuiteId, "NFS on a node (FP7)", cases);
        }

        #endregion

        #region Private-Methods-Cases

        private static async Task ExportsRestAsync(NfsNode n, CancellationToken ct)
        {
            HttpClient http = n.Server.Client;
            JsonElement created = await SendAsync(http, HttpMethod.Post, "/v1.0/admin/nfs/exports", "{\"Name\":\"team/docs\",\"ContainerName\":\"" + n.Container + "\",\"Path\":\"docs\",\"ClientNetworks\":[\"0.0.0.0/0\",\"10.1.2.3\"],\"Squash\":\"None\"}", 201, "create", ct);
            string id = created.GetProperty("Id").GetString()!;
            Check.True(id.StartsWith("nfx_", StringComparison.Ordinal), "export id prefix");
            Check.Equal("docs", created.GetProperty("Path").GetString(), "path");
            Check.True(created.GetProperty("ObjectId").GetInt64() > 0, "folder object id");
            Check.Equal("10.1.2.3/32", created.GetProperty("ClientNetworks")[1].GetString(), "a bare address is one host");
            string warnings = created.GetProperty("Warnings").ToString();
            Check.True(warnings.Contains("Any IPv4 address", StringComparison.Ordinal), "any-address warning");
            Check.True(warnings.Contains("Squash is None", StringComparison.Ordinal), "squash warning");

            JsonElement page = await SendAsync(http, HttpMethod.Get, "/v1.0/admin/nfs/exports?container=" + n.Container, null, 200, "list", ct);
            Check.Equal(2, page.GetProperty("Objects").GetArrayLength(), "the case export and the new one");
            JsonElement read = await SendAsync(http, HttpMethod.Get, "/v1.0/admin/nfs/exports/" + id, null, 200, "read", ct);
            Check.True(!read.TryGetProperty("Warnings", out JsonElement warn) || warn.ValueKind == JsonValueKind.Null, "no warnings outside create and update");
            JsonElement replaced = await SendAsync(http, HttpMethod.Put, "/v1.0/admin/nfs/exports/" + id, "{\"Name\":\"team/docs\",\"ContainerName\":\"" + n.Container + "\",\"Path\":\"docs\",\"ClientNetworks\":[\"10.0.0.0/8\"],\"ReadOnly\":true}", 200, "replace", ct);
            Check.True(replaced.GetProperty("ReadOnly").GetBoolean(), "read-only after replace");
            Check.Equal("Root", replaced.GetProperty("Squash").GetString(), "squash back to the default");

            string c = n.Container;
            await ErrorAsync(http, "{\"Name\":\"team\",\"ContainerName\":\"" + c + "\",\"ClientNetworks\":[\"10.0.0.0/8\"]}", 409, "Conflict", "an export name above another nests", ct);
            await ErrorAsync(http, "{\"Name\":\"TEAM/DOCS\",\"ContainerName\":\"" + c + "\",\"ClientNetworks\":[\"10.0.0.0/8\"]}", 409, "Conflict", "names are unique ignoring case", ct);
            await ErrorAsync(http, "{\"Name\":\"bad name\",\"ContainerName\":\"" + c + "\",\"ClientNetworks\":[\"10.0.0.0/8\"]}", 400, "BadRequest", "name characters", ct);
            await ErrorAsync(http, "{\"Name\":\"x1\",\"ContainerName\":\"" + c + "\",\"ClientNetworks\":[]}", 400, "BadRequest", "networks required", ct);
            await ErrorAsync(http, "{\"Name\":\"x1\",\"ContainerName\":\"" + c + "\",\"ClientNetworks\":[\"10.0.0.0/8\"],\"ReadOnyl\":true}", 400, "BadRequest", "a misspelled member", ct);
            await ErrorAsync(http, "{\"Name\":\"x2\",\"ContainerName\":\"" + c + "\",\"ClientNetworks\":[\"10.0.0.0/33\"]}", 400, "BadRequest", "bad prefix length", ct);
            await ErrorAsync(http, "{\"Name\":\"x3\",\"ContainerName\":\"no-such-container-" + Guid.NewGuid().ToString("N") + "\",\"ClientNetworks\":[\"10.0.0.0/8\"]}", 404, null, "missing container", ct);
            await ErrorAsync(http, "{\"Name\":\"x4\",\"ContainerName\":\"" + c + "\",\"Path\":\"nope\",\"ClientNetworks\":[\"10.0.0.0/8\"]}", 404, null, "missing folder", ct);
            await ErrorAsync(http, "{\"Name\":\"x5\",\"ContainerName\":\"" + c + "\",\"Path\":\"docs/readme.txt\",\"ClientNetworks\":[\"10.0.0.0/8\"]}", 409, "NotADirectory", "a file is not a folder", ct);
            await ErrorAsync(http, "{\"Name\":\"x6\",\"ContainerName\":\"" + c + "\",\"ClientNetworks\":[\"10.0.0.0/8\"],\"RequireTls\":true}", 409, "Conflict", "TLS without a certificate", ct);
            JsonElement field = await SendAsync(http, HttpMethod.Post, "/v1.0/admin/nfs/exports", "{\"Name\":\"x7\",\"ContainerName\":\"" + c + "\",\"ClientNetworks\":[\"nonsense\"]}", 400, "field context", ct);
            Check.Equal("ClientNetworks", field.GetProperty("Context").GetProperty("Field").GetString(), "Context.Field names the field");

            await SendAsync(http, HttpMethod.Delete, "/v1.0/admin/nfs/exports/" + id, null, 204, "delete", ct);
            await SendAsync(http, HttpMethod.Get, "/v1.0/admin/nfs/exports/" + id, null, 404, "read after delete", ct);
        }

        private static async Task SettingsRestAsync(NfsNode n, CancellationToken ct)
        {
            HttpClient http = n.Server.Client;
            const string path = "/v1.0/admin/settings";
            JsonElement updated = await SendAsync(http, HttpMethod.Put, path, "{\"NfsHostname\":\"localhost\",\"NfsProxyProtocolHeaderTimeoutMs\":2500}", 200, "update", ct);
            List<string?> restart = updated.GetProperty("RestartRequired").EnumerateArray().Select(e => e.GetString()).ToList();
            Check.True(restart.Contains("Nfs.Hostname") && restart.Contains("Nfs.ProxyProtocol.HeaderTimeoutMs"), "both apply at the next start");

            JsonElement nfs = (await SendAsync(http, HttpMethod.Get, path, null, 200, "read", ct)).GetProperty("Nfs");
            Check.Equal("localhost", nfs.GetProperty("Hostname").GetString(), "Hostname shows");
            Check.Equal(2500, nfs.GetProperty("ProxyProtocol").GetProperty("HeaderTimeoutMs").GetInt32(), "HeaderTimeoutMs shows");
            Check.False(nfs.TryGetProperty("FileHandleSecret", out JsonElement _), "the filehandle secret is not shown");

            await SendAsync(http, HttpMethod.Put, path, "{\"NfsHostname\":\"\"}", 200, "an empty host name", ct);
            nfs = (await SendAsync(http, HttpMethod.Get, path, null, 200, "read again", ct)).GetProperty("Nfs");
            Check.Equal("*", nfs.GetProperty("Hostname").GetString(), "an empty host name is every address");
            Check.Equal(2500, nfs.GetProperty("ProxyProtocol").GetProperty("HeaderTimeoutMs").GetInt32(), "the timeout is left alone");

            updated = await SendAsync(http, HttpMethod.Put, path, "{\"NfsNsmPort\":32804,\"NfsEnableNsmUdp\":true,\"NfsServerHostnames\":[\"files.example.com\"]}", 200, "status monitoring", ct);
            Check.True(updated.GetProperty("RestartRequired").EnumerateArray().Any(e => e.GetString() == "Nfs.EnableNsmUdp"), "NSM over UDP applies at the next start");
            Check.True(updated.GetProperty("AppliedLive").EnumerateArray().Any(e => e.GetString() == "Nfs.ServerHostnames"), "the names apply now");
            nfs = (await SendAsync(http, HttpMethod.Get, path, null, 200, "read status monitoring", ct)).GetProperty("Nfs");
            Check.True(nfs.GetProperty("NsmPort").GetInt32() == 32804 && nfs.GetProperty("EnableNsmUdp").GetBoolean() && nfs.GetProperty("ServerHostnames")[0].GetString() == "files.example.com", "they show");

            foreach (string body in new string[] { "{\"NfsHostname\":\"not a host\"}", "{\"NfsNsmPort\":65536}", "{\"NfsServerHostnames\":[\"not a host\"]}", "{\"NfsProxyProtocolHeaderTimeoutMs\":99}", "{\"NfsProxyProtocolHeaderTimeoutMs\":60001}", "{\"NfsFileHandleSecret\":\"x\"}" })
                await SendAsync(http, HttpMethod.Put, path, body, 400, body, ct);
        }

        private static async Task MountReadWriteAsync(NfsNode n, CancellationToken ct)
        {
            await using (NfsTestMount m = await n.MountAsync(0, 0, ct))
            {
                Ok(await m.MakeDirectoryAsync("work", ct), "mkdir");
                Ok(await m.CreateFileAsync("work/a.bin", ct), "create");
                byte[] first = Encoding.ASCII.GetBytes("0123456789");
                byte[] second = Encoding.ASCII.GetBytes("abcdef");
                NfsTestResult w1 = await m.WriteAsync("work/a.bin", 0, first, OpenNfsWriteStability.Unstable, ct);
                Ok(w1, "unstable write");
                Check.Equal(OpenNfsWriteStability.Unstable, w1.Committed, "an UNSTABLE write is answered UNSTABLE");
                Ok(await m.WriteAsync("work/a.bin", 10, second, OpenNfsWriteStability.Unstable, ct), "second write");
                NfsTestResult size = await m.GetAttributesAsync("work/a.bin", ct);
                Check.Equal(16UL, size.Attributes!.SizeBytes, "size includes uncommitted writes (read your writes)");
                Ok(await m.CommitAsync("work/a.bin", ct), "commit");
                NfsTestResult sync = await m.WriteAsync("work/a.bin", 16, Encoding.ASCII.GetBytes("!"), OpenNfsWriteStability.FileSync, ct);
                Check.Equal(OpenNfsWriteStability.FileSync, sync.Committed, "FILE_SYNC is answered FILE_SYNC");
                NfsTestResult read = await m.ReadAllAsync("work/a.bin", ct);
                Check.Equal("0123456789abcdef!", Encoding.ASCII.GetString(read.Data!), "read back");
                Ok(await m.CreateFileAsync("work/b.txt", ct), "second file");
                Check.Equal("a.bin,b.txt", String.Join(",", (await m.ListAsync("work", ct)).Names!), "listing");
                Ok(await m.RenameAsync("work/b.txt", "work/c.txt", ct), "rename");
                Check.Equal("a.bin,c.txt", String.Join(",", (await m.ListAsync("work", ct)).Names!), "listing after rename");
                Ok(await m.RemoveAsync("work/c.txt", ct), "remove");
                Check.Equal(OpenNfsV3Status.NotEmpty, (await m.RemoveDirectoryAsync("work", ct)).Status, "a folder with a file is not empty");
                Ok(await m.RemoveAsync("work/a.bin", ct), "remove last");
                Ok(await m.RemoveDirectoryAsync("work", ct), "rmdir");
                Check.Equal(OpenNfsV3Status.NoEntry, (await m.HandleAsync("work", ct)).Status, "gone");
            }
        }

        // Storage refuses the flush by a memory limit lowered under what is stored, which only Memory mode has; raising it drains the buffer.
        private static async Task FullBufferAsync(CancellationToken ct)
        {
            const int mib = 1024 * 1024;
            const int chunk = 512 * 1024;
            const int accepted = 40;
            await using (NfsNode n = await NfsNode.StartAsync(TestTargetEnum.Memory, settings =>
            {
                EnableNfs(settings);
                settings.Storage.Memory.MaxMemoryBytes = 64L * mib;
                settings.Files.WriteBackMaxBytes = 32L * mib;
                settings.Files.WriteBackMaxAgeMs = FilesSettings.MaxWriteBackAgeMs;
            }, ct))
            await using (NfsTestMount m = await n.MountAsync(0, 0, ct))
            {
                Ok(await m.CreateFileAsync("held.bin", ct), "create");
                byte[] piece = new byte[chunk];
                Array.Fill(piece, (byte)'w');
                for (int i = 0; i < accepted; i++) Ok(await m.WriteAsync("held.bin", (long)i * chunk, piece, OpenNfsWriteStability.Unstable, ct), "write " + i);

                PepperXSettings settings = n.Server.Settings!;
                settings.Files.WriteBackMaxBytes = FilesSettings.MinWriteBackBytes;
                settings.Storage.Memory.MaxMemoryBytes = 16L * mib;
                n.Server.Server.MemoryStore!.ApplySettings(settings.Storage.Memory);
                Check.Equal(OpenNfsV3Status.Jukebox, (await m.WriteAsync("held.bin", (long)accepted * chunk, piece, OpenNfsWriteStability.Unstable, ct)).Status, "NFSv3: try again later");
                Check.True(n.Server.Server.FileData!.GetStatistics().BufferedBytes > FilesSettings.MinWriteBackBytes, "because the buffer is full");

                settings.Storage.Memory.MaxMemoryBytes = 64L * mib;
                n.Server.Server.MemoryStore!.ApplySettings(settings.Storage.Memory);
                Ok(await m.WriteAsync("held.bin", (long)accepted * chunk, piece, OpenNfsWriteStability.Unstable, ct), "sent again it is taken");
                Ok(await m.CommitAsync("held.bin", ct), "commit");
                Check.Equal((ulong)(accepted + 1) * chunk, (await m.GetAttributesAsync("held.bin", ct)).Attributes!.SizeBytes, "every write is there");
            }
        }

        private static async Task CrossProtocolAsync(NfsNode n, CancellationToken ct)
        {
            await using (NfsTestMount m = await n.MountAsync(0, 0, ct))
            {
                Ok(await m.MakeDirectoryAsync("x", ct), "mkdir");
                Ok(await m.CreateFileAsync("x/from-nfs.txt", ct), "create");
                Ok(await m.WriteAsync("x/from-nfs.txt", 0, Encoding.UTF8.GetBytes("written over NFS"), OpenNfsWriteStability.Unstable, ct), "write");
                Ok(await m.CommitAsync("x/from-nfs.txt", ct), "commit");
                string viaRest = await n.Server.Client.GetStringAsync("/v1.0/containers/" + n.Container + "/object?key=x/from-nfs.txt", ct);
                Check.Equal("written over NFS", viaRest, "REST reads the committed NFS write");

                await PutObjectAsync(n, "x/from-rest.txt", "written over REST", ct);
                NfsTestResult read = await m.ReadAllAsync("x/from-rest.txt", ct);
                Check.Equal("written over REST", Encoding.UTF8.GetString(read.Data!), "NFS reads the REST write");
                NfsTestResult before = await m.GetAttributesAsync("x/from-rest.txt", ct);
                await Task.Delay(20, ct);
                await PutObjectAsync(n, "x/from-rest.txt", "WRITTEN OVER REST", ct);
                NfsTestResult after = await m.GetAttributesAsync("x/from-rest.txt", ct);
                Check.True(Later(after.Attributes!.ChangeTime, before.Attributes!.ChangeTime), "the change time moves when REST replaces the object (same size)");
                Check.Equal("WRITTEN OVER REST", Encoding.UTF8.GetString((await m.ReadAllAsync("x/from-rest.txt", ct)).Data!), "NFS reads the replacement");
            }
        }

        private static async Task ClientNetworksAsync(NfsNode n, CancellationToken ct)
        {
            NfsExport closed = await n.CreateExportAsync("closed", new List<string> { "10.9.0.0/16" }, NfsSquashEnum.None, false, String.Empty, ct);
            Check.Equal(OpenNfsMountV3Status.AccessDenied, await NfsTestMount.TryMountAsync(_Loopback, n.NfsPort, n.MountPort, "/closed", ct), "MOUNT refuses an address outside the networks");
            Check.Equal(OpenNfsMountV3Status.NoEntry, await NfsTestMount.TryMountAsync(_Loopback, n.NfsPort, n.MountPort, "/no-such-export", ct), "MOUNT of a missing export");
            await using (NfsTestMount m = await n.MountAsync(0, 0, ct))
            {
                Ok(await m.CreateFileAsync("ok.txt", ct), "allowed before");
                NfsExportRequest narrowed = new NfsExportRequest { Name = n.ExportName, ContainerName = n.Container, ClientNetworks = new List<string> { "192.0.2.0/24" }, Squash = NfsSquashEnum.None };
                await n.Server.Server.NfsExports!.UpdateAsync(n.ExportId, narrowed, ct);
                Check.Equal(OpenNfsV3Status.AccessDenied, (await m.CreateFileAsync("refused.txt", ct)).Status, "a mounted client outside the new networks is refused");
                Check.Equal(OpenNfsV3Status.AccessDenied, (await m.GetAttributesAsync("ok.txt", ct)).Status, "reads too");
            }
            await n.Server.Server.NfsExports!.DeleteAsync(closed.Id, ct);
        }

        private static async Task RefusalLogAsync(NfsNode n, CancellationToken ct)
        {
            List<NfsExport> closed = new List<NfsExport>();
            await using NfsDelegationClient client = await NfsDelegationClient.ConnectAsync(n.NfsPort, ct, backChannel: false);
            byte[] open = (await client.LookupAsync(null, n.ExportName, ct)).File;
            foreach (string name in new string[] { "shut-a", "shut-b" })
            {
                closed.Add(await n.CreateExportAsync(name, new List<string> { "10.9.0.0/16" }, NfsSquashEnum.None, false, String.Empty, ct));
                for (int i = 0; i < 3; i++) Check.Equal(nfsstat4.NFS4ERR_NOENT, (await client.LookupAsync(null, name, ct)).Status, "NFSv4 does not show the export");
            }
            NfsExportRequest narrowed = new NfsExportRequest { Name = n.ExportName, ContainerName = n.Container, ClientNetworks = new List<string> { "192.0.2.0/24" }, Squash = NfsSquashEnum.None };
            await n.Server.Server.NfsExports!.UpdateAsync(n.ExportId, narrowed, ct);
            for (int i = 0; i < 3; i++) Check.True(await client.GetAttributesAsync(open, ct) != nfsstat4.NFS4_OK, "a handle of a narrowed export is refused");
            foreach ((string name, string networks) in new (string, string)[] { ("shut-a", "10.9.0.0/16"), ("shut-b", "10.9.0.0/16"), (n.ExportName, "192.0.2.0/24") })
            {
                string line = "NFS access to /" + name + " refused for 127.0.0.1: not in client networks " + networks;
                Check.True(await TestWait.UntilAsync(async () => await LoggedAsync(n, line, ct) > 0, ct, TimeSpan.FromSeconds(5)), "the log says: " + line);
                Check.Equal(1, await LoggedAsync(n, line, ct), "times it says so");
            }
            foreach (NfsExport export in closed) await n.Server.Server.NfsExports!.DeleteAsync(export.Id, ct);
        }

        private static async Task<int> LoggedAsync(NfsNode n, string text, CancellationToken ct)
        {
            using FileStream file = new FileStream(n.Server.LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using StreamReader reader = new StreamReader(file);
            return (await reader.ReadToEndAsync(ct)).Split(text).Length - 1;
        }

        private static async Task ReadOnlyAsync(NfsNode n, CancellationToken ct)
        {
            await PutObjectAsync(n, "ro/file.txt", "keep", ct);
            await n.CreateExportAsync("ro-export", new List<string> { _Loopback }, NfsSquashEnum.None, true, "ro", ct);
            await using (NfsTestMount m = await NfsTestMount.MountAsync(_Loopback, n.NfsPort, n.MountPort, "/ro-export", 0, 0, ct))
            {
                Check.Equal("keep", Encoding.UTF8.GetString((await m.ReadAllAsync("file.txt", ct)).Data!), "reads work");
                Check.Equal(OpenNfsV3Status.ReadOnlyFileSystem, (await m.WriteAsync("file.txt", 0, Encoding.UTF8.GetBytes("x"), OpenNfsWriteStability.FileSync, ct)).Status, "write");
                Check.Equal(OpenNfsV3Status.ReadOnlyFileSystem, (await m.CreateFileAsync("new.txt", ct)).Status, "create");
                Check.Equal(OpenNfsV3Status.ReadOnlyFileSystem, (await m.RemoveAsync("file.txt", ct)).Status, "remove");
                Check.Equal(OpenNfsV3Status.ReadOnlyFileSystem, (await m.SetAttributesAsync("file.txt", new OpenNfsV3SetAttributes(mode: 420), ct)).Status, "chmod");
            }
        }

        private static async Task SquashAsync(NfsNode n, CancellationToken ct)
        {
            await n.CreateExportAsync("sq-root", new List<string> { _Loopback }, NfsSquashEnum.Root, false, String.Empty, ct);
            await n.CreateExportAsync("sq-all", new List<string> { _Loopback }, NfsSquashEnum.All, false, String.Empty, ct);
            await using (NfsTestMount root = await NfsTestMount.MountAsync(_Loopback, n.NfsPort, n.MountPort, "/sq-root", 0, 0, ct))
            {
                // The container root belongs to root (0755 by default), so a squashed root cannot create there: use a folder
                // anyone may write.
                await using (NfsTestMount open = await n.MountAsync(0, 0, ct))
                {
                    Ok(await open.MakeDirectoryAsync("drop", ct), "mkdir");
                    Ok(await open.SetAttributesAsync("drop", new OpenNfsV3SetAttributes(mode: 511), ct), "chmod 0777");
                }
                Ok(await root.CreateFileAsync("drop/by-root.txt", ct), "create as squashed root");
                Check.Equal(_Nobody, await n.UidAsync("drop/by-root.txt", ct), "Root squash maps uid 0 to the anonymous uid");
                await using (NfsTestMount user = await root.AsUserAsync(_Loopback, n.NfsPort, n.MountPort, _User, _Group, ct))
                {
                    Ok(await user.CreateFileAsync("drop/by-user.txt", ct), "create as a user");
                    Check.Equal(_User, await n.UidAsync("drop/by-user.txt", ct), "Root squash keeps other users");
                }
            }
            await using (NfsTestMount all = await NfsTestMount.MountAsync(_Loopback, n.NfsPort, n.MountPort, "/sq-all", _User, _Group, ct))
            {
                Ok(await all.CreateFileAsync("drop/by-all.txt", ct), "create with All squash");
                Check.Equal(_Nobody, await n.UidAsync("drop/by-all.txt", ct), "All squash maps every user");
            }
            await using (NfsTestMount none = await n.MountAsync(0, 0, ct))
            {
                Ok(await none.CreateFileAsync("drop/by-real-root.txt", ct), "create with None");
                Check.Equal(0U, await n.UidAsync("drop/by-real-root.txt", ct), "None keeps root");
            }
        }

        private static async Task ModeBitsAsync(NfsNode n, CancellationToken ct)
        {
            await using (NfsTestMount root = await n.MountAsync(0, 0, ct))
            await using (NfsTestMount user = await root.AsUserAsync(_Loopback, n.NfsPort, n.MountPort, _User, _Group, ct))
            await using (NfsTestMount other = await root.AsUserAsync(_Loopback, n.NfsPort, n.MountPort, _Other, _Other, ct))
            {
                Ok(await root.MakeDirectoryAsync("locked", ct), "mkdir as root");
                Ok(await root.SetAttributesAsync("locked", new OpenNfsV3SetAttributes(mode: 448), ct), "chmod 0700");
                Ok(await root.CreateFileAsync("locked/secret.txt", ct), "file inside");
                Check.Equal(OpenNfsV3Status.AccessDenied, (await user.HandleAsync("locked/secret.txt", ct)).Status, "no search permission on the folder");
                Check.Equal(OpenNfsV3Status.AccessDenied, (await user.CreateFileAsync("top.txt", ct)).Status, "no write permission on the root folder");

                Ok(await root.MakeDirectoryAsync("shared", ct), "mkdir shared");
                Ok(await root.SetAttributesAsync("shared", new OpenNfsV3SetAttributes(mode: 511), ct), "chmod 0777");
                Ok(await user.CreateFileAsync("shared/mine.txt", ct), "user creates in an open folder");
                Check.Equal(_User, await n.UidAsync("shared/mine.txt", ct), "owned by the caller");
                Check.Equal(_Group, await n.GidAsync("shared/mine.txt", ct), "in the caller's group");
                Ok(await user.WriteAsync("shared/mine.txt", 0, Encoding.ASCII.GetBytes("private"), OpenNfsWriteStability.FileSync, ct), "owner writes");
                Ok(await user.SetAttributesAsync("shared/mine.txt", new OpenNfsV3SetAttributes(mode: 384), ct), "owner chmods 0600");
                Check.Equal(OpenNfsV3Status.AccessDenied, (await other.ReadAllAsync("shared/mine.txt", ct)).Status, "others cannot read 0600");
                Check.Equal(OpenNfsV3Status.AccessDenied, (await other.WriteAsync("shared/mine.txt", 0, Encoding.ASCII.GetBytes("x"), OpenNfsWriteStability.FileSync, ct)).Status, "others cannot write 0600");
                Check.Equal(OpenNfsV3Status.PermissionDenied, (await other.SetAttributesAsync("shared/mine.txt", new OpenNfsV3SetAttributes(mode: 511), ct)).Status, "only the owner chmods");
                Check.Equal(OpenNfsV3Status.PermissionDenied, (await user.SetAttributesAsync("shared/mine.txt", new OpenNfsV3SetAttributes(userId: _Other), ct)).Status, "only root gives a file away");
                Ok(await root.SetAttributesAsync("shared/mine.txt", new OpenNfsV3SetAttributes(userId: _Other), ct), "root chowns");
                Check.Equal(_Other, await n.UidAsync("shared/mine.txt", ct), "new owner");
                Check.Equal("private", Encoding.ASCII.GetString((await root.ReadAllAsync("shared/mine.txt", ct)).Data!), "root reads anything");

                Ok(await root.SetAttributesAsync("shared", new OpenNfsV3SetAttributes(mode: 1023), ct), "chmod 1777 (sticky)");
                Ok(await user.CreateFileAsync("shared/user2.txt", ct), "user file in a sticky folder");
                Check.Equal(OpenNfsV3Status.PermissionDenied, (await other.RemoveAsync("shared/user2.txt", ct)).Status, "a sticky folder keeps others from removing");
                Check.Equal(OpenNfsV3Status.PermissionDenied, (await other.RenameAsync("shared/user2.txt", "shared/stolen.txt", ct)).Status, "or renaming");
                Ok(await user.RemoveAsync("shared/user2.txt", ct), "the owner removes");

                n.Server.Settings!.Files.EnforceModeBits = false;
                try
                {
                    Ok(await other.ReadAllAsync("shared/mine.txt", ct), "Files.EnforceModeBits false: no checks");
                }
                finally
                {
                    n.Server.Settings!.Files.EnforceModeBits = true;
                }
            }
        }

        private static async Task FolderTimesAsync(NfsNode n, CancellationToken ct)
        {
            await using (NfsTestMount m = await n.MountAsync(0, 0, ct))
            {
                Ok(await m.MakeDirectoryAsync("t", ct), "mkdir");
                Ok(await m.MakeDirectoryAsync("t2", ct), "mkdir target");
                OpenNfsV3Attributes a0 = (await m.GetAttributesAsync("t", ct)).Attributes!;
                await Task.Delay(1100, ct);
                Ok(await m.CreateFileAsync("t/f.txt", ct), "create");
                OpenNfsV3Attributes a1 = (await m.GetAttributesAsync("t", ct)).Attributes!;
                Check.True(Later(a1.ModifyTime, a0.ModifyTime), "create moves the folder's mtime");
                Check.True(Later(a1.ChangeTime, a0.ChangeTime), "and its ctime");
                await Task.Delay(1100, ct);
                OpenNfsV3Attributes t2before = (await m.GetAttributesAsync("t2", ct)).Attributes!;
                Ok(await m.RenameAsync("t/f.txt", "t2/f.txt", ct), "rename across folders");
                OpenNfsV3Attributes a2 = (await m.GetAttributesAsync("t", ct)).Attributes!;
                OpenNfsV3Attributes t2after = (await m.GetAttributesAsync("t2", ct)).Attributes!;
                Check.True(Later(a2.ModifyTime, a1.ModifyTime), "rename moves the source folder's mtime");
                Check.True(Later(t2after.ModifyTime, t2before.ModifyTime), "and the target folder's");
                await Task.Delay(1100, ct);
                Ok(await m.RemoveAsync("t2/f.txt", ct), "remove");
                OpenNfsV3Attributes t2gone = (await m.GetAttributesAsync("t2", ct)).Attributes!;
                Check.True(Later(t2gone.ModifyTime, t2after.ModifyTime), "remove moves the folder's mtime");
            }
        }

        private static async Task<OpenNfsV3Attributes> AttributesAsync(NfsTestMount m, string path, CancellationToken ct)
        {
            NfsTestResult result = await m.GetAttributesAsync(path, ct);
            Ok(result, "attributes of '" + path + "'");
            return result.Attributes!;
        }

        // A change and the folders whose change attribute it must move.
        private static async Task MovesAsync(NfsTestMount m, string what, Func<Task> change, CancellationToken ct, params string[] folders)
        {
            Dictionary<string, OpenNfsV3Attributes> before = new Dictionary<string, OpenNfsV3Attributes>(StringComparer.Ordinal);
            foreach (string folder in folders) before[folder] = await AttributesAsync(m, folder, ct);
            await change();
            foreach (string folder in folders)
            {
                bool moved = await TestWait.UntilAsync(async () => Later((await AttributesAsync(m, folder, ct)).ChangeTime, before[folder].ChangeTime), ct, TimeSpan.FromSeconds(10));
                Check.True(moved, what + " moves the change time of '" + folder + "'");
                Check.True(Later((await AttributesAsync(m, folder, ct)).ModifyTime, before[folder].ModifyTime), what + " moves the modification time of '" + folder + "'");
            }
        }

        private static async Task SendOkAsync(HttpClient http, HttpMethod method, string path, string? body, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, path))
            {
                if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using (HttpResponseMessage response = await http.SendAsync(request, ct))
                {
                    if ((int)response.StatusCode >= 300) throw new InvalidOperationException(method + " " + path + " answered " + (int)response.StatusCode);
                }
            }
        }

        private static async Task OtherProtocolFolderTimesAsync(NfsNode n, CancellationToken ct)
        {
            HttpClient http = n.Server.Client;
            string container = "/v1.0/containers/" + n.Container;
            await using (NfsTestMount m = await n.MountAsync(0, 0, ct))
            {
                // "docs" is implicit (NfsNode wrote docs/readme.txt over REST); "made" has a row of its own.
                Ok(await m.MakeDirectoryAsync("made", ct), "mkdir");
                foreach (string folder in new string[] { "docs", "made", String.Empty })
                {
                    string prefix = folder.Length == 0 ? String.Empty : folder + "/";
                    await MovesAsync(m, "a REST write", () => PutObjectAsync(n, prefix + "rest.txt", "1", ct), ct, folder);
                    await MovesAsync(m, "a data-type command", () => SendOkAsync(http, HttpMethod.Post, container + "/command?key=" + prefix + "tags", "{\"Command\":\"SADD\",\"Arguments\":[\"a\"]}", ct), ct, folder);
                    await MovesAsync(m, "a REST delete", () => SendOkAsync(http, HttpMethod.Delete, container + "/object?key=" + prefix + "rest.txt", null, ct), ct, folder);
                }

                // A key that makes folders: the one above the first new folder changes too.
                await MovesAsync(m, "a write that makes folders", () => PutObjectAsync(n, "docs/a/b/c.txt", "1", ct), ct, "docs");
                await MovesAsync(m, "a delete that takes them", () => SendOkAsync(http, HttpMethod.Delete, container + "/object?key=docs/a/b/c.txt", null, ct), ct, "docs");

                // Over NFS too: in Durable mode the folder goes with its last name, and the folder above it changes.
                await PutObjectAsync(n, "docs/brief/x.txt", "1", ct);
                await TestWait.UntilAsync(async () => (await m.HandleAsync("docs/brief/x.txt", ct)).Ok, ct, TimeSpan.FromSeconds(5));
                await Task.Delay(500, ct);
                OpenNfsV3Attributes above = await AttributesAsync(m, "docs", ct);
                Ok(await m.RemoveAsync("docs/brief/x.txt", ct), "remove");
                if (!(await m.HandleAsync("docs/brief", ct)).Ok)
                    Check.True(Later((await AttributesAsync(m, "docs", ct)).ChangeTime, above.ChangeTime), "a folder that goes with its last name moves the change time of the folder above it");

                // Replacing an object adds no name.
                await PutObjectAsync(n, "docs/readme.txt", "again", ct);
                await Task.Delay(500, ct);
                OpenNfsV3Attributes still = await AttributesAsync(m, "docs", ct);
                await PutObjectAsync(n, "docs/readme.txt", "and again", ct);
                await Task.Delay(500, ct);
                Check.True(!Later((await AttributesAsync(m, "docs", ct)).ChangeTime, still.ChangeTime), "replacing an object does not move its folder's times");
            }
        }

        private static async Task ChangeAttributeAcrossNodesAsync(NfsNode n, CancellationToken ct)
        {
            await using (TwoNodeCluster cluster = await TwoNodeCluster.StartAsync(EnableNfs, ct))
            {
                NfsCluster c = await NfsCluster.CreateAsync(cluster, ct);
                using (HttpClient http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + cluster.SettingsA.Rest.Port) })
                await using (NfsTestMount a = await NfsTestMount.MountAsync(_Loopback, cluster.SettingsA.Nfs.Port, cluster.SettingsA.Nfs.MountPort, "/" + c.ExportName, 0, 0, ct))
                await using (NfsTestMount b = await NfsTestMount.MountAsync(_Loopback, cluster.SettingsB.Nfs.Port, cluster.SettingsB.Nfs.MountPort, "/" + c.ExportName, 0, 0, ct))
                {
                    Task PutAsync(string key, string text) => PutRawAsync(http, c.Container, key, text, ct);
                    await PutAsync("docs/one.txt", "1");
                    await MovesAsync(b, "a REST write on node A", () => PutAsync("docs/two.txt", "2"), ct, "docs");
                    await MovesAsync(b, "a REST write of the root on node A", () => PutAsync("top.txt", "2"), ct, String.Empty);
                    await MovesAsync(b, "an NFS create on node A", async () => Ok(await a.CreateFileAsync("docs/three.txt", ct), "create"), ct, "docs");
                    await MovesAsync(b, "a REST delete on node A", () => SendOkAsync(http, HttpMethod.Delete, "/v1.0/containers/" + c.Container + "/object?key=docs/two.txt", null, ct), ct, "docs");

                    // Node B wrote the file through its buffer; what node A writes afterwards shows on node B.
                    Ok(await b.WriteAsync("docs/three.txt", 0, Encoding.ASCII.GetBytes("from B"), OpenNfsWriteStability.Unstable, ct), "write on B");
                    Ok(await b.CommitAsync("docs/three.txt", ct), "commit on B");
                    OpenNfsV3Attributes before = await AttributesAsync(b, "docs/three.txt", ct);
                    await PutAsync("docs/three.txt", "FROM A");
                    Check.True(Later((await AttributesAsync(b, "docs/three.txt", ct)).ChangeTime, before.ChangeTime), "a REST write on node A moves the file's change time on node B");

                    // A node whose clock is behind still moves the change time: put the folder's times ahead, as such a node finds them.
                    int ahead = await NfsCluster.ExecAsync(cluster, "UPDATE fs_root_attributes SET changed_utc = now() + interval '1 hour';", ct)
                        + await NfsCluster.ExecAsync(cluster, "UPDATE fs_folder_changes SET changed_utc = now() + interval '1 hour';", ct);
                    Check.True(ahead >= 2, "the root and the implicit folder have stored times: " + ahead);
                    foreach (string folder in new string[] { "docs", String.Empty })
                    {
                        OpenNfsV3Attributes high = await AttributesAsync(b, folder, ct);
                        await PutAsync((folder.Length == 0 ? String.Empty : folder + "/") + "late.txt", "3");
                        bool moved = await TestWait.UntilAsync(async () => Later((await AttributesAsync(b, folder, ct)).ChangeTime, high.ChangeTime), ct, TimeSpan.FromSeconds(10));
                        Check.True(moved, "a node whose clock is behind moves the change time of '" + folder + "'");
                    }
                }
            }
        }

        private static async Task PutRawAsync(HttpClient http, string container, string key, string text, CancellationToken token)
        {
            using (HttpContent content = new StringContent(text, Encoding.UTF8, "text/plain"))
            {
                HttpResponseMessage response = await http.PutAsync("/v1.0/containers/" + container + "/object?key=" + Uri.EscapeDataString(key), content, token);
                if ((int)response.StatusCode >= 300) throw new InvalidOperationException("PUT object " + key + " answered " + (int)response.StatusCode);
            }
        }

        private static async Task HandlesAsync(NfsNode n, CancellationToken ct)
        {
            await using (NfsTestMount m = await n.MountAsync(0, 0, ct))
            {
                NfsTestResult made = await m.CreateFileAsync("h.txt", ct);
                Ok(made, "create");
                byte[] handle = made.Handle!;
                Check.Equal(36, handle.Length, "an object handle is 36 bytes");
                OpenNfsV3GetAttributesResult good = await m.Client.Files.GetAttributesV3Async(handle, ct);
                Check.True(good.IsSuccess, "the handle resolves");
                byte[] forged = (byte[])handle.Clone();
                forged[12] ^= 0x01;
                Check.True(await RefusedAsync(m, forged, ct), "a handle with another object ID and the old tag is refused");
                byte[] truncated = new byte[20];
                Array.Copy(handle, truncated, truncated.Length);
                Check.True(await RefusedAsync(m, truncated, ct), "a truncated handle is refused");
                Ok(await m.RemoveAsync("h.txt", ct), "remove");
                Check.True(await RefusedAsync(m, handle, ct), "a removed object's handle is stale");
            }
        }

        private static async Task UnlinkWhileOpenAsync(NfsNode n, CancellationToken ct)
        {
            await using (NfsTestMount m = await n.MountAsync(0, 0, ct))
            {
                NfsV40TestClient four = await NfsV40TestClient.StartAsync(m.Client, "unlinker", n.ExportName, ct);
                NfsV40TestClient second = await NfsV40TestClient.StartAsync(m.Client, "second", n.ExportName, ct);
                foreach (bool rename in new bool[] { false, true })
                {
                    string how = rename ? "replaced" : "removed";
                    string name = how + ".txt";
                    byte[] text = Encoding.ASCII.GetBytes("still here");
                    byte[] handle = (await m.CreateFileAsync(name, ct)).Handle!;
                    Ok(await m.WriteAsync(name, 0, text, OpenNfsWriteStability.FileSync, ct), "write");
                    (OpenNfsV40Status status, OpenNfsV40StateId? open) = await four.OpenAsync(name, OpenNfsV40ShareAccess.Both, OpenNfsV40ShareDeny.None, ct);
                    Check.Equal(OpenNfsV40Status.Ok, status, "open");
                    (OpenNfsV40Status again, OpenNfsV40StateId? other) = await second.OpenAsync(name, OpenNfsV40ShareAccess.Read, OpenNfsV40ShareDeny.None, ct);
                    Check.Equal(OpenNfsV40Status.Ok, again, "another client opens it too");

                    if (rename)
                    {
                        Ok(await m.CreateFileAsync("other.txt", ct), "create another");
                        Ok(await m.WriteAsync("other.txt", 0, Encoding.ASCII.GetBytes("new"), OpenNfsWriteStability.FileSync, ct), "write another");
                        Ok(await m.RenameAsync("other.txt", name, ct), "rename over the open file");
                        Check.Equal("new", Encoding.ASCII.GetString((await m.ReadAllAsync(name, ct)).Data!), "the name leads to the new file");
                    }
                    else
                    {
                        Ok(await m.RemoveAsync(name, ct), "remove the open file");
                        Check.True((await m.GetAttributesAsync(name, ct)).Status != OpenNfsV3Status.Ok, "the name is gone");
                    }

                    OpenNfsV3GetAttributesResult held = await m.Client.Files.GetAttributesV3Async(handle, ct);
                    Check.True(held.IsSuccess, "the handle of a file " + how + " while open is not stale");
                    Check.Equal(0U, held.Attributes!.LinkCount, "it has no names");
                    Check.True((await m.Client.Files.WriteV3Async(handle, 10, OpenNfsWriteStability.FileSync, Encoding.ASCII.GetBytes("!"), ct)).IsSuccess, "it can be written");
                    OpenNfsV3ReadResult read = await m.Client.Files.ReadV3Async(handle, 0, 100, ct);
                    Check.Equal("still here!", Encoding.ASCII.GetString(read.Data.ToArray()), "and read");

                    Check.Equal(OpenNfsV40Status.Ok, await four.CloseAsync(handle, open!, ct), "CLOSE of a file " + how + " while open");
                    Check.True((await m.Client.Files.GetAttributesV3Async(handle, ct)).IsSuccess, "the other client still holds it");
                    Check.Equal(OpenNfsV40Status.Ok, await second.CloseAsync(handle, other!, ct), "the last CLOSE");
                    bool stale = await TestWait.UntilAsync(async () => !(await m.Client.Files.GetAttributesV3Async(handle, ct)).IsSuccess, ct, TimeSpan.FromSeconds(10));
                    Check.True(stale, "after the last close the handle is stale");
                }
            }
        }

        private static async Task HandlesAcrossNodesAsync(NfsNode n, CancellationToken ct)
        {
            await using (TwoNodeCluster cluster = await TwoNodeCluster.StartAsync(EnableNfs, ct))
            {
                NfsCluster c = await NfsCluster.CreateAsync(cluster, ct);
                await using (NfsTestMount a = await NfsTestMount.MountAsync(_Loopback, cluster.SettingsA.Nfs.Port, cluster.SettingsA.Nfs.MountPort, "/" + c.ExportName, 0, 0, ct))
                await using (NfsTestMount b = await NfsTestMount.MountAsync(_Loopback, cluster.SettingsB.Nfs.Port, cluster.SettingsB.Nfs.MountPort, "/" + c.ExportName, 0, 0, ct))
                {
                    Check.True(a.RootHandle.AsSpan().SequenceEqual(b.RootHandle), "both nodes answer the same root handle");
                    NfsTestResult made = await a.CreateFileAsync("shared.txt", ct);
                    Ok(made, "create on A");
                    Ok(await a.WriteAsync("shared.txt", 0, Encoding.ASCII.GetBytes("from A"), OpenNfsWriteStability.FileSync, ct), "write on A");
                    OpenNfsV3ReadResult read = await b.Client.Files.ReadV3Async(made.Handle!, 0, 100, ct);
                    Check.Equal("from A", Encoding.ASCII.GetString(read.Data.ToArray()), "B reads A's handle");

                    NfsExportRequest renamed = new NfsExportRequest { Name = c.ExportName + "-renamed", ContainerName = c.Container, ClientNetworks = new List<string> { _Loopback }, Squash = NfsSquashEnum.None };
                    await cluster.NodeA.NfsExports!.UpdateAsync(c.ExportId, renamed, ct);
                    OpenNfsV3GetAttributesResult after = await a.Client.Files.GetAttributesV3Async(made.Handle!, ct);
                    Check.True(after.IsSuccess, "a handle survives renaming its export (the handle names the export by ID)");
                }
            }
        }

        private static async Task LocksOneNodeAsync(NfsNode n, CancellationToken ct)
        {
            await using (NfsTestMount m = await n.MountAsync(0, 0, ct))
            {
                NfsTestResult made = await m.CreateFileAsync("lock.bin", ct);
                Ok(made, "create");
                await using (NfsLockClient locks = await NfsLockClient.ConnectAsync(_Loopback, n.LockPort, ct))
                {
                    Check.Equal(OpenNfsNlmV4Status.Granted, await locks.LockAsync(made.Handle!, "host-a", 1, 0, 100, true, false, ct), "first owner");
                    Check.Equal(OpenNfsNlmV4Status.Denied, await locks.LockAsync(made.Handle!, "host-b", 2, 50, 100, true, false, ct), "an overlapping exclusive lock of another owner is denied");
                    Check.Equal(OpenNfsNlmV4Status.Granted, await locks.LockAsync(made.Handle!, "host-b", 2, 100, 100, true, false, ct), "a range next to it is granted");
                    Check.Equal(OpenNfsNlmV4Status.Granted, await locks.UnlockAsync(made.Handle!, "host-a", 1, 0, 100, ct), "unlock");
                    Check.Equal(OpenNfsNlmV4Status.Granted, await locks.LockAsync(made.Handle!, "host-b", 2, 0, 100, true, false, ct), "granted once released");
                }
            }
        }

        private static async Task LocksTwoNodesAsync(NfsNode n, CancellationToken ct)
        {
            await using (TwoNodeCluster cluster = await TwoNodeCluster.StartAsync(EnableNfs, ct))
            {
                NfsCluster c = await NfsCluster.CreateAsync(cluster, ct);
                await using (NfsTestMount a = await NfsTestMount.MountAsync(_Loopback, cluster.SettingsA.Nfs.Port, cluster.SettingsA.Nfs.MountPort, "/" + c.ExportName, 0, 0, ct))
                await using (NfsLockClient lockA = await NfsLockClient.ConnectAsync(_Loopback, cluster.SettingsA.Nfs.LockManagerPort, ct))
                await using (NfsLockClient lockB = await NfsLockClient.ConnectAsync(_Loopback, cluster.SettingsB.Nfs.LockManagerPort, ct))
                {
                    NfsTestResult made = await a.CreateFileAsync("two.bin", ct);
                    Ok(made, "create");
                    Check.Equal(OpenNfsNlmV4Status.Granted, await lockA.LockAsync(made.Handle!, "client-a", 1, 0, 10, true, false, ct), "lock through A");
                    Check.Equal(OpenNfsNlmV4Status.Denied, await lockB.LockAsync(made.Handle!, "client-b", 1, 0, 10, true, false, ct), "the same range through B is denied");
                    Check.Equal(OpenNfsNlmV4Status.Granted, await lockB.LockAsync(made.Handle!, "client-b", 1, 10, 10, false, false, ct), "another range through B");
                    Check.Equal(OpenNfsNlmV4Status.Granted, await lockA.UnlockAsync(made.Handle!, "client-a", 1, 0, 10, ct), "unlock through A");
                    Check.Equal(OpenNfsNlmV4Status.Granted, await lockB.LockAsync(made.Handle!, "client-b", 1, 0, 10, true, false, ct), "granted through B once A released");
                }
            }
        }

        private static async Task GraceReclaimAsync(NfsNode n, CancellationToken ct)
        {
            await using (TwoNodeCluster cluster = await TwoNodeCluster.StartAsync(EnableNfs, ct))
            {
                NfsCluster c = await NfsCluster.CreateAsync(cluster, ct);
                byte[] handle;
                await using (NfsTestMount a = await NfsTestMount.MountAsync(_Loopback, cluster.SettingsA.Nfs.Port, cluster.SettingsA.Nfs.MountPort, "/" + c.ExportName, 0, 0, ct))
                {
                    NfsTestResult made = await a.CreateFileAsync("grace.bin", ct);
                    Ok(made, "create");
                    handle = made.Handle!;
                }
                await using (NfsLockClient lockA = await NfsLockClient.ConnectAsync(_Loopback, cluster.SettingsA.Nfs.LockManagerPort, ct))
                {
                    Check.Equal(OpenNfsNlmV4Status.Granted, await lockA.LockAsync(handle, "survivor", 7, 0, 10, true, false, ct), "lock through A");
                }

                // Node A dies: its instance lease lapses and is never renewed.
                await NfsCluster.ExecAsync(cluster, "UPDATE fs_state_instances SET expires_utc = now() - interval '1 second' WHERE instance_id = 'node-a';", ct);
                await cluster.NodeA.StopAsync();
                PepperX.Core.FileState.FileStateMaintenanceResult pass = await cluster.NodeB.FileState!.RunMaintenanceAsync(ct);
                Check.Equal(1, pass.NfsInstancesFailed, "the janitor on B sees A's lease lapsed and starts grace");

                await using (NfsLockClient lockB = await NfsLockClient.ConnectAsync(_Loopback, cluster.SettingsB.Nfs.LockManagerPort, ct))
                {
                    Check.Equal(OpenNfsNlmV4Status.DeniedGracePeriod, await lockB.LockAsync(handle, "newcomer", 9, 20, 10, true, false, ct), "a new lock waits out the grace period");
                    Check.Equal(OpenNfsNlmV4Status.Granted, await lockB.LockAsync(handle, "survivor", 7, 0, 10, true, true, ct), "the holder reclaims its lock through B");
                }
            }
        }

        private static async Task LapsedInstanceAsync(NfsNode n, CancellationToken ct)
        {
            await using (TwoNodeCluster cluster = await TwoNodeCluster.StartAsync(settings =>
            {
                EnableNfs(settings);
                settings.Files.LockLeaseSeconds = FilesSettings.MinLockLeaseSeconds;
                settings.Nfs.GracePeriodSeconds = NfsSettings.MinGracePeriodSeconds;
            }, ct))
            {
                NfsCluster c = await NfsCluster.CreateAsync(cluster, ct);
                byte[] handle;
                await using (NfsTestMount a = await NfsTestMount.MountAsync(_Loopback, cluster.SettingsA.Nfs.Port, cluster.SettingsA.Nfs.MountPort, "/" + c.ExportName, 0, 0, ct))
                {
                    NfsTestResult made = await a.CreateFileAsync("lapse.bin", ct);
                    Ok(made, "create");
                    handle = made.Handle!;
                }
                await using (NfsLockClient lockA = await NfsLockClient.ConnectAsync(_Loopback, cluster.SettingsA.Nfs.LockManagerPort, ct))
                {
                    Check.Equal(OpenNfsNlmV4Status.Granted, await lockA.LockAsync(handle, "survivor", 7, 0, 10, true, false, ct), "lock through A");
                }

                // Node A runs but was too slow to renew, and node B's janitor found its lease lapsed.
                await NfsCluster.ExecAsync(cluster, "UPDATE fs_state_instances SET expires_utc = now() - interval '1 second' WHERE protocol = 'Nfs' AND instance_id = 'node-a';", ct);
                await cluster.NodeB.FileState!.RunMaintenanceAsync(ct);
                bool again = await TestWait.UntilAsync(() => Task.FromResult(cluster.NodeA.Nfs!.LapsedRestarts == 1), ct, TimeSpan.FromSeconds(FilesSettings.MinLockLeaseSeconds * 2));
                Check.True(again, "node A's listeners started again");
                Check.True(await cluster.NodeA.FileState!.Nfs.RenewNodeAsync(ct) == 1, "node A holds a live instance lease again");

                await using (NfsLockClient lockA = await NfsLockClient.ConnectAsync(_Loopback, cluster.SettingsA.Nfs.LockManagerPort, ct))
                await using (NfsLockClient lockB = await NfsLockClient.ConnectAsync(_Loopback, cluster.SettingsB.Nfs.LockManagerPort, ct))
                {
                    Check.Equal(OpenNfsNlmV4Status.DeniedGracePeriod, await lockB.LockAsync(handle, "newcomer", 9, 0, 10, true, false, ct), "a new lock waits out the grace period");
                    Check.Equal(OpenNfsNlmV4Status.Granted, await lockA.LockAsync(handle, "survivor", 7, 0, 10, true, true, ct), "the holder reclaims its lock through A");
                    bool over = await TestWait.UntilAsync(async () =>
                    {
                        await cluster.NodeB.FileState!.RunMaintenanceAsync(ct);
                        return await lockA.LockAsync(handle, "later", 8, 20, 10, true, false, ct) == OpenNfsNlmV4Status.Granted;
                    }, ct, TimeSpan.FromSeconds(NfsSettings.MinGracePeriodSeconds * 3));
                    Check.True(over, "after the grace period node A grants a new lock");
                    Check.Equal(OpenNfsNlmV4Status.Denied, await lockB.LockAsync(handle, "newcomer", 9, 20, 10, true, false, ct), "which holds on node B");
                    Check.Equal(OpenNfsNlmV4Status.Denied, await lockB.LockAsync(handle, "newcomer", 9, 0, 10, true, false, ct), "as does the reclaimed one");
                }
            }
        }

        private static async Task LapsedAloneAsync(NfsNode shared, CancellationToken ct)
        {
            await using (NfsNode n = await NfsNode.StartAsync(settings =>
            {
                EnableNfs(settings);
                settings.Files.LockLeaseSeconds = FilesSettings.MinLockLeaseSeconds;
                settings.Nfs.GracePeriodSeconds = NfsSettings.MinGracePeriodSeconds;
            }, ct))
            {
                byte[] handle;
                await using (NfsTestMount m = await n.MountAsync(0, 0, ct))
                {
                    NfsTestResult made = await m.CreateFileAsync("alone.bin", ct);
                    Ok(made, "create");
                    handle = made.Handle!;
                }
                await using (NfsLockClient locks = await NfsLockClient.ConnectAsync(_Loopback, n.LockPort, ct))
                {
                    Check.Equal(OpenNfsNlmV4Status.Granted, await locks.LockAsync(handle, "survivor", 7, 0, 10, true, false, ct), "lock");
                }

                // The process stood still for longer than its lease (a suspended machine): maintenance finds the lease lapsed.
                PepperX.Core.FileState.FileStateService state = n.Server.Server.FileState!;
                await state.Nfs.RegisterInstanceAsync(state.NodeId, TimeSpan.FromMilliseconds(1), ct);
                await Task.Delay(20, ct);
                await state.RunMaintenanceAsync(ct);
                PepperX.Core.FileState.FileStateStatistics held = await state.Nfs.ReadStatisticsAsync(DateTimeOffset.UtcNow, ct);
                Check.True(held.GraceActive, "a grace period runs");
                Check.True(held.Reclaims >= 1, "the lock is held for its owner to take back");
                bool again = await TestWait.UntilAsync(() => Task.FromResult(n.Server.Server.Nfs!.LapsedRestarts == 1), ct, TimeSpan.FromSeconds(FilesSettings.MinLockLeaseSeconds * 2));
                Check.True(again, "the listeners started again");

                await using (NfsLockClient locks = await NfsLockClient.ConnectAsync(_Loopback, n.LockPort, ct))
                {
                    Check.Equal(OpenNfsNlmV4Status.DeniedGracePeriod, await locks.LockAsync(handle, "newcomer", 9, 0, 10, true, false, ct), "a new lock waits out the grace period");
                    Check.Equal(OpenNfsNlmV4Status.Granted, await locks.LockAsync(handle, "survivor", 7, 0, 10, true, true, ct), "the holder reclaims its lock");
                    bool over = await TestWait.UntilAsync(async () =>
                    {
                        await state.RunMaintenanceAsync(ct);
                        return await locks.LockAsync(handle, "later", 8, 20, 10, true, false, ct) == OpenNfsNlmV4Status.Granted;
                    }, ct, TimeSpan.FromSeconds(NfsSettings.MinGracePeriodSeconds * 3));
                    Check.True(over, "after the grace period new locks are granted");
                    Check.Equal(OpenNfsNlmV4Status.Denied, await locks.LockAsync(handle, "newcomer", 9, 0, 10, true, false, ct), "the reclaimed one still holds");
                }
            }
        }

        private static async Task TlsAsync(CancellationToken ct)
        {
            string directory = Path.Combine(Path.GetTempPath(), "px-nfs-tls-" + Guid.NewGuid().ToString("N"));
            try
            {
                WardenNfsCertificates.WriteServer(directory, out string certificateFile, out string keyFile);
                await using (NfsNode n = await NfsNode.StartAsync(settings =>
                {
                    EnableNfs(settings);
                    settings.Nfs.Tls.PemCertificateFile = certificateFile;
                    settings.Nfs.Tls.PemPrivateKeyFile = keyFile;
                }, ct))
                using (X509Certificate2 trusted = X509Certificate2.CreateFromPemFile(certificateFile, keyFile))
                using (X509Certificate2 stranger = WardenNfsCertificates.NewClient("stranger"))
                {
                    string name = "tls" + Guid.NewGuid().ToString("N").Substring(0, 8);
                    await n.Server.Server.NfsExports!.CreateAsync(new NfsExportRequest
                    {
                        Name = name,
                        ContainerName = n.Container,
                        ClientNetworks = new List<string> { _Loopback },
                        Squash = NfsSquashEnum.None,
                        RequireTls = true
                    }, ct);

                    await using (NfsTestMount m = await NfsTestMount.MountAsync(_Loopback, n.NfsPort, n.MountPort, "/" + name, 0, 0, Verifying(trusted), ct))
                    {
                        Ok(await m.CreateFileAsync("tls.txt", ct), "create over TLS");
                        Ok(await m.WriteAsync("tls.txt", 0, Encoding.ASCII.GetBytes("sealed"), OpenNfsWriteStability.FileSync, ct), "write over TLS");
                        Check.Equal("sealed", Encoding.ASCII.GetString((await m.ReadAllAsync("tls.txt", ct)).Data!), "read over TLS");
                        NfsTestResult handle = await m.HandleAsync("tls.txt", ct);
                        await using (NfsLockClient locks = await NfsLockClient.ConnectAsync(_Loopback, n.LockPort, Verifying(trusted), ct))
                        {
                            Check.Equal(OpenNfsNlmV4Status.Granted, await locks.LockAsync(handle.Handle!, "client-a", 1, 0, 10, true, false, ct), "a lock over TLS");
                            Check.Equal(OpenNfsNlmV4Status.Granted, await locks.UnlockAsync(handle.Handle!, "client-a", 1, 0, 10, ct), "unlock over TLS");
                        }

                        // The same handle over cleartext: the export refuses the call, not only MOUNT.
                        await using (NfsTestMount plain = await NfsTestMount.AttachAsync(_Loopback, n.NfsPort, n.MountPort, "/" + name, m.RootHandle, null, ct))
                        {
                            NfsTestResult refused = await plain.ReadAllAsync("tls.txt", ct);
                            Check.False(refused.Ok, "a cleartext read of an export with RequireTls is refused");
                        }
                    }

                    Check.True(await NfsTestMount.TryMountAsync(_Loopback, n.NfsPort, n.MountPort, "/" + name, ct) != OpenNfsMountV3Status.Ok, "a cleartext MOUNT is refused");
                    Check.Equal(OpenNfsMountV3Status.Ok, await NfsTestMount.TryMountAsync(_Loopback, n.NfsPort, n.MountPort, "/" + n.ExportName, ct), "an export without RequireTls still takes cleartext");
                    await Check.ThrowsAsync<Exception>(() => NfsTestMount.TryMountAsync(_Loopback, n.NfsPort, n.MountPort, "/" + name, Verifying(stranger), ct), "a client that does not trust the certificate ends the handshake");
                }
            }
            finally
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, true);
            }
        }

        /// <summary>
        /// Client TLS options that verify the server certificate: its name, and its chain up to the root given.
        /// </summary>
        private static RpcTlsClientOptions Verifying(X509Certificate2 root)
        {
            X509ChainPolicy policy = new X509ChainPolicy
            {
                TrustMode = X509ChainTrustMode.CustomRootTrust,
                RevocationMode = X509RevocationMode.NoCheck
            };
            policy.CustomTrustStore.Add(root);
            return new RpcTlsClientOptions("localhost") { ServerCertificateChainPolicy = policy };
        }

        private static async Task SizeDuringCommitAsync(NfsNode n, CancellationToken ct)
        {
            // Two requests that read the row before the commit and looked for buffered writes after it: the first read the row again,
            // the second gave the size from before the writes.
            const int files = 24;
            byte[] content = System.Text.Encoding.ASCII.GetBytes("content");
            await using NfsTestMount writer = await n.MountAsync(0, 0, ct);
            List<NfsTestMount> readers = new List<NfsTestMount>();
            try
            {
                for (int i = 0; i < 6; i++) readers.Add(await n.MountAsync(0, 0, ct));
                for (int round = 0; round < 6; round++)
                {
                    string folder = "round" + round;
                    Ok(await writer.MakeDirectoryAsync(folder, ct), "mkdir");
                    for (int i = 0; i < files; i++)
                    {
                        Ok(await writer.CreateFileAsync(folder + "/f" + i, ct), "create");
                        Ok(await writer.WriteAsync(folder + "/f" + i, 0, content, OpenNfsWriteStability.Unstable, ct), "write");
                    }
                    int file = 0;
                    Task committing = Task.Run(async () =>
                    {
                        for (int i = 0; i < files; i++)
                        {
                            Volatile.Write(ref file, i);
                            Ok(await writer.CommitAsync(folder + "/f" + i, ct), "commit");
                        }
                    }, ct);
                    await Task.WhenAll(readers.Select(reader => Task.Run(async () =>
                    {
                        while (!committing.IsCompleted)
                        {
                            string path = folder + "/f" + Volatile.Read(ref file);
                            NfsTestResult asked = await reader.GetAttributesAsync(path, ct);
                            Ok(asked, "getattr");
                            Check.Equal((long)content.Length, (long)asked.Attributes!.SizeBytes, "the size of " + path);
                        }
                    }, ct)));
                    await committing;
                }
            }
            finally
            {
                foreach (NfsTestMount reader in readers) await reader.DisposeAsync();
            }
        }

        private static async Task NameTakenAsync(NfsNode n, CancellationToken ct)
        {
            await using (NfsTestMount m = await n.MountAsync(0, 0, ct))
            {
                Ok(await m.MakeDirectoryAsync("taken", ct), "mkdir");
                Check.Equal(OpenNfsV3Status.AlreadyExists, (await m.MakeDirectoryAsync("taken", ct)).Status, "v3 mkdir of a taken name");
                byte[] root = (await m.Client.Directories.GetRootV40Async(ct)).ObjectFileHandle.ToArray();
                byte[] export = (await m.Client.Directories.LookupV40Async(root, n.ExportName, ct)).ObjectFileHandle.ToArray();
                Check.Equal(OpenNfsV40Status.Exists, (await m.Client.Directories.CreateDirectoryV40Async(export, "taken", ct)).Status, "v4.0 mkdir of a taken name");
                Check.Equal(OpenNfsV40Status.Exists, (await m.Client.Directories.CreateSymbolicLinkV40Async(export, "taken", "elsewhere", ct)).Status, "v4.0 symlink of a taken name");
                Check.Equal(OpenNfsV40Status.Ok, (await m.Client.Directories.CreateDirectoryV40Async(export, "free", ct)).Status, "v4.0 mkdir of a free name");

                // v3 looks the name up first, so only a race reaches the file system: one client makes the folder, the others are told that it exists.
                Task<NfsTestResult>[] race = Enumerable.Range(0, 8).Select(_ => m.MakeDirectoryAsync("race", ct)).ToArray();
                NfsTestResult[] raced = await Task.WhenAll(race);
                Check.Equal(1, raced.Count(r => r.Status == OpenNfsV3Status.Ok), "one of eight v3 clients makes the folder");
                Check.Equal(7, raced.Count(r => r.Status == OpenNfsV3Status.AlreadyExists), "and the others are told that it exists");
            }
        }

        private static async Task LockHolderAsync(NfsNode n, CancellationToken ct)
        {
            // The store OpenNFS drives, with holders as it names them for NLM, NFSv4.0, and NFSv4.1.
            await using MemoryNfsStateStore store = new MemoryNfsStateStore("n1");
            NfsStateRecorder recorder = new NfsStateRecorder(store, n.Server.Server.Nfs!.FileSystem);
            DateTimeOffset now = DateTimeOffset.UtcNow;
            await store.RegisterInstanceAsync("n1", TimeSpan.FromMinutes(5), ct);
            byte[] id = new byte[] { 0xb8, 0xde, 0xb8, 0x50, 0, 0, 0, 2 };
            byte[] linux = Encoding.ASCII.GetBytes("lock id:012345678901");
            byte[] nlm = Encoding.ASCII.GetBytes("1@a-host-with-a-really-rather-long-name");
            NfsStateLock Lock(string file, NfsLockOwner owner) => new NfsStateLock(file, "n1|" + owner.CallerName, "n1", owner, new NfsLockRange(10, 90), true);
            async Task HeldAsync(string file, NfsLockOwner holder, string caller, byte[] named)
            {
                await recorder.UpsertClientAsync(new NfsStateClient("n1|" + holder.CallerName, "id-" + file, "v", "n1", now.AddMinutes(5)), ct);
                Check.True((await recorder.TryAcquireLockAsync(Lock(file, holder), NfsStateConflictScope.AllInstances, now, ct)).Granted, file + ": the first lock");
                NfsStateLock wanted = Lock(file, new NfsLockOwner("other", new byte[] { 1 }, 1));
                NfsStateLockResult refused = await recorder.TryAcquireLockAsync(wanted, NfsStateConflictScope.AllInstances, now, ct);
                NfsStateLockResult tested = await recorder.TestLockAsync(wanted, NfsStateConflictScope.AllInstances, now, ct);
                foreach (NfsStateLockResult result in new NfsStateLockResult[] { refused, tested })
                {
                    Check.False(result.Granted, file + ": refused");
                    Check.Equal(caller, result.Conflict!.Owner.CallerName, file + ": the holder's caller");
                    Check.Equal(Convert.ToHexString(named), Convert.ToHexString(result.Conflict.Owner.OwnerHandle.Span), file + ": the holder's owner");
                    Check.Equal(10UL, result.Conflict.Range.Offset, file + ": where the held range starts");
                    Check.Equal(90UL, result.Conflict.Range.Length, file + ": how long it is");
                }
            }

            // OpenNFS sends the client ID that an NFSv4 owner begins with apart from it.
            await HeldAsync("v41", new NfsLockOwner("nfs41:b8deb85000000002", id.Concat(linux).ToArray(), 0), "nfs41:b8deb85000000002", id.Concat(linux).ToArray());
            await HeldAsync("v41-long", new NfsLockOwner("nfs41:b8deb85000000002", id.Concat(nlm).ToArray(), 0), "nfs41:b8deb85000000002", id.Concat(nlm.Take(20)).ToArray());
            await HeldAsync("v40", new NfsLockOwner("nfs4:7", id.Concat(linux).ToArray(), 0), "nfs4:7", id.Concat(linux).ToArray());
            await HeldAsync("nlm", new NfsLockOwner("host", nlm, 4), "host", nlm.Take(20).ToArray());
            await HeldAsync("nlm-short", new NfsLockOwner("host", new byte[] { 1, 2, 3 }, 4), "host", new byte[] { 1, 2, 3 });
        }

        private static async Task LinksAsync(NfsNode n, CancellationToken ct)
        {
            await using (NfsTestMount m = await n.MountAsync(0, 0, ct))
            {
                Ok(await m.MakeDirectoryAsync("l", ct), "mkdir");
                Ok(await m.CreateFileAsync("l/orig.txt", ct), "create");
                Ok(await m.WriteAsync("l/orig.txt", 0, Encoding.ASCII.GetBytes("linked"), OpenNfsWriteStability.FileSync, ct), "write");
                Ok(await m.SymlinkAsync("l/soft", "orig.txt", ct), "symlink");
                NfsTestResult soft = await m.HandleAsync("l/soft", ct);
                OpenNfsV3ReadLinkResult target = await m.Client.Files.ReadLinkV3Async(soft.Handle!, ct);
                Check.Equal("orig.txt", target.TargetPath, "readlink");
                // Both modes link (Memory hard links, FP3.12).
                NfsTestResult hard = await m.LinkAsync("l/orig.txt", "l/hard.txt", ct);
                Ok(hard, "hard link");
                Check.Equal(2U, (await m.GetAttributesAsync("l/orig.txt", ct)).Attributes!.LinkCount, "two names");
                Check.Equal("linked", Encoding.ASCII.GetString((await m.ReadAllAsync("l/hard.txt", ct)).Data!), "same bytes");
                OpenNfsV40LinkResult again = await m.Client.Directories.CreateHardLinkV40Async(soft.Handle!, (await m.HandleAsync("l", ct)).Handle!, "soft2", ct);
                Check.Equal(OpenNfsV40Status.NotSupported, again.Status, "a symbolic link has one name, and that is not an I/O error");
                Ok(await m.RemoveAsync("l/orig.txt", ct), "remove one name");
                Check.Equal("linked", Encoding.ASCII.GetString((await m.ReadAllAsync("l/hard.txt", ct)).Data!), "the other name keeps the bytes");
            }
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, Func<NfsNode, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(SuiteId, id, id + " " + name, async ct =>
            {
                await using (NfsNode node = await NfsNode.StartAsync(ct).ConfigureAwait(false))
                {
                    await body(node, ct).ConfigureAwait(false);
                }
            });
        }

        internal static void EnableNfs(PepperXSettings settings)
        {
            settings.Nfs.Enabled = true;
            settings.Nfs.Hostname = _Loopback;
            settings.Nfs.Port = FreePort();
            settings.Nfs.MountPort = FreePort();
            settings.Nfs.LockManagerPort = FreePort();
            settings.Nfs.RpcBindPort = 0;
        }

        internal static int FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        private static void Ok(NfsTestResult result, string what)
        {
            if (!result.Ok) throw new InvalidOperationException(what + ": NFS answered " + result.Status + ".");
        }

        private static bool Later(OpenNfsV3Time after, OpenNfsV3Time before)
        {
            return after.Seconds > before.Seconds || (after.Seconds == before.Seconds && after.Nanoseconds > before.Nanoseconds);
        }

        private static async Task<bool> RefusedAsync(NfsTestMount m, byte[] handle, CancellationToken ct)
        {
            try
            {
                OpenNfsV3GetAttributesResult r = await m.Client.Files.GetAttributesV3Async(handle, ct).ConfigureAwait(false);
                return !r.IsSuccess;
            }
            catch (OpenNfsV3StatusException)
            {
                return true;
            }
        }

        internal static async Task PutObjectAsync(NfsNode n, string key, string text, CancellationToken token)
        {
            using (HttpContent content = new StringContent(text, Encoding.UTF8, "text/plain"))
            {
                HttpResponseMessage response = await n.Server.Client.PutAsync("/v1.0/containers/" + n.Container + "/object?key=" + Uri.EscapeDataString(key), content, token).ConfigureAwait(false);
                if ((int)response.StatusCode >= 300) throw new InvalidOperationException("PUT object " + key + " answered " + (int)response.StatusCode);
            }
        }

        private static async Task<JsonElement> SendAsync(HttpClient http, HttpMethod method, string path, string? body, int expect, string what, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, path))
            {
                if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using (HttpResponseMessage response = await http.SendAsync(request, ct).ConfigureAwait(false))
                {
                    string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.Equal(expect, (int)response.StatusCode, what + " status (" + text + ")");
                    if (String.IsNullOrWhiteSpace(text)) return default;
                    using (JsonDocument doc = JsonDocument.Parse(text)) return doc.RootElement.Clone();
                }
            }
        }

        private static async Task ErrorAsync(HttpClient http, string body, int status, string? error, string what, CancellationToken ct)
        {
            JsonElement reply = await SendAsync(http, HttpMethod.Post, "/v1.0/admin/nfs/exports", body, status, what, ct).ConfigureAwait(false);
            if (error != null) Check.Equal(error, reply.GetProperty("Error").GetString(), what + " error");
        }

        #endregion
    }
}
