namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Net.WebSockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Client;
    using OpenCIFS.Protocol;
    using OpenNFS.Client;
    using OpenNFS.Protocol.V41.Generated;
    using PepperX.Core.Enums;
    using PepperX.Core.FileState;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Settings;
    using PepperX.Server;
    using Test.Shared.FileProtocols;
    using Touchstone.Core;

    /// <summary>
    /// The files and locks NFS and SMB clients hold, and their release by an administrator (archive/FILE_PROTOCOLS_PLAN.md FP16.6): the list over
    /// REST, the release of one and of everything a client holds, that the server's own memory lets go, what the client sees after,
    /// and a release asked of another controller than the one that serves the client.
    /// </summary>
    public static class FsHoldSuite
    {
        #region Public-Members

        /// <summary>
        /// Suite ID.
        /// </summary>
        public const string SuiteId = "FsHold";

        /// <summary>
        /// Cases skipped on the Memory target, with the reason.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> MemorySkips = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "AcrossNodes", "Two controllers on one database exist only in Durable mode" },
            { "GoneNode", "Two controllers on one database exist only in Durable mode" }
        };

        #endregion

        #region Private-Members

        private const string _User = "alice";
        private const string _Password = "correct-horse-battery";
        private const string _Loopback = "127.0.0.1";
        private const string _Holds = "/v1.0/admin/files/holds";
        private const string _Json = "application/json";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite (Durable target; retarget for Memory with <see cref="MemorySkips"/>).
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(SuiteId, "File protocols: open files and locks, and their release by an administrator", new List<TestCaseDescriptor>
            {
                Case("NfsV3Lock", "The NFSv3 lock of a client that vanished is listed and released; another client gets it, and the late unlock succeeds", NfsV3LockAsync),
                Case("NfsV40", "A released NFSv4.0 lock and open leave the server's memory; the client gets ADMIN_REVOKED", NfsV40Async),
                Case("NfsV41", "A released NFSv4.1 lock and open are revoked in the server's memory; the client gets ADMIN_REVOKED", NfsV41Async),
                Case("NfsOpenWithLock", "Releasing an NFSv4 open releases the locks taken through it, and those of no other open", NfsOpenWithLockAsync),
                Case("SmbOpen", "A released SMB open is closed on the server with its writes committed; the client gets FILE_CLOSED and its session goes on", SmbOpenAsync),
                Case("SmbLock", "A released SMB lock leaves the open; the late unlock gets RANGE_NOT_LOCKED", SmbLockAsync),
                Case("SmbDetached", "A durable open kept for a lost connection is listed as detached and can be released", SmbDetachedAsync),
                Case("SmbAge", "The age and the client of an SMB open and lock survive later changes of the file", SmbAgeAsync),
                Case("Client", "Everything one client holds is released, limited to the containers named, and nothing of another client", ClientAsync),
                Case("Query", "Filters and pages of the list; malformed queries and releases are refused", QueryAsync),
                Case("Surfaces", "WebSockets and MCP list and release as REST does, the OpenAPI document has the routes, and releases are counted", SurfacesAsync),
                Case("AcrossNodes", "A release asked of one controller reaches the memory of the other that serves the client, for NFS and SMB", AcrossNodesAsync),
                Case("GoneNode", "What a stopped controller's clients held can be released; an order to a server that does not answer is Pending", GoneNodeAsync)
            });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string caseId, string displayName, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(SuiteId, caseId, caseId + " " + displayName, body);
        }

        private static void Enable(PepperXSettings settings)
        {
            NfsNodeSuite.EnableNfs(settings);
            settings.Smb.Enabled = true;
            settings.Smb.Hostname = _Loopback;
            settings.Smb.Port = NfsNodeSuite.FreePort();
        }

        private static async Task<NfsNode> StartAsync(CancellationToken token)
        {
            NfsNode node = await NfsNode.StartAsync(Enable, token).ConfigureAwait(false);
            try
            {
                await ShareAsync(node.Server.Server, node.Container, token).ConfigureAwait(false);
                return node;
            }
            catch
            {
                await node.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        private static async Task ShareAsync(PepperXServer server, string container, CancellationToken token)
        {
            if (!await server.SmbAccounts!.ExistsAsync(_User, token).ConfigureAwait(false)) await server.SmbAccounts.CreateAsync(new SmbAccountRequest { Name = _User, Uid = 0, Gid = 0, Password = _Password }, token).ConfigureAwait(false);
            await server.SmbShares!.CreateAsync(new SmbShareRequest { Name = container, ContainerName = container, ClientNetworks = new List<string> { "127.0.0.0/8" }, Accounts = new List<string> { _User } }, token).ConfigureAwait(false);
            await server.Smb!.RefreshAsync(token).ConfigureAwait(false);
        }

        private static Task<SmbTestClient> SmbAsync(int port, string share, CancellationToken token, SmbDialect dialect = SmbDialect.Smb311)
        {
            return SmbTestClient.ConnectAsync(port, share, _User, _Password, token, dialect);
        }

        private static async Task<(int Status, JsonElement Json)> PostAsync(HttpClient http, string path, object body, CancellationToken token)
        {
            using (HttpContent content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, _Json))
            using (HttpResponseMessage response = await http.PostAsync(path, content, token).ConfigureAwait(false))
            {
                string text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                return ((int)response.StatusCode, JsonDocument.Parse(text.Length == 0 ? "{}" : text).RootElement.Clone());
            }
        }

        private static async Task<List<JsonElement>> ListAsync(HttpClient http, string query, CancellationToken token)
        {
            using (HttpResponseMessage response = await http.GetAsync(_Holds + query, token).ConfigureAwait(false))
            {
                string text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                Check.Equal(200, (int)response.StatusCode, "list: " + text);
                return JsonDocument.Parse(text).RootElement.GetProperty("Objects").EnumerateArray().Select(o => o.Clone()).ToList();
            }
        }

        private static async Task<JsonElement> OneAsync(HttpClient http, string query, string what, CancellationToken token)
        {
            List<JsonElement> holds = await ListAsync(http, query, token).ConfigureAwait(false);
            Check.Equal(1, holds.Count, what + ": " + String.Join(" ", holds.Select(h => h.GetRawText())));
            return holds[0];
        }

        private static async Task<JsonElement> ReleaseAsync(HttpClient http, object request, int released, string what, CancellationToken token)
        {
            (int status, JsonElement json) = await PostAsync(http, _Holds + "/release", request, token).ConfigureAwait(false);
            Check.Equal(200, status, what + ": " + json.GetRawText());
            Check.Equal(released, json.GetProperty("Released").GetInt32(), what + " releases: " + json.GetRawText());
            Check.Equal(released, json.GetProperty("Items").GetArrayLength(), what + " leaves nothing pending or failed: " + json.GetRawText());
            return json;
        }

        private static string Text(JsonElement hold, string field)
        {
            return hold.TryGetProperty(field, out JsonElement value) && value.ValueKind != JsonValueKind.Null ? value.ToString() : String.Empty;
        }

        internal static async Task ExpectAsync(Func<Task> action, NtStatus expected, string what)
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (OpenCifsClientException ex)
            {
                Check.True(ex.ToString().Contains(expected.ToString(), StringComparison.OrdinalIgnoreCase), what + ": expected " + expected + ", got " + ex.Message);
                return;
            }
            throw new InvalidOperationException(what + ": expected " + expected + ", but it succeeded.");
        }

        private static Smb2LockElement Range(ulong offset, ulong length, bool unlock = false)
        {
            return new Smb2LockElement { Offset = offset, Length = length, Flags = unlock ? Smb2LockFlags.Unlock : Smb2LockFlags.ExclusiveLock | Smb2LockFlags.FailImmediately };
        }

        private static async Task NfsV3LockAsync(CancellationToken ct)
        {
            await using NfsNode n = await StartAsync(ct).ConfigureAwait(false);
            HttpClient http = n.Server.Client;
            await using NfsTestMount m = await n.MountAsync(0, 0, ct).ConfigureAwait(false);
            byte[] handle = (await m.HandleAsync("docs/readme.txt", ct).ConfigureAwait(false)).Handle!;
            DateTime before = DateTime.UtcNow.AddSeconds(-1);
            await using (NfsLockClient gone = await NfsLockClient.ConnectAsync(_Loopback, n.LockPort, ct).ConfigureAwait(false))
            {
                Check.Equal(OpenNfsNlmV4Status.Granted, await gone.LockAsync(handle, "vanished", 42, 0, 10, true, false, ct).ConfigureAwait(false), "lock");
                Check.Equal(OpenNfsNlmV4Status.Granted, await gone.LockAsync(handle, "vanished", 42, 20, 5, false, false, ct).ConfigureAwait(false), "a second range of the same owner");
            }

            await using NfsLockClient other = await NfsLockClient.ConnectAsync(_Loopback, n.LockPort, ct).ConfigureAwait(false);
            Check.Equal(OpenNfsNlmV4Status.Denied, await other.LockAsync(handle, "waiting", 1, 0, 10, true, false, ct).ConfigureAwait(false), "held for a client that is gone");
            JsonElement hold = await OneAsync(http, "?kind=Lock&protocol=nfs&container=" + n.Container, "one lock owner is one entry", ct).ConfigureAwait(false);
            Check.Equal("nfs3", Text(hold, "ClientProtocol"), "client protocol");
            Check.Equal("vanished", Text(hold, "ClientName"), "client name");
            Check.Equal("42", Text(hold, "Owner"), "owner");
            Check.Equal(n.Container, Text(hold, "Container"), "container");
            Check.Equal("docs/readme.txt", Text(hold, "Path"), "path");
            Check.Equal(2, hold.GetProperty("Ranges").GetArrayLength(), "ranges");
            Check.True(hold.GetProperty("SinceUtc").GetDateTime() >= before && hold.GetProperty("AgeSeconds").GetInt64() < 120, "age: " + hold.GetRawText());
            Check.Equal(String.Empty, Text(hold, "LastSeenUtc"), "nothing says that an NFSv3 client is still there");
            Check.True(Text(hold, "NodeId").Length > 0 && hold.GetProperty("InstanceLive").GetBoolean(), "node");

            await ReleaseAsync(http, new { Id = Text(hold, "Id"), Reason = "test" }, 1, "release", ct).ConfigureAwait(false);
            Check.Equal(OpenNfsNlmV4Status.Granted, await other.LockAsync(handle, "waiting", 1, 0, 10, true, false, ct).ConfigureAwait(false), "another client gets the lock");
            Check.Equal(OpenNfsNlmV4Status.Granted, await other.UnlockAsync(handle, "vanished", 42, 0, 10, ct).ConfigureAwait(false), "the client that comes back unlocks without an error");
            Check.Equal(OpenNfsNlmV4Status.Denied, await other.LockAsync(handle, "third", 1, 0, 10, true, false, ct).ConfigureAwait(false), "and does not take the new owner's lock with it");
            (int again, JsonElement _) = await PostAsync(http, _Holds + "/release", new { Id = Text(hold, "Id") }, ct).ConfigureAwait(false);
            Check.Equal(404, again, "a second release finds nothing");
        }

        private static async Task NfsV40Async(CancellationToken ct)
        {
            await using NfsNode n = await StartAsync(ct).ConfigureAwait(false);
            HttpClient http = n.Server.Client;
            await using NfsTestMount m = await n.MountAsync(0, 0, ct).ConfigureAwait(false);
            byte[] file = (await m.HandleAsync("docs/readme.txt", ct).ConfigureAwait(false)).Handle!;
            NfsV40TestClient a = await NfsV40TestClient.StartAsync(m.Client, "four-a", n.ExportName + "/docs", ct).ConfigureAwait(false);
            NfsV40TestClient b = await NfsV40TestClient.StartAsync(m.Client, "four-b", n.ExportName + "/docs", ct).ConfigureAwait(false);
            (OpenNfsV40Status opened, OpenNfsV40StateId? oa) = await a.OpenAsync("readme.txt", OpenNfsV40ShareAccess.Both, OpenNfsV40ShareDeny.None, ct).ConfigureAwait(false);
            Check.Equal(OpenNfsV40Status.Ok, opened, "open");
            OpenNfsV40LockResult la = await a.LockAsync(file, oa!, 0, 10, ct).ConfigureAwait(false);
            Check.Equal(OpenNfsV40Status.Ok, la.Status, "lock");
            (OpenNfsV40Status openedB, OpenNfsV40StateId? ob) = await b.OpenAsync("readme.txt", OpenNfsV40ShareAccess.Both, OpenNfsV40ShareDeny.None, ct).ConfigureAwait(false);
            Check.Equal(OpenNfsV40Status.Ok, openedB, "b opens");
            Check.Equal(OpenNfsV40Status.Denied, (await b.LockAsync(file, ob!, 0, 10, ct).ConfigureAwait(false)).Status, "b's lock is denied");

            JsonElement held = await OneAsync(http, "?kind=Lock", "one lock", ct).ConfigureAwait(false);
            Check.Equal("nfs4.0", Text(held, "ClientProtocol"), "protocol");
            Check.Equal("four-a", Text(held, "ClientName"), "client name");
            Check.True(Text(held, "LastSeenUtc").Length > 0, "last seen: " + held.GetRawText());
            await ReleaseAsync(http, new { Id = Text(held, "Id") }, 1, "release the lock", ct).ConfigureAwait(false);
            Check.Equal(NfsV40TestClient.AdminRevoked, (await a.UnlockAsync(file, la.StateId!, 0, 10, ct).ConfigureAwait(false)).Status, "the server's memory has no such lock");
            OpenNfsV40LockResult lb = await b.LockAsync(file, ob!, 0, 10, ct).ConfigureAwait(false);
            Check.Equal(OpenNfsV40Status.Ok, lb.Status, "b gets the lock");

            List<JsonElement> opens = await ListAsync(http, "?kind=Open", ct).ConfigureAwait(false);
            Check.Equal(2, opens.Count, "both opens are still there");
            JsonElement open = opens.Single(o => Text(o, "ClientName") == "four-a");
            await ReleaseAsync(http, new { Id = Text(open, "Id") }, 1, "release the open", ct).ConfigureAwait(false);
            Check.Equal(NfsV40TestClient.AdminRevoked, await a.CloseAsync(file, oa!, ct).ConfigureAwait(false), "a's open is gone from the server's memory");
            Check.Equal(OpenNfsV40Status.Ok, (await b.UnlockAsync(file, lb.StateId!, 0, 10, ct).ConfigureAwait(false)).Status, "b unlocks");
            Check.Equal(OpenNfsV40Status.Ok, await b.CloseAsync(file, ob!, ct).ConfigureAwait(false), "b's is not");
            NfsV40TestClient c = await NfsV40TestClient.StartAsync(m.Client, "four-c", n.ExportName + "/docs", ct).ConfigureAwait(false);
            Check.Equal(OpenNfsV40Status.Ok, (await c.OpenAsync("readme.txt", OpenNfsV40ShareAccess.Both, OpenNfsV40ShareDeny.Both, ct).ConfigureAwait(false)).Status, "nobody else has the file open");
        }

        private static async Task NfsV41Async(CancellationToken ct)
        {
            await using NfsNode n = await StartAsync(ct).ConfigureAwait(false);
            HttpClient http = n.Server.Client;
            string path = n.ExportName + "/docs/readme.txt";
            await using NfsV41TestClient a = await NfsV41TestClient.ConnectAsync(n.NfsPort, "one-a", ct).ConfigureAwait(false);
            await using NfsV41TestClient b = await NfsV41TestClient.ConnectAsync(n.NfsPort, "one-b", ct).ConfigureAwait(false);
            (nfsstat4 opened, stateid4? oa) = await a.OpenAsync(path, 0, ct).ConfigureAwait(false);
            Check.Equal(nfsstat4.NFS4_OK, opened, "open");
            (nfsstat4 locked, stateid4? la) = await a.LockAsync(path, oa!, 0, 10, ct).ConfigureAwait(false);
            Check.Equal(nfsstat4.NFS4_OK, locked, "lock");
            (nfsstat4 openedB, stateid4? ob) = await b.OpenAsync(path, 0, ct).ConfigureAwait(false);
            Check.Equal(nfsstat4.NFS4_OK, openedB, "b opens");
            Check.Equal(nfsstat4.NFS4ERR_DENIED, (await b.LockAsync(path, ob!, 0, 10, ct).ConfigureAwait(false)).Status, "b's lock is denied");

            JsonElement held = await OneAsync(http, "?kind=Lock", "one lock", ct).ConfigureAwait(false);
            Check.Equal("nfs4.1", Text(held, "ClientProtocol"), "protocol");
            Check.Equal("one-a", Text(held, "ClientName"), "client name");
            await ReleaseAsync(http, new { Id = Text(held, "Id") }, 1, "release the lock", ct).ConfigureAwait(false);
            (nfsstat4 lockedB, stateid4? lb) = await b.LockAsync(path, ob!, 0, 10, ct).ConfigureAwait(false);
            Check.Equal(nfsstat4.NFS4_OK, lockedB, "b gets the lock");
            Check.Equal(nfsstat4.NFS4ERR_ADMIN_REVOKED, await a.WriteAsync(path, la!, ct).ConfigureAwait(false), "a write under the released lock");
            Check.Equal(nfsstat4.NFS4ERR_ADMIN_REVOKED, await a.UnlockAsync(path, la!, 0, 10, ct).ConfigureAwait(false), "the unlock");
            (nfsstat4 relocked, stateid4? la2) = await a.LockAsync(path, oa!, 20, 10, ct).ConfigureAwait(false);
            Check.Equal(nfsstat4.NFS4_OK, relocked, "the same owner locks again");
            Check.Equal(nfsstat4.NFS4_OK, await a.WriteAsync(path, la2!, ct).ConfigureAwait(false), "and the new lock is not revoked");
            Check.Equal(nfsstat4.NFS4_OK, await a.UnlockAsync(path, la2!, 20, 10, ct).ConfigureAwait(false), "and can be unlocked");

            JsonElement open = (await ListAsync(http, "?kind=Open", ct).ConfigureAwait(false)).Single(o => Text(o, "ClientName") == "one-a");
            await ReleaseAsync(http, new { Id = Text(open, "Id") }, 1, "release the open", ct).ConfigureAwait(false);
            Check.Equal(nfsstat4.NFS4ERR_ADMIN_REVOKED, await a.WriteAsync(path, oa!, ct).ConfigureAwait(false), "a write through the released open");
            Check.Equal(nfsstat4.NFS4_OK, await b.UnlockAsync(path, lb!, 0, 10, ct).ConfigureAwait(false), "b unlocks");
            Check.Equal(nfsstat4.NFS4_OK, await b.CloseAsync(path, ob!, ct).ConfigureAwait(false), "b closes");
            (nfsstat4 alone, stateid4? again) = await b.OpenAsync(path, 3, ct).ConfigureAwait(false);
            Check.Equal(nfsstat4.NFS4_OK, alone, "nobody else has the file open");
            Check.Equal(nfsstat4.NFS4_OK, await b.CloseAsync(path, again!, ct).ConfigureAwait(false), "b closes again");
            Check.Equal(nfsstat4.NFS4_OK, (await a.OpenAsync(path, 0, ct).ConfigureAwait(false)).Status, "a can open the file anew in the same session");
        }

        private static async Task NfsOpenWithLockAsync(CancellationToken ct)
        {
            await using NfsNode n = await StartAsync(ct).ConfigureAwait(false);
            HttpClient http = n.Server.Client;
            await using NfsTestMount m = await n.MountAsync(0, 0, ct).ConfigureAwait(false);
            byte[] file = (await m.HandleAsync("docs/readme.txt", ct).ConfigureAwait(false)).Handle!;
            string path = n.ExportName + "/docs/readme.txt";
            await using NfsLockClient other = await NfsLockClient.ConnectAsync(_Loopback, n.LockPort, ct).ConfigureAwait(false);
            NfsV40TestClient a = await NfsV40TestClient.StartAsync(m.Client, "four-a", n.ExportName + "/docs", ct).ConfigureAwait(false);
            (OpenNfsV40Status Status, OpenNfsV40StateId? State) oa = await a.OpenAsync("readme.txt", OpenNfsV40ShareAccess.Both, OpenNfsV40ShareDeny.None, ct).ConfigureAwait(false);
            Check.Equal(OpenNfsV40Status.Ok, (await a.LockAsync(file, oa.State!, 0, 10, ct).ConfigureAwait(false)).Status, "a NFSv4.0 lock");
            await using NfsV41TestClient b = await NfsV41TestClient.ConnectAsync(n.NfsPort, "one-b", ct).ConfigureAwait(false);
            (nfsstat4 Status, stateid4? State) ob = await b.OpenAsync(path, 0, ct).ConfigureAwait(false);
            Check.Equal(nfsstat4.NFS4_OK, (await b.LockAsync(path, ob.State!, 20, 10, ct).ConfigureAwait(false)).Status, "an NFSv4.1 lock");
            Check.Equal(4, (await ListAsync(http, String.Empty, ct).ConfigureAwait(false)).Count, "two opens and two locks");

            JsonElement first = (await ListAsync(http, "?kind=Open", ct).ConfigureAwait(false)).Single(o => Text(o, "ClientName") == "four-a");
            await ReleaseAsync(http, new { Id = Text(first, "Id") }, 1, "release the NFSv4.0 open", ct).ConfigureAwait(false);
            Check.Equal(OpenNfsNlmV4Status.Granted, await other.LockAsync(file, "waiting", 1, 0, 10, true, false, ct).ConfigureAwait(false), "its lock is free");
            Check.Equal(OpenNfsNlmV4Status.Denied, await other.LockAsync(file, "waiting", 1, 20, 10, true, false, ct).ConfigureAwait(false), "the other client's is not");
            JsonElement second = await OneAsync(http, "?kind=Open", "the other open is still there", ct).ConfigureAwait(false);
            await ReleaseAsync(http, new { Id = Text(second, "Id") }, 1, "release the NFSv4.1 open", ct).ConfigureAwait(false);
            Check.Equal(OpenNfsNlmV4Status.Granted, await other.LockAsync(file, "waiting", 1, 20, 10, true, false, ct).ConfigureAwait(false), "its lock is free");
            Check.Equal("waiting", Text(await OneAsync(http, String.Empty, "only the new lock is left", ct).ConfigureAwait(false), "ClientName"), "its client");
        }

        private static async Task SmbOpenAsync(CancellationToken ct)
        {
            await using NfsNode n = await StartAsync(ct).ConfigureAwait(false);
            HttpClient http = n.Server.Client;
            await using SmbTestClient a = await SmbAsync(n.Server.Settings!.Smb.Port, n.Container, ct).ConfigureAwait(false);
            await using SmbTestClient b = await SmbAsync(n.Server.Settings.Smb.Port, n.Container, ct).ConfigureAwait(false);
            OpenCifsClientOpenHandle held = await a.OpenAsync("held.txt", SmbTestClient.ReadWrite, SmbTestClient.ShareNone, Smb2CreateDisposition.Create, ct).ConfigureAwait(false);
            await a.Connection.WriteAsync(held, Encoding.ASCII.GetBytes("written"), 0, ct).ConfigureAwait(false);
            await a.Connection.LockAsync(held, new Smb2LockElement[] { Range(0, 4) }, ct).ConfigureAwait(false);
            await ExpectAsync(() => b.OpenAsync("held.txt", SmbTestClient.ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct), NtStatus.SharingViolation, "b while a holds it").ConfigureAwait(false);

            JsonElement hold = await OneAsync(http, "?kind=Open&protocol=Smb", "one open", ct).ConfigureAwait(false);
            Check.Equal("smb", Text(hold, "ClientProtocol"), "protocol");
            Check.Equal(_User + "@" + _Loopback, Text(hold, "ClientName"), "user and address");
            Check.Equal("held.txt", Text(hold, "Path"), "path");
            await ReleaseAsync(http, new { Id = Text(hold, "Id") }, 1, "release", ct).ConfigureAwait(false);
            Check.Equal(0, (await ListAsync(http, "?protocol=Smb", ct).ConfigureAwait(false)).Count, "the lock went with the open");
            Check.Equal("written", await http.GetStringAsync("/v1.0/containers/" + n.Container + "/object?key=held.txt", ct).ConfigureAwait(false), "what the client wrote is kept");
            OpenCifsClientOpenHandle next = await b.OpenAsync("held.txt", SmbTestClient.ReadWrite, SmbTestClient.ShareNone, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
            await ExpectAsync(() => a.Connection.WriteAsync(held, new byte[1], 0, ct), NtStatus.FileClosed, "a's next write").ConfigureAwait(false);
            await b.Connection.CloseAsync(next, false, ct).ConfigureAwait(false);
            await a.Share.Files.WriteAllBytesAsync("after.txt", new byte[3], ct).ConfigureAwait(false);
        }

        private static async Task SmbLockAsync(CancellationToken ct)
        {
            await using NfsNode n = await StartAsync(ct).ConfigureAwait(false);
            HttpClient http = n.Server.Client;
            await using SmbTestClient a = await SmbAsync(n.Server.Settings!.Smb.Port, n.Container, ct).ConfigureAwait(false);
            await using SmbTestClient b = await SmbAsync(n.Server.Settings.Smb.Port, n.Container, ct).ConfigureAwait(false);
            OpenCifsClientOpenHandle ha = await a.OpenAsync("db.dat", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Create, ct).ConfigureAwait(false);
            await a.Connection.WriteAsync(ha, new byte[64], 0, ct).ConfigureAwait(false);
            OpenCifsClientOpenHandle hb = await b.OpenAsync("db.dat", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
            await a.Connection.LockAsync(ha, new Smb2LockElement[] { Range(0, 10) }, ct).ConfigureAwait(false);
            await ExpectAsync(() => b.Connection.LockAsync(hb, new Smb2LockElement[] { Range(5, 1) }, ct), NtStatus.LockNotGranted, "b while a holds it").ConfigureAwait(false);
            JsonElement hold = await OneAsync(http, "?kind=Lock", "one lock", ct).ConfigureAwait(false);
            await ReleaseAsync(http, new { Id = Text(hold, "Id") }, 1, "release", ct).ConfigureAwait(false);
            await b.Connection.LockAsync(hb, new Smb2LockElement[] { Range(5, 1) }, ct).ConfigureAwait(false);
            await ExpectAsync(() => a.Connection.LockAsync(ha, new Smb2LockElement[] { Range(0, 10, true) }, ct), NtStatus.RangeNotLocked, "a's late unlock").ConfigureAwait(false);
            await ExpectAsync(() => a.Connection.WriteAsync(ha, new byte[1], 5, ct), NtStatus.FileLockConflict, "a writes where b holds the lock now").ConfigureAwait(false);
            await a.Connection.WriteAsync(ha, new byte[1], 0, ct).ConfigureAwait(false);
            await a.Connection.CloseAsync(ha, false, ct).ConfigureAwait(false);
            await b.Connection.CloseAsync(hb, false, ct).ConfigureAwait(false);
        }

        private static async Task SmbDetachedAsync(CancellationToken ct)
        {
            await using NfsNode n = await StartAsync(ct).ConfigureAwait(false);
            HttpClient http = n.Server.Client;
            // A new share grants nothing, a durable handle included, until every controller has learned of it (FP13).
            await Task.Delay(PostgresqlCachingGrantIndex.NewShareWait, ct).ConfigureAwait(false);
            using CuttableRelay relay = new CuttableRelay(n.Server.Settings!.Smb.Port);
            SmbTestClient lost = await SmbAsync(relay.Port, n.Container, ct, SmbDialect.Smb21).ConfigureAwait(false);
            OpenCifsClientOpenHandle open = await lost.Connection.OpenAsync(lost.Tree, "durable.txt", SmbTestClient.ReadWrite, OpenCIFS.Protocol.FileAttributes.Normal, SmbTestClient.ShareNone, Smb2CreateDisposition.Create, Smb2CreateOptions.NonDirectoryFile, ct, Smb2OplockLevel.Batch, true).ConfigureAwait(false);
            Check.True(open.IsDurable, "durable");
            await lost.Connection.WriteAsync(open, Encoding.ASCII.GetBytes("kept"), 0, ct).ConfigureAwait(false);
            relay.Cut();
            JsonElement hold = default;
            Check.True(await TestWait.UntilAsync(async () =>
            {
                List<JsonElement> holds = await ListAsync(http, "?kind=Open", ct).ConfigureAwait(false);
                if (holds.Count == 1) hold = holds[0];
                return holds.Count == 1 && hold.GetProperty("Detached").GetBoolean();
            }, ct, TimeSpan.FromSeconds(20)).ConfigureAwait(false), "listed as detached");
            await ReleaseAsync(http, new { Id = Text(hold, "Id") }, 1, "release", ct).ConfigureAwait(false);
            Check.Equal(0, (await ListAsync(http, String.Empty, ct).ConfigureAwait(false)).Count, "nothing is held");
            Check.Equal("kept", await http.GetStringAsync("/v1.0/containers/" + n.Container + "/object?key=durable.txt", ct).ConfigureAwait(false), "what the client wrote is kept");
            await using SmbTestClient again = await SmbAsync(n.Server.Settings.Smb.Port, n.Container, ct, SmbDialect.Smb21).ConfigureAwait(false);
            await ExpectAsync(() => again.Connection.ReconnectDurableOpenAsync(again.Tree, open, ct), NtStatus.ObjectNameNotFound, "the client cannot reclaim it").ConfigureAwait(false);
            await lost.DisposeAsync().ConfigureAwait(false);
        }

        private static async Task SmbAgeAsync(CancellationToken ct)
        {
            await using NfsNode n = await StartAsync(ct).ConfigureAwait(false);
            HttpClient http = n.Server.Client;
            await using SmbTestClient a = await SmbAsync(n.Server.Settings!.Smb.Port, n.Container, ct).ConfigureAwait(false);
            await using SmbTestClient b = await SmbAsync(n.Server.Settings.Smb.Port, n.Container, ct).ConfigureAwait(false);
            OpenCifsClientOpenHandle ha = await a.OpenAsync("aged.dat", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Create, ct).ConfigureAwait(false);
            await a.Connection.LockAsync(ha, new Smb2LockElement[] { Range(0, 1) }, ct).ConfigureAwait(false);
            JsonElement open = await OneAsync(http, "?kind=Open", "one open", ct).ConfigureAwait(false);
            JsonElement held = await OneAsync(http, "?kind=Lock", "one lock", ct).ConfigureAwait(false);
            await Task.Delay(1200, ct).ConfigureAwait(false);
            OpenCifsClientOpenHandle hb = await b.OpenAsync("aged.dat", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
            await b.Connection.LockAsync(hb, new Smb2LockElement[] { Range(10, 1) }, ct).ConfigureAwait(false);
            List<JsonElement> after = await ListAsync(http, String.Empty, ct).ConfigureAwait(false);
            Check.Equal(4, after.Count, "two opens and two locks");
            foreach (JsonElement was in new JsonElement[] { open, held })
            {
                JsonElement now = after.Single(h => Text(h, "Id") == Text(was, "Id"));
                Check.Equal(was.GetProperty("SinceUtc").GetDateTime(), now.GetProperty("SinceUtc").GetDateTime(), Text(was, "Kind") + " keeps its time when the file's state changes");
                Check.Equal(_User + "@" + _Loopback, Text(now, "ClientName"), Text(was, "Kind") + " keeps its client");
            }
            Check.Equal(Text(open, "Id"), Text(after[0], "Id"), "the oldest is first");
            Check.True(after[3].GetProperty("SinceUtc").GetDateTime() >= open.GetProperty("SinceUtc").GetDateTime().AddSeconds(1), "the new one is newer");
            await a.Connection.CloseAsync(ha, false, ct).ConfigureAwait(false);
            await b.Connection.CloseAsync(hb, false, ct).ConfigureAwait(false);
            Check.Equal(0, (await ListAsync(http, String.Empty, ct).ConfigureAwait(false)).Count, "nothing is listed after the last close");
        }

        private static async Task ClientAsync(CancellationToken ct)
        {
            await using NfsNode n = await StartAsync(ct).ConfigureAwait(false);
            HttpClient http = n.Server.Client;
            string second = "smb" + Guid.NewGuid().ToString("N").Substring(0, 12);
            await NfsNode.CreateContainerAsync(http, second, ct).ConfigureAwait(false);
            await ShareAsync(n.Server.Server, second, ct).ConfigureAwait(false);
            await using SmbTestClient a = await SmbAsync(n.Server.Settings!.Smb.Port, n.Container, ct).ConfigureAwait(false);
            await using SmbTestClient b = await SmbAsync(n.Server.Settings.Smb.Port, n.Container, ct).ConfigureAwait(false);
            OpenCifsClientTreeHandle other = await a.Connection.TreeConnectAsync(second, ct).ConfigureAwait(false);
            for (int i = 0; i < 3; i++)
            {
                OpenCifsClientOpenHandle open = await a.OpenAsync("a" + i, SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Create, ct).ConfigureAwait(false);
                await a.Connection.LockAsync(open, new Smb2LockElement[] { Range(0, 1) }, ct).ConfigureAwait(false);
            }
            await a.Connection.OpenAsync(other, "elsewhere", SmbTestClient.ReadWrite, OpenCIFS.Protocol.FileAttributes.Normal, SmbTestClient.ShareAll, Smb2CreateDisposition.Create, Smb2CreateOptions.NonDirectoryFile, ct, Smb2OplockLevel.None).ConfigureAwait(false);
            await b.OpenAsync("b", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Create, ct).ConfigureAwait(false);

            List<JsonElement> all = await ListAsync(http, String.Empty, ct).ConfigureAwait(false);
            Check.Equal(8, all.Count, "five opens and three locks");
            string client = Text(all.Single(h => Text(h, "Path") == "elsewhere"), "ClientId");
            Check.Equal(7, (await ListAsync(http, "?clientId=" + client, ct).ConfigureAwait(false)).Count, "of one client");
            await ReleaseAsync(http, new { ClientId = client, Containers = new string[] { n.Container } }, 6, "release in one container", ct).ConfigureAwait(false);
            await ReleaseAsync(http, new { ClientId = client }, 1, "release the rest", ct).ConfigureAwait(false);
            Check.Equal("b", Text(await OneAsync(http, String.Empty, "the other client's open is untouched", ct).ConfigureAwait(false), "Path"), "path");
            (int none, JsonElement _) = await PostAsync(http, _Holds + "/release", new { ClientId = client }, ct).ConfigureAwait(false);
            Check.Equal(404, none, "a client that holds nothing");

            await using SmbTestClient old = await SmbAsync(n.Server.Settings.Smb.Port, n.Container, ct, SmbDialect.Smb2002).ConfigureAwait(false);
            await old.OpenAsync("old", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Create, ct).ConfigureAwait(false);
            JsonElement anonymous = (await ListAsync(http, "?kind=Open", ct).ConfigureAwait(false)).Single(h => Text(h, "Path") == "old");
            if (Text(anonymous, "ClientId") == Guid.Empty.ToString("N"))
            {
                (int refused, JsonElement why) = await PostAsync(http, _Holds + "/release", new { ClientId = Text(anonymous, "ClientId") }, ct).ConfigureAwait(false);
                Check.Equal(400, refused, "the ID that clients without one share: " + why.GetRawText());
            }
            await ReleaseAsync(http, new { Id = Text(anonymous, "Id") }, 1, "one by one it goes", ct).ConfigureAwait(false);
        }

        private static async Task QueryAsync(CancellationToken ct)
        {
            await using NfsNode n = await StartAsync(ct).ConfigureAwait(false);
            HttpClient http = n.Server.Client;
            await using NfsTestMount m = await n.MountAsync(0, 0, ct).ConfigureAwait(false);
            byte[] handle = (await m.HandleAsync("docs/readme.txt", ct).ConfigureAwait(false)).Handle!;
            await using NfsLockClient locks = await NfsLockClient.ConnectAsync(_Loopback, n.LockPort, ct).ConfigureAwait(false);
            for (int i = 0; i < 5; i++) Check.Equal(OpenNfsNlmV4Status.Granted, await locks.LockAsync(handle, "pager", i, (ulong)i * 10, 5, true, false, ct).ConfigureAwait(false), "lock " + i);
            await using SmbTestClient a = await SmbAsync(n.Server.Settings!.Smb.Port, n.Container, ct).ConfigureAwait(false);
            await a.OpenAsync("one", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Create, ct).ConfigureAwait(false);

            List<string> seen = new List<string>();
            string? next = null;
            do
            {
                (int status, JsonElement page) = await PostAsync(http, _Holds + "/enumerate", new { MaxResults = 2, ContinuationToken = next }, ct).ConfigureAwait(false);
                Check.Equal(200, status, "page: " + page.GetRawText());
                Check.Equal(6, page.GetProperty("TotalRecords").GetInt32(), "total");
                seen.AddRange(page.GetProperty("Objects").EnumerateArray().Select(o => Text(o, "Id")));
                next = page.GetProperty("EndOfResults").GetBoolean() ? null : Text(page, "ContinuationToken");
            }
            while (next != null);
            Check.Equal(6, seen.Distinct().Count(), "pages list each entry once");
            Check.Equal(6, seen.Count, "and no more");
            Check.Equal(5, (await ListAsync(http, "?protocol=Nfs", ct).ConfigureAwait(false)).Count, "by protocol");
            Check.Equal(1, (await ListAsync(http, "?kind=open", ct).ConfigureAwait(false)).Count, "by kind, in any case");
            Check.Equal(0, (await ListAsync(http, "?nodeId=another", ct).ConfigureAwait(false)).Count, "by node");
            Check.Equal(0, (await ListAsync(http, "?container=no-such", ct).ConfigureAwait(false)).Count, "a container that does not exist");
            List<string> many = Enumerable.Range(0, 20).Select(i => "none-" + i).ToList();
            (int _, JsonElement empty) = await PostAsync(http, _Holds + "/enumerate", new { Containers = many }, ct).ConfigureAwait(false);
            Check.Equal(0, empty.GetProperty("Objects").GetArrayLength(), "many containers without any");
            many.Add(n.Container);
            (int _, JsonElement found) = await PostAsync(http, _Holds + "/enumerate", new { Containers = many }, ct).ConfigureAwait(false);
            Check.Equal(6, found.GetProperty("Objects").GetArrayLength(), "many containers with this one");

            using (HttpResponseMessage bad = await http.GetAsync(_Holds + "?kind=Grant", ct).ConfigureAwait(false)) Check.Equal(400, (int)bad.StatusCode, "an unknown kind");
            foreach (object request in new object[] { new { }, new { Id = "x", ClientId = "y" }, new { Id = "x", Reason = new string('r', 257) }, new { ClientId = Guid.Empty.ToString("N") }, new { ID2 = "x" } })
            {
                (int status, JsonElement answer) = await PostAsync(http, _Holds + "/release", request, ct).ConfigureAwait(false);
                Check.Equal(400, status, JsonSerializer.Serialize(request) + ": " + answer.GetRawText());
            }
            Check.Equal(6, (await ListAsync(http, String.Empty, ct).ConfigureAwait(false)).Count, "refused requests release nothing");
        }

        private static async Task SurfacesAsync(CancellationToken ct)
        {
            await using RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, false, true, true, Enable, ct).ConfigureAwait(false);
            HttpClient http = server.Client;
            string container = "hold" + Guid.NewGuid().ToString("N").Substring(0, 12);
            await NfsNode.CreateContainerAsync(http, container, ct).ConfigureAwait(false);
            await ShareAsync(server.Server, container, ct).ConfigureAwait(false);
            await using SmbTestClient a = await SmbAsync(server.Settings!.Smb.Port, container, ct).ConfigureAwait(false);
            using TelemetryCapture capture = new TelemetryCapture();
            for (int i = 0; i < 2; i++) await a.OpenAsync("f" + i, SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Create, ct).ConfigureAwait(false);

            using (ClientWebSocket ws = new ClientWebSocket())
            {
                await ws.ConnectAsync(new Uri("ws://127.0.0.1:" + server.WsPort + "/"), ct).ConfigureAwait(false);
                JsonElement listed = await AnalyticsTestApi.WsCallAsync(ws, "{\"RequestId\":\"1\",\"Operation\":\"FileHoldEnumerate\",\"Body\":{\"Kind\":\"Open\",\"MaxResults\":1}}", ct).ConfigureAwait(false);
                Check.Equal(2, listed.GetProperty("Result").GetProperty("TotalRecords").GetInt32(), "WebSocket list: " + listed.GetRawText());
                string id = Text(listed.GetProperty("Result").GetProperty("Objects")[0], "Id");
                JsonElement released = await AnalyticsTestApi.WsCallAsync(ws, "{\"RequestId\":\"2\",\"Operation\":\"FileHoldRelease\",\"Body\":{\"Id\":\"" + id + "\"}}", ct).ConfigureAwait(false);
                Check.Equal(1, released.GetProperty("Result").GetProperty("Released").GetInt32(), "WebSocket release: " + released.GetRawText());
                JsonElement again = await AnalyticsTestApi.WsCallAsync(ws, "{\"RequestId\":\"3\",\"Operation\":\"FileHoldRelease\",\"Body\":{\"Id\":\"" + id + "\"}}", ct).ConfigureAwait(false);
                Check.Equal(404, again.GetProperty("StatusCode").GetInt32(), "WebSocket, nothing left: " + again.GetRawText());
                JsonElement neither = await AnalyticsTestApi.WsCallAsync(ws, "{\"RequestId\":\"4\",\"Operation\":\"FileHoldRelease\",\"Body\":{}}", ct).ConfigureAwait(false);
                Check.Equal(400, neither.GetProperty("StatusCode").GetInt32(), "WebSocket, neither: " + neither.GetRawText());
            }

            JsonElement rows = AnalyticsTestApi.McpResult(await AnalyticsTestApi.McpTcpAsync(server, "pepperx_file_hold_list", "{\"kind\":\"open\",\"container\":\"" + container + "\"}", ct).ConfigureAwait(false));
            Check.Equal(1, rows.GetProperty("Objects").GetArrayLength(), "MCP list: " + rows.GetRawText());
            string bad = await AnalyticsTestApi.McpTcpAsync(server, "pepperx_file_hold_list", "{\"kind\":\"grant\"}", ct).ConfigureAwait(false);
            Check.True(bad.Contains("kind must be Open or Lock", StringComparison.Ordinal), "MCP, an unknown kind: " + bad);
            JsonElement gone = AnalyticsTestApi.McpResult(await AnalyticsTestApi.McpTcpAsync(server, "pepperx_file_hold_release", "{\"clientId\":\"" + Text(rows.GetProperty("Objects")[0], "ClientId") + "\",\"reason\":\"test\"}", ct).ConfigureAwait(false));
            Check.Equal(1, gone.GetProperty("Released").GetInt32(), "MCP release: " + gone.GetRawText());
            Check.Equal(2.0, capture.Sum("pepperx.files.releases", "pepperx.protocol", "smb", "pepperx.kind", "open", "pepperx.status", "released"), "releases are counted");
            string openapi = await http.GetStringAsync("/openapi.json", ct).ConfigureAwait(false);
            foreach (string path in new string[] { _Holds, _Holds + "/enumerate", _Holds + "/release", "/v1.0/fs/state/instances/{instanceId}/releases" }) Check.True(openapi.Contains("\"" + path + "\"", StringComparison.Ordinal), "OpenAPI has " + path);
        }

        private static async Task AcrossNodesAsync(CancellationToken ct)
        {
            await using TwoNodeCluster cluster = await TwoNodeCluster.StartAsync(Enable, ct).ConfigureAwait(false);
            NfsCluster c = await NfsCluster.CreateAsync(cluster, ct).ConfigureAwait(false);
            await ShareAsync(cluster.NodeA, c.Container, ct).ConfigureAwait(false);
            await cluster.NodeB.Smb!.RefreshAsync(ct).ConfigureAwait(false);
            using HttpClient http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + cluster.SettingsB.Rest.Port) };
            await using SmbTestClient a = await SmbAsync(cluster.SettingsA.Smb.Port, c.Container, ct).ConfigureAwait(false);
            await using SmbTestClient b = await SmbAsync(cluster.SettingsB.Smb.Port, c.Container, ct).ConfigureAwait(false);
            await a.Share.Files.WriteAllBytesAsync("four.txt", new byte[8], ct).ConfigureAwait(false);
            OpenCifsClientOpenHandle held = await a.OpenAsync("held.txt", SmbTestClient.ReadWrite, SmbTestClient.ShareNone, Smb2CreateDisposition.Create, ct).ConfigureAwait(false);
            await using NfsV41TestClient four = await NfsV41TestClient.ConnectAsync(cluster.SettingsA.Nfs.Port, "four", ct).ConfigureAwait(false);
            string path = c.ExportName + "/four.txt";
            (nfsstat4 opened, stateid4? open) = await four.OpenAsync(path, 0, ct).ConfigureAwait(false);
            Check.Equal(nfsstat4.NFS4_OK, opened, "open through A");
            (nfsstat4 locked, stateid4? held4) = await four.LockAsync(path, open!, 0, 4, ct).ConfigureAwait(false);
            Check.Equal(nfsstat4.NFS4_OK, locked, "lock through A");

            List<JsonElement> holds = await ListAsync(http, String.Empty, ct).ConfigureAwait(false);
            Check.Equal(3, holds.Count, "node B lists what node A's clients hold");
            Check.True(holds.All(h => Text(h, "NodeId") == "node-a"), "and names node A");
            await ReleaseAsync(http, new { Id = Text(holds.Single(h => Text(h, "Protocol") == "Smb"), "Id") }, 1, "SMB open", ct).ConfigureAwait(false);
            await ExpectAsync(() => a.Connection.WriteAsync(held, new byte[1], 0, ct), NtStatus.FileClosed, "node A closed it").ConfigureAwait(false);
            OpenCifsClientOpenHandle next = await b.OpenAsync("held.txt", SmbTestClient.ReadWrite, SmbTestClient.ShareNone, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
            await b.Connection.CloseAsync(next, false, ct).ConfigureAwait(false);

            string client = Text(holds.First(h => Text(h, "Protocol") == "Nfs"), "ClientId");
            await ReleaseAsync(http, new { ClientId = client }, 2, "NFSv4 client", ct).ConfigureAwait(false);
            Check.Equal(nfsstat4.NFS4ERR_ADMIN_REVOKED, await four.WriteAsync(path, held4!, ct).ConfigureAwait(false), "node A's memory let the lock go");
            Check.Equal(nfsstat4.NFS4ERR_ADMIN_REVOKED, await four.WriteAsync(path, open!, ct).ConfigureAwait(false), "and the open");
        }

        private static async Task GoneNodeAsync(CancellationToken ct)
        {
            await using TwoNodeCluster cluster = await TwoNodeCluster.StartAsync(Enable, ct).ConfigureAwait(false);
            NfsCluster c = await NfsCluster.CreateAsync(cluster, ct).ConfigureAwait(false);
            await ShareAsync(cluster.NodeA, c.Container, ct).ConfigureAwait(false);
            using HttpClient http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + cluster.SettingsB.Rest.Port) };
            await using SmbTestClient a = await SmbAsync(cluster.SettingsA.Smb.Port, c.Container, ct).ConfigureAwait(false);
            await a.OpenAsync("held.txt", SmbTestClient.ReadWrite, SmbTestClient.ShareNone, Smb2CreateDisposition.Create, ct).ConfigureAwait(false);
            byte[] handle;
            await using (NfsTestMount m = await NfsTestMount.MountAsync(_Loopback, cluster.SettingsA.Nfs.Port, cluster.SettingsA.Nfs.MountPort, "/" + c.ExportName, 0, 0, ct).ConfigureAwait(false))
            {
                handle = (await m.CreateFileAsync("three.bin", ct).ConfigureAwait(false)).Handle!;
            }
            await using (NfsLockClient locks = await NfsLockClient.ConnectAsync(_Loopback, cluster.SettingsA.Nfs.LockManagerPort, ct).ConfigureAwait(false))
            {
                Check.Equal(OpenNfsNlmV4Status.Granted, await locks.LockAsync(handle, "gone", 1, 0, 1, true, false, ct).ConfigureAwait(false), "lock through A");
            }

            // Node A stops reading orders while its lease still runs, as a node does that hangs.
            await cluster.NodeA.FileState!.DisposeAsync().ConfigureAwait(false);
            JsonElement open = await OneAsync(http, "?kind=Open", "one open", ct).ConfigureAwait(false);
            (int status, JsonElement waits) = await PostAsync(http, _Holds + "/release", new { Id = Text(open, "Id") }, ct).ConfigureAwait(false);
            Check.Equal(200, status, "release: " + waits.GetRawText());
            Check.Equal(1, waits.GetProperty("Pending").GetInt32(), "node A does not answer: " + waits.GetRawText());
            Check.Equal(1, (await ListAsync(http, "?kind=Open", ct).ConfigureAwait(false)).Count, "so the open is still listed");
            JsonElement held = await OneAsync(http, "?kind=Lock", "one lock", ct).ConfigureAwait(false);
            await ReleaseAsync(http, new { Id = Text(held, "Id") }, 1, "an NFSv3 lock is in the store alone", ct).ConfigureAwait(false);

            await NfsCluster.ExecAsync(cluster, "UPDATE fs_state_instances SET expires_utc = now() - interval '1 second' WHERE instance_id LIKE 'smb-node-a%';", ct).ConfigureAwait(false);
            await ReleaseAsync(http, new { Id = Text(open, "Id") }, 1, "after its lease the open has no server", ct).ConfigureAwait(false);
            Check.Equal(0, (await ListAsync(http, String.Empty, ct).ConfigureAwait(false)).Count, "nothing is left");
        }

        #endregion
    }
}
