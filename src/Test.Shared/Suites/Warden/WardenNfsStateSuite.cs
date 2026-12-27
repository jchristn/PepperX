namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Security.Cryptography.X509Certificates;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Client;
    using OpenCIFS.Protocol;
    using OpenNFS.Client;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Server;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Core.Telemetry;
    using PepperX.Warden.Server.DataPlane.Nfs;
    using Test.Shared.FileProtocols;
    using Touchstone.Core;

    /// <summary>
    /// NFS opens and locks through Warden as the nodes hold them (FP9.8): between two Wardens, SMB through Warden, and a node's own
    /// NFS and SMB clients; after a Warden or a node died; between tenants; and the release of NLM locks nobody will release.
    /// Every case needs RPC-with-TLS: tests/files/warden-nfs/run-suite-in-linux.sh runs them.
    /// </summary>
    public static class WardenNfsStateSuite
    {
        private const string _SuiteId = "WardenNfsState";
        private const string _NodeUser = "nodeuser";
        private const string _NodePassword = "a long password of a node";
        private const int _Lease = WardenNfsStateSetup.LeaseSeconds;
        private static readonly TimeSpan _Limit = TimeSpan.FromSeconds(40);

        /// <summary>
        /// Cases that do not apply to Memory mode, with the reason.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> MemorySkips = new Dictionary<string, string>
        {
            { "KilledNode", "A Memory node keeps its file state in its own memory, so no other node can go on with it (F6); NodesDown covers the loss of the node" }
        };

        /// <summary>
        /// Build the suite (nodes in Durable mode; retarget for one Memory node with <see cref="MemorySkips"/>).
        /// </summary>
        /// <returns>The suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            string? skip = WardenNfsFixture.TlsSkip ?? (PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable");
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden NFS state on the nodes (FP9.8)",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "TwoWardens", "NLM locks, NFSv4 locks, and share reservations hold between clients of two Wardens in front of two nodes; of racing locks one is granted", TwoWardensAsync, null, skip),
                    new TestCaseDescriptor(_SuiteId, "ContainerAccess", "Withdrawing a container over NFS or making it read-only reaches clients of both Wardens that have it mounted, over v3 and v4, administrators too, takes it off the export lists, releases NLM locks, and leaves SMB alone; offering it again needs no new mount (FP29.2)", ContainerAccessAsync, null, skip),
                    new TestCaseDescriptor(_SuiteId, "OtherServers", "They hold against SMB through both Wardens and against a node's own NFS and SMB clients, in both directions", OtherServersAsync, null, skip),
                    new TestCaseDescriptor(_SuiteId, "Delegations", "Warden's NFSv4 clients get no delegations, also when they can be called back; a write or an open to write through Warden recalls those of a node's own clients (FP13)", DelegationsAsync, null, skip),
                    new TestCaseDescriptor(_SuiteId, "RestartedWarden", "A killed Warden that starts again lets its clients reclaim NLM locks, NFSv4 opens, and NFSv4 locks in the grace period; nobody else gets them meanwhile, and what is not reclaimed ends with it", RestartedWardenAsync, null, skip),
                    new TestCaseDescriptor(_SuiteId, "DeadWarden", "What clients of a killed Warden held is released after its lease and the grace period, and not before the lease ends", DeadWardenAsync, null, skip),
                    new TestCaseDescriptor(_SuiteId, "KilledNode", "A killed node loses no lock or open of a Warden client, which goes on over the other node", KilledNodeAsync, null, skip),
                    new TestCaseDescriptor(_SuiteId, "NodesDown", "While no node answers, opens and locks are delayed or refused; unlocking and closing succeed", NodesDownAsync, null, skip),
                    new TestCaseDescriptor(_SuiteId, "LeaseLost", "A Warden whose lease ended starts its NFS server again and serves", LeaseLostAsync, null, skip),
                    new TestCaseDescriptor(_SuiteId, "Isolation", "A client of another tenant or principal that uses the same client name, lock owner, and NFSv4 client ID neither shares nor releases a lock", IsolationAsync, null, skip),
                    new TestCaseDescriptor(_SuiteId, "NlmRelease", "NLM locks are released when the client restarts, when its principal loses the right to lock, and when it is silent and does not answer; a client that answers keeps them", NlmReleaseAsync, null, skip),
                    new TestCaseDescriptor(_SuiteId, "RecordedOnce", "Opens, locks, refusals, unlocks, and closes through Warden are recorded once by Warden and once by the node, and the node's gauges count what Warden's clients hold", RecordedOnceAsync, null, skip),
                    new TestCaseDescriptor(_SuiteId, "HoldRelease", "The administrator of a tenant releases the NLM lock and the NFSv4 state of a client of the other Warden, whose memory lets them go; another tenant with the same client name keeps its own", HoldReleaseAsync, null, skip)
                });
        }

        private static async Task ContainerAccessAsync(CancellationToken ct)
        {
            await using (WardenNfsStateSetup s = await WardenNfsStateSetup.StartAsync(2, true, ct).ConfigureAwait(false))
            {
                WardenHarness h = s.Fixture.Harness;
                Dictionary<string, string> admin = WardenHarness.Bearer(await h.AdminTokenAsync(ct).ConfigureAwait(false), null);
                string id = (await h.Server.Database!.Containers.ReadByNameAsync(s.Tenant.Id, "open", ct).ConfigureAwait(false))!.Id;
                async Task ChangeAsync(string json)
                {
                    WardenRestReply reply = await h.HttpAsync(HttpMethod.Put, h.ManagementUrl + "/v1.0/tenants/" + s.Tenant.Id + "/containers/" + id + "/file-access", admin, new StringContent(json, Encoding.UTF8, "application/json"), ct).ConfigureAwait(false);
                    Check.Equal(200, reply.Status, json + ": " + reply);
                }

                await using NfsTestMount ma = await s.MountAsync(0, s.AdminCertificate, ct).ConfigureAwait(false);
                await using NfsTestMount mb = await s.MountAsync(1, s.AdminCertificate, ct).ConfigureAwait(false);
                NfsV40TestClient four = await NfsV40TestClient.StartAsync(mb.Client, "four-b", "open", ct).ConfigureAwait(false);
                await using NfsLockClient la = await s.LocksAsync(0, s.AdminCertificate, ct).ConfigureAwait(false);
                await using NfsLockClient lb = await s.LocksAsync(1, s.EditorCertificate, ct).ConfigureAwait(false);
                byte[] text = Encoding.UTF8.GetBytes("0123456789");
                NfsTestMount[] mounts = new NfsTestMount[] { ma, mb };

                await GrantedAsync(lb, s.Handle, "host-b", 0, 5, "a lock while it can be written", ct).ConfigureAwait(false);
                await ChangeAsync("{\"readOnly\":true}").ConfigureAwait(false);
                foreach (NfsTestMount m in mounts)
                {
                    await WardenNfsFixture.EventuallyAsync(async () => (await m.WriteAsync("k", 0, text, OpenNfsWriteStability.FileSync, ct).ConfigureAwait(false)).Status == OpenNfsV3Status.AccessDenied, "an administrator writes no more", ct).ConfigureAwait(false);
                    Check.Equal(OpenNfsV3Status.AccessDenied, (await m.CreateFileAsync("new.txt", ct).ConfigureAwait(false)).Status, "nor creates");
                    Check.Equal(OpenNfsV3Status.AccessDenied, (await m.RemoveAsync("k", ct).ConfigureAwait(false)).Status, "nor removes");
                    Check.Equal(OpenNfsV3Status.AccessDenied, (await m.RenameAsync("k", "k2", ct).ConfigureAwait(false)).Status, "nor renames");
                    Check.Equal("0123456789", Encoding.UTF8.GetString((await m.ReadAllAsync("k", ct).ConfigureAwait(false)).Data!), "but reads");
                }

                Check.Equal(OpenNfsV40Status.AccessDenied, (await four.OpenAsync("made4.txt", OpenNfsV40ShareAccess.Both, OpenNfsV40ShareDeny.None, ct, true).ConfigureAwait(false)).Status, "nor creates over NFSv4");
                await s.Warden(1).Nfs!.Locks.CheckAsync(ct).ConfigureAwait(false);
                await ChangeAsync("{\"readOnly\":false}").ConfigureAwait(false);
                foreach (NfsTestMount m in mounts)
                    await WardenNfsFixture.EventuallyAsync(async () => (await m.WriteAsync("k", 0, text, OpenNfsWriteStability.FileSync, ct).ConfigureAwait(false)).Status == OpenNfsV3Status.Ok, "written again", ct).ConfigureAwait(false);
                await GrantedAsync(la, s.Handle, "host-a", 0, 5, "another client locks what was released", ct).ConfigureAwait(false);

                await ChangeAsync("{\"nfs\":false}").ConfigureAwait(false);
                foreach (NfsTestMount m in mounts)
                    await WardenNfsFixture.EventuallyAsync(async () => (await m.ReadAllAsync("k", ct).ConfigureAwait(false)).Status == OpenNfsV3Status.AccessDenied, "a withdrawn container is not read", ct).ConfigureAwait(false);
                Check.Equal(OpenNfsV40Status.AccessDenied, (await four.OpenAsync("k", OpenNfsV40ShareAccess.Read, OpenNfsV40ShareDeny.None, ct).ConfigureAwait(false)).Status, "nor opened over NFSv4");
                for (int i = 0; i < 2; i++)
                {
                    int port = s.Warden(i).Nfs!.Port;
                    int mountPort = s.Warden(i).Nfs!.MountPort;
                    await WardenNfsFixture.EventuallyAsync(async () => !(await NfsTestMount.ListExportsAsync(WardenNfsFixture.Host, port, mountPort, WardenNfsFixture.Tls(s.AdminCertificate), ct).ConfigureAwait(false)).Contains("/open"), "it is on no export list", ct).ConfigureAwait(false);
                    Check.True(await NfsTestMount.TryMountAsync(WardenNfsFixture.Host, port, mountPort, "/open", WardenNfsFixture.Tls(s.AdminCertificate), ct).ConfigureAwait(false) != OpenNfsMountV3Status.Ok, "and cannot be mounted");
                }

                await using (SmbTestClient smb = await s.SmbAsync(1, ct).ConfigureAwait(false)) Check.Equal("0123456789", Encoding.UTF8.GetString(await smb.Share.Files.ReadAllBytesAsync("k", ct).ConfigureAwait(false)), "SMB reads it");

                await ChangeAsync("{\"nfs\":true}").ConfigureAwait(false);
                foreach (NfsTestMount m in mounts)
                    await WardenNfsFixture.EventuallyAsync(async () => (await m.ReadAllAsync("k", ct).ConfigureAwait(false)).Status == OpenNfsV3Status.Ok, "offered again, the mounted clients go on", ct).ConfigureAwait(false);
            }
        }

        private static async Task TwoWardensAsync(CancellationToken ct)
        {
            await using (WardenNfsStateSetup s = await WardenNfsStateSetup.StartAsync(2, true, ct).ConfigureAwait(false))
            {
                await using NfsLockClient a = await s.LocksAsync(0, s.AdminCertificate, ct).ConfigureAwait(false);
                await using NfsLockClient b = await s.LocksAsync(1, s.EditorCertificate, ct).ConfigureAwait(false);
                await GrantedAsync(a, s.Handle, "host-a", 0, 5, "NLM through Warden A", ct).ConfigureAwait(false);
                await DeniedAsync(b, s.Handle, "host-b", 4, 2, "an overlapping NLM lock through Warden B", ct).ConfigureAwait(false);
                await GrantedAsync(b, s.Handle, "host-b", 5, 5, "one beside it", ct).ConfigureAwait(false);
                await DeniedAsync(a, s.Handle, "host-a", 9, 1, "and the other way", ct).ConfigureAwait(false);
                await UnlockedAsync(a, s.Handle, "host-a", 1, 2, ct).ConfigureAwait(false);
                await GrantedAsync(b, s.Handle, "host-b", 1, 2, "a hole Warden A's client made", ct).ConfigureAwait(false);
                await DeniedAsync(b, s.Handle, "host-b", 3, 1, "what is left behind the hole", ct).ConfigureAwait(false);
                await UnlockedAsync(a, s.Handle, "host-a", 0, 0, ct).ConfigureAwait(false);
                await UnlockedAsync(b, s.Handle, "host-b", 0, 0, ct).ConfigureAwait(false);

                await using NfsTestMount ma = await s.MountAsync(0, s.AdminCertificate, ct).ConfigureAwait(false);
                await using NfsTestMount mb = await s.MountAsync(1, s.EditorCertificate, ct).ConfigureAwait(false);
                NfsV40TestClient ca = await NfsV40TestClient.StartAsync(ma.Client, "four-a", "open", ct).ConfigureAwait(false);
                NfsV40TestClient cb = await NfsV40TestClient.StartAsync(mb.Client, "four-b", "open", ct).ConfigureAwait(false);
                OpenNfsV40StateId oa = await OpenedAsync(ca, OpenNfsV40ShareDeny.None, "NFSv4 through Warden A", ct).ConfigureAwait(false);
                OpenNfsV40StateId ob = await OpenedAsync(cb, OpenNfsV40ShareDeny.None, "NFSv4 through Warden B", ct).ConfigureAwait(false);
                OpenNfsV40LockResult la = await ca.LockAsync(s.Handle, oa, 0, 5, ct).ConfigureAwait(false);
                Check.Equal(OpenNfsV40Status.Ok, la.Status, "LOCK through Warden A");
                Check.Equal(OpenNfsV40Status.Denied, (await cb.LockAsync(s.Handle, ob, 0, 1, ct).ConfigureAwait(false)).Status, "LOCK through Warden B");
                await DeniedAsync(b, s.Handle, "host-b", 0, 1, "NLM through Warden B against NFSv4 through Warden A", ct).ConfigureAwait(false);
                Check.Equal(OpenNfsV40Status.Ok, (await ca.UnlockAsync(s.Handle, la.StateId!, 0, 5, ct).ConfigureAwait(false)).Status, "LOCKU");
                await GrantedAsync(b, s.Handle, "host-b", 0, 1, "NLM after LOCKU", ct).ConfigureAwait(false);
                await UnlockedAsync(b, s.Handle, "host-b", 0, 1, ct).ConfigureAwait(false);
                Check.Equal(OpenNfsV40Status.Ok, await cb.CloseAsync(s.Handle, ob, ct).ConfigureAwait(false), "CLOSE");
                Check.Equal(OpenNfsV40Status.ShareDenied, (await cb.OpenAsync("k", OpenNfsV40ShareAccess.Read, OpenNfsV40ShareDeny.Write, ct).ConfigureAwait(false)).Status, "an open that denies writes, with a writer at Warden A");
                Check.Equal(OpenNfsV40Status.Ok, await ca.CloseAsync(s.Handle, oa, ct).ConfigureAwait(false), "CLOSE");
                ob = await OpenedAsync(cb, OpenNfsV40ShareDeny.Both, "after the writer closed", ct).ConfigureAwait(false);
                Check.Equal(OpenNfsV40Status.ShareDenied, (await ca.OpenAsync("k", OpenNfsV40ShareAccess.Read, OpenNfsV40ShareDeny.None, ct).ConfigureAwait(false)).Status, "a reader at Warden A against an open that denies all");
                Check.Equal(OpenNfsV40Status.Ok, await cb.CloseAsync(s.Handle, ob, ct).ConfigureAwait(false), "CLOSE");

                (OpenNfsV40Status Status, OpenNfsV40StateId? State) made = await ca.OpenAsync("new.txt", OpenNfsV40ShareAccess.Both, OpenNfsV40ShareDeny.Both, ct, true).ConfigureAwait(false);
                Check.Equal(OpenNfsV40Status.Ok, made.Status, "an open that creates its file");
                byte[] created = (await ma.HandleAsync("new.txt", ct).ConfigureAwait(false)).Handle!;
                Check.Equal(OpenNfsV40Status.ShareDenied, (await cb.OpenAsync("new.txt", OpenNfsV40ShareAccess.Both, OpenNfsV40ShareDeny.None, ct, true).ConfigureAwait(false)).Status, "Warden B against it");
                Check.Equal(OpenNfsV40Status.Ok, await ca.CloseAsync(created, made.State!, ct).ConfigureAwait(false), "CLOSE");

                for (int round = 0; round < 25; round++)
                {
                    OpenNfsNlmV4Status[] got = await Task.WhenAll(a.LockAsync(s.Handle, "host-a", 1, 0, 1, true, false, ct), b.LockAsync(s.Handle, "host-b", 1, 0, 1, true, false, ct)).ConfigureAwait(false);
                    Check.Equal(1, Array.FindAll(got, g => g == OpenNfsNlmV4Status.Granted).Length, "exactly one of two racing locks is granted: " + got[0] + ", " + got[1]);
                    await UnlockedAsync(a, s.Handle, "host-a", 0, 1, ct).ConfigureAwait(false);
                    await UnlockedAsync(b, s.Handle, "host-b", 0, 1, ct).ConfigureAwait(false);
                }

                Check.True(await TestWait.UntilAsync(() => s.Warden(0).Nfs!.StateCount + s.Warden(1).Nfs!.StateCount == 0, ct, _Limit).ConfigureAwait(false), "nothing is left");
            }
        }

        private static async Task HoldReleaseAsync(CancellationToken ct)
        {
            await using (WardenNfsStateSetup s = await WardenNfsStateSetup.StartAsync(2, true, ct).ConfigureAwait(false))
            {
                WardenHarness h = s.Fixture.Harness;
                WardenHoldApi api = new WardenHoldApi(h, s.Tenant.Id);
                Dictionary<string, string> admin = WardenHarness.Headers(s.Admin);
                await using NfsLockClient a = await s.LocksAsync(0, s.AdminCertificate, ct).ConfigureAwait(false);
                await using (NfsLockClient gone = await s.LocksAsync(1, s.EditorCertificate, ct).ConfigureAwait(false))
                {
                    await GrantedAsync(gone, s.Handle, "vanished", 0, 5, "NLM through Warden B", ct).ConfigureAwait(false);
                }

                await DeniedAsync(a, s.Handle, "waiting", 0, 5, "held for a client that is gone", ct).ConfigureAwait(false);
                List<System.Text.Json.JsonElement> holds = await api.ListAsync(admin, String.Empty, ct).ConfigureAwait(false);
                Check.Equal(1, holds.Count, "one lock");
                Check.Equal("vanished", WardenHoldApi.Text(holds[0], "clientName"), "client name: " + holds[0].GetRawText());
                Check.Equal("nfs3", WardenHoldApi.Text(holds[0], "clientProtocol"), "protocol");
                Check.Equal("open", WardenHoldApi.Text(holds[0], "container"), "the tenant's name of the container");

                Tenant other = await h.TenantAsync("nfs-b", ct).ConfigureAwait(false);
                CredentialSecret stranger = await h.CredentialAsync(other.Id, "admin@nfs-b.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                await s.OfferAsync(other, stranger, ct).ConfigureAwait(false);
                WardenHoldApi others = new WardenHoldApi(h, other.Id);
                Check.Equal(0, (await others.ListAsync(WardenHarness.Headers(stranger), String.Empty, ct).ConfigureAwait(false)).Count, "another tenant sees nothing of it");
                await others.CallAsync(WardenHarness.Headers(stranger), "/release", new { Id = WardenHoldApi.Text(holds[0], "id") }, 404, "and cannot release it", ct).ConfigureAwait(false);

                await api.ReleaseAsync(admin, new { Id = WardenHoldApi.Text(holds[0], "id"), Reason = "nlm" }, 1, "the NLM lock", ct).ConfigureAwait(false);
                await api.AuditedAsync(s.Tenant.Id, "nlm", 1, ct).ConfigureAwait(false);
                await GrantedAsync(a, s.Handle, "waiting", 0, 5, "another client gets it", ct).ConfigureAwait(false);
                await using (NfsLockClient back = await s.LocksAsync(1, s.EditorCertificate, ct).ConfigureAwait(false))
                {
                    await UnlockedAsync(back, s.Handle, "vanished", 0, 5, ct).ConfigureAwait(false);
                    await DeniedAsync(back, s.Handle, "vanished", 0, 5, "the client that comes back", ct).ConfigureAwait(false);
                }

                await UnlockedAsync(a, s.Handle, "waiting", 0, 0, ct).ConfigureAwait(false);

                await using NfsTestMount ma = await s.MountAsync(0, s.AdminCertificate, ct).ConfigureAwait(false);
                await using NfsTestMount mb = await s.MountAsync(1, s.EditorCertificate, ct).ConfigureAwait(false);
                NfsV40TestClient ca = await NfsV40TestClient.StartAsync(ma.Client, "four-a", "open", ct).ConfigureAwait(false);
                NfsV40TestClient cb = await NfsV40TestClient.StartAsync(mb.Client, "four-b", "open", ct).ConfigureAwait(false);
                OpenNfsV40StateId oa = await OpenedAsync(ca, OpenNfsV40ShareDeny.None, "NFSv4 through Warden A", ct).ConfigureAwait(false);
                OpenNfsV40StateId ob = await OpenedAsync(cb, OpenNfsV40ShareDeny.None, "NFSv4 through Warden B", ct).ConfigureAwait(false);
                OpenNfsV40LockResult lb = await cb.LockAsync(s.Handle, ob, 0, 5, ct).ConfigureAwait(false);
                Check.Equal(OpenNfsV40Status.Ok, lb.Status, "LOCK through Warden B");
                Check.Equal(OpenNfsV40Status.Denied, (await ca.LockAsync(s.Handle, oa, 0, 5, ct).ConfigureAwait(false)).Status, "LOCK through Warden A");
                holds = await api.ListAsync(admin, "?kind=Lock", ct).ConfigureAwait(false);
                Check.Equal(1, holds.Count, "one NFSv4 lock");
                Check.Equal("four-b", WardenHoldApi.Text(holds[0], "clientName"), "client name: " + holds[0].GetRawText());
                await api.ReleaseAsync(admin, new { ClientId = WardenHoldApi.Text(holds[0], "clientId") }, 2, "the open and the lock of the client", ct).ConfigureAwait(false);
                Check.Equal(NfsV40TestClient.AdminRevoked, (await cb.UnlockAsync(s.Handle, lb.StateId!, 0, 5, ct).ConfigureAwait(false)).Status, "Warden B's memory let the lock go");
                Check.Equal(NfsV40TestClient.AdminRevoked, await cb.CloseAsync(s.Handle, ob, ct).ConfigureAwait(false), "and the open");
                OpenNfsV40LockResult la = await ca.LockAsync(s.Handle, oa, 0, 5, ct).ConfigureAwait(false);
                Check.Equal(OpenNfsV40Status.Ok, la.Status, "Warden A's client gets the lock");
                holds = await api.ListAsync(admin, String.Empty, ct).ConfigureAwait(false);
                Check.True(holds.Count == 2 && holds.TrueForAll(x => WardenHoldApi.Text(x, "clientName") == "four-a"), "only its state is left");
                System.Text.Json.JsonElement opened = holds.Find(x => String.Equals(WardenHoldApi.Text(x, "kind"), "open", StringComparison.OrdinalIgnoreCase));
                await api.ReleaseAsync(admin, new { Id = WardenHoldApi.Text(opened, "id") }, 1, "its open", ct).ConfigureAwait(false);
                Check.Equal(0, (await api.ListAsync(admin, String.Empty, ct).ConfigureAwait(false)).Count, "whose lock went with it");
                await GrantedAsync(a, s.Handle, "waiting", 0, 5, "the range is free", ct).ConfigureAwait(false);
            }
        }

        private static async Task OtherServersAsync(CancellationToken ct)
        {
            await using (WardenNfsStateSetup s = await WardenNfsStateSetup.StartAsync(2, true, ct).ConfigureAwait(false))
            {
                RestTestServer server = s.Fixture.Harness.Nodes[^1];
                PepperXServer node = server.Server;
                await node.SmbAccounts!.CreateAsync(new SmbAccountRequest { Name = _NodeUser, Uid = 1000, Gid = 1000, Password = _NodePassword }, ct).ConfigureAwait(false);
                await node.SmbShares!.CreateAsync(new SmbShareRequest { Name = "nodeshare", ContainerName = s.BackendName, ClientNetworks = new List<string> { "0.0.0.0/0" }, Accounts = new List<string> { _NodeUser } }, ct).ConfigureAwait(false);
                await node.Smb!.RefreshAsync(ct).ConfigureAwait(false);
                await node.NfsExports!.CreateAsync(new NfsExportRequest { Name = "nodeexport", ContainerName = s.BackendName, ClientNetworks = new List<string> { "0.0.0.0/0" }, Squash = NfsSquashEnum.None }, ct).ConfigureAwait(false);

                await using NfsLockClient w = await s.LocksAsync(0, s.AdminCertificate, ct).ConfigureAwait(false);
                await using NfsTestMount mount = await s.MountAsync(0, s.AdminCertificate, ct).ConfigureAwait(false);
                NfsV40TestClient four = await NfsV40TestClient.StartAsync(mount.Client, "four", "open", ct).ConfigureAwait(false);

                // The node's NFS clients.
                await using NfsTestMount nodeMount = await NfsTestMount.MountAsync(WardenNfsFixture.Host, server.Settings!.Nfs.Port, server.Settings.Nfs.MountPort, "/nodeexport", 0, 0, ct).ConfigureAwait(false);
                await using NfsLockClient n = await NfsLockClient.ConnectAsync(WardenNfsFixture.Host, server.Settings.Nfs.LockManagerPort, ct).ConfigureAwait(false);
                byte[] nodeHandle = (await nodeMount.HandleAsync("k", ct).ConfigureAwait(false)).Handle!;
                await GrantedAsync(w, s.Handle, "host", 0, 5, "NLM through Warden", ct).ConfigureAwait(false);
                await DeniedAsync(n, nodeHandle, "host", 4, 1, "the node's NLM client, of the same name", ct).ConfigureAwait(false);
                await UnlockedAsync(n, nodeHandle, "host", 0, 5, ct).ConfigureAwait(false);
                await DeniedAsync(n, nodeHandle, "host", 4, 1, "which did not release it either", ct).ConfigureAwait(false);
                await GrantedAsync(n, nodeHandle, "host", 5, 5, "beside it", ct).ConfigureAwait(false);
                await DeniedAsync(w, s.Handle, "host", 9, 1, "Warden's client against the node's lock", ct).ConfigureAwait(false);
                await UnlockedAsync(n, nodeHandle, "host", 5, 5, ct).ConfigureAwait(false);
                await UnlockedAsync(w, s.Handle, "host", 0, 5, ct).ConfigureAwait(false);

                // SMB clients of this Warden, of the other one, and of the node.
                await using SmbTestClient same = await s.SmbAsync(0, ct).ConfigureAwait(false);
                await using SmbTestClient other = await s.SmbAsync(1, ct).ConfigureAwait(false);
                await using SmbTestClient own = await SmbTestClient.ConnectAsync(server.Settings.Smb.Port, "nodeshare", _NodeUser, _NodePassword, ct).ConfigureAwait(false);
                foreach (KeyValuePair<string, SmbTestClient> pair in new Dictionary<string, SmbTestClient> { ["Warden A"] = same, ["Warden B"] = other, ["the node"] = own })
                {
                    string who = " (SMB at " + pair.Key + ")";
                    SmbTestClient smb = pair.Value;
                    OpenCifsClientOpenHandle open = await SmbOpenAsync(smb, SmbTestClient.ShareAll, ct).ConfigureAwait(false);
                    await GrantedAsync(w, s.Handle, "host", 0, 5, "NLM" + who, ct).ConfigureAwait(false);
                    await WardenSmbFixture.RefusedAsync(() => smb.Connection.LockAsync(open, SmbLock(4, 1), ct), NtStatus.LockNotGranted, "an SMB lock over an NFS lock" + who).ConfigureAwait(false);
                    await WardenSmbFixture.RefusedAsync(() => smb.Connection.WriteAsync(open, new byte[] { 1 }, 0, ct), NtStatus.FileLockConflict, "an SMB write over an NFS lock" + who).ConfigureAwait(false);
                    await smb.Connection.LockAsync(open, SmbLock(5, 5), ct).ConfigureAwait(false);
                    await DeniedAsync(w, s.Handle, "host", 9, 1, "an NFS lock over an SMB lock" + who, ct).ConfigureAwait(false);
                    await UnlockedAsync(w, s.Handle, "host", 0, 5, ct).ConfigureAwait(false);
                    await smb.Connection.CloseAsync(open, false, ct).ConfigureAwait(false);

                    open = await SmbOpenAsync(smb, SmbTestClient.ShareNone, ct).ConfigureAwait(false);
                    Check.Equal(OpenNfsV40Status.ShareDenied, (await four.OpenAsync("k", OpenNfsV40ShareAccess.Read, OpenNfsV40ShareDeny.None, ct).ConfigureAwait(false)).Status, "an NFSv4 open against an exclusive SMB open" + who);
                    await smb.Connection.CloseAsync(open, false, ct).ConfigureAwait(false);
                    OpenNfsV40StateId state = await OpenedAsync(four, OpenNfsV40ShareDeny.Write, "an NFSv4 open that denies writes" + who, ct).ConfigureAwait(false);
                    await WardenSmbFixture.RefusedAsync(() => SmbOpenAsync(smb, SmbTestClient.ShareAll, ct), NtStatus.SharingViolation, "an SMB writer against it" + who).ConfigureAwait(false);
                    Check.Equal(OpenNfsV40Status.Ok, await four.CloseAsync(s.Handle, state, ct).ConfigureAwait(false), "CLOSE" + who);
                }
            }
        }

        private static async Task DelegationsAsync(CancellationToken ct)
        {
            await using (WardenNfsStateSetup s = await WardenNfsStateSetup.StartAsync(1, false, ct).ConfigureAwait(false))
            {
                RestTestServer server = s.Fixture.Harness.Nodes[^1];
                PepperXServer node = server.Server;
                await node.NfsExports!.CreateAsync(new NfsExportRequest { Name = "nodeexport", ContainerName = s.BackendName, ClientNetworks = new List<string> { "0.0.0.0/0" }, Squash = NfsSquashEnum.None }, ct).ConfigureAwait(false);
                await using NfsV40CallbackListener listener = new NfsV40CallbackListener();
                await using NfsTestMount mount = await s.MountAsync(0, s.AdminCertificate, ct).ConfigureAwait(false);
                await using NfsTestMount nodeMount = await NfsTestMount.MountAsync(WardenNfsFixture.Host, server.Settings!.Nfs.Port, server.Settings.Nfs.MountPort, "/nodeexport", 0, 0, ct).ConfigureAwait(false);

                // The same client, with the same address to call back, gets a delegation from the node.
                NfsV40TestClient own = await NfsV40TestClient.StartAsync(nodeMount.Client, "own", "nodeexport", ct, listener.UniversalAddress).ConfigureAwait(false);
                await WardenNfsFixture.EventuallyAsync(async () =>
                {
                    await own.OpenAsync("k", OpenNfsV40ShareAccess.Read, OpenNfsV40ShareDeny.None, ct).ConfigureAwait(false);
                    return own.Delegation != null;
                }, "a client of the node gets a delegation", ct).ConfigureAwait(false);
                NfsV40TestClient through = await NfsV40TestClient.StartAsync(mount.Client, "through", "open", ct, listener.UniversalAddress).ConfigureAwait(false);
                for (int i = 0; i < 5; i++)
                {
                    Check.Equal(OpenNfsV40Status.Ok, (await through.OpenAsync("k", OpenNfsV40ShareAccess.Read, OpenNfsV40ShareDeny.None, ct).ConfigureAwait(false)).Status, "an open through Warden");
                    Check.True(through.Delegation == null, "a client of Warden gets none");
                    await Task.Delay(200, ct).ConfigureAwait(false);
                }

                int recalls = 0;
                await using NfsTestMount returning = await NfsTestMount.MountAsync(WardenNfsFixture.Host, server.Settings.Nfs.Port, server.Settings.Nfs.MountPort, "/nodeexport", 0, 0, ct).ConfigureAwait(false);
                listener.OnRecall = async (file, stateId) =>
                {
                    Interlocked.Increment(ref recalls);
                    await returning.Client.Files.ReturnDelegationV40Async(file, own.Delegation!.StateId, ct).ConfigureAwait(false);
                };
                Check.Equal(OpenNfsV3Status.Ok, (await mount.WriteAsync("k", 0, Encoding.UTF8.GetBytes("through"), OpenNfsWriteStability.FileSync, ct).ConfigureAwait(false)).Status, "a write through Warden");
                Check.Equal(1, Volatile.Read(ref recalls), "it recalled the delegation of the node's client before it was answered");

                await WardenNfsFixture.EventuallyAsync(async () =>
                {
                    await own.OpenAsync("k", OpenNfsV40ShareAccess.Read, OpenNfsV40ShareDeny.None, ct).ConfigureAwait(false);
                    return own.Delegation != null;
                }, "it gets another", ct).ConfigureAwait(false);
                await WardenNfsFixture.EventuallyAsync(async () =>
                {
                    OpenNfsV40Status opened = (await through.OpenAsync("k", OpenNfsV40ShareAccess.Write, OpenNfsV40ShareDeny.None, ct).ConfigureAwait(false)).Status;
                    if (opened != OpenNfsV40Status.Delay) Check.Equal(OpenNfsV40Status.Ok, opened, "an open to write through Warden");
                    return opened == OpenNfsV40Status.Ok;
                }, "an open to write through Warden, once the delegation is back", ct).ConfigureAwait(false);
                Check.Equal(2, Volatile.Read(ref recalls), "it recalled that one");
            }
        }

        private static async Task RestartedWardenAsync(CancellationToken ct)
        {
            await using (WardenNfsStateSetup s = await WardenNfsStateSetup.StartAsync(2, true, ct).ConfigureAwait(false))
            {
                await using NfsLockClient b = await s.LocksAsync(1, s.EditorCertificate, ct).ConfigureAwait(false);
                await using (NfsLockClient a = await s.LocksAsync(0, s.AdminCertificate, ct).ConfigureAwait(false))
                await using (NfsTestMount mount = await s.MountAsync(0, s.AdminCertificate, ct).ConfigureAwait(false))
                {
                    await GrantedAsync(a, s.Handle, "host-a", 0, 1, "to be reclaimed", ct).ConfigureAwait(false);
                    await GrantedAsync(a, s.Handle, "host-lost", 1, 1, "not to be reclaimed", ct).ConfigureAwait(false);
                    NfsV40TestClient four = await NfsV40TestClient.StartAsync(mount.Client, "four-a", "open", ct).ConfigureAwait(false);
                    OpenNfsV40StateId open = await OpenedAsync(four, OpenNfsV40ShareDeny.None, "NFSv4", ct).ConfigureAwait(false);
                    Check.Equal(OpenNfsV40Status.Ok, (await four.LockAsync(s.Handle, open, 2, 1, ct, "the-owner").ConfigureAwait(false)).Status, "LOCK");
                    string instance = s.Warden(0).Nfs!.InstanceId!;
                    await s.Warden(0).Nfs!.AbortAsync().ConfigureAwait(false);
                    await DeniedAsync(b, s.Handle, "host-b", 0, 1, "held while Warden A is down", ct).ConfigureAwait(false);
                    int again = await s.RestartFirstAsync(ct).ConfigureAwait(false);
                    Check.Equal(instance, s.Warden(again).Nfs!.InstanceId, "the restarted server has its old name");
                }

                int first = s.Fixture.Harness.Servers.Count - 1;
                await using NfsLockClient back = await s.LocksAsync(first, s.AdminCertificate, ct).ConfigureAwait(false);
                await using NfsTestMount again4 = await s.MountAsync(first, s.AdminCertificate, ct).ConfigureAwait(false);
                Check.Equal(OpenNfsNlmV4Status.DeniedGracePeriod, await back.LockAsync(s.Handle, "host-new", 1, 8, 1, true, false, ct).ConfigureAwait(false), "a new lock in the grace period");
                for (ulong at = 0; at < 3; at++)
                {
                    OpenNfsNlmV4Status stolen = await b.LockAsync(s.Handle, "host-b", 1, at, 1, true, false, ct).ConfigureAwait(false);
                    Check.True(stolen != OpenNfsNlmV4Status.Granted, "Warden B in the grace period, byte " + at + ": " + stolen);
                }

                Check.Equal(OpenNfsNlmV4Status.Granted, await back.LockAsync(s.Handle, "host-a", 1, 0, 1, true, true, ct).ConfigureAwait(false), "NLM reclaim");
                NfsV40TestClient returned = await NfsV40TestClient.StartAsync(again4.Client, "four-a", "open", ct).ConfigureAwait(false);
                (OpenNfsV40Status Status, OpenNfsV40StateId? State) reclaimed = await returned.ReclaimAsync(s.Handle, OpenNfsV40ShareAccess.Both, OpenNfsV40ShareDeny.None, ct).ConfigureAwait(false);
                Check.Equal(OpenNfsV40Status.Ok, reclaimed.Status, "OPEN reclaim");
                Check.Equal(OpenNfsV40Status.Ok, (await returned.LockAsync(s.Handle, reclaimed.State!, 2, 1, ct, "the-owner", true).ConfigureAwait(false)).Status, "LOCK reclaim");
                Check.True((await returned.LockAsync(s.Handle, reclaimed.State!, 9, 1, ct, "never-held", true).ConfigureAwait(false)).Status != OpenNfsV40Status.Ok, "a reclaim of a lock that was never held");

                Check.True(await TestWait.UntilAsync(async () => await b.LockAsync(s.Handle, "host-b", 1, 1, 1, true, false, ct).ConfigureAwait(false) == OpenNfsNlmV4Status.Granted, ct, _Limit).ConfigureAwait(false), "what was not reclaimed is free after the grace period");
                await DeniedAsync(b, s.Handle, "host-b", 0, 1, "the reclaimed NLM lock", ct).ConfigureAwait(false);
                await DeniedAsync(b, s.Handle, "host-b", 2, 1, "the reclaimed NFSv4 lock", ct).ConfigureAwait(false);
                await UnlockedAsync(back, s.Handle, "host-a", 0, 1, ct).ConfigureAwait(false);
                await GrantedAsync(b, s.Handle, "host-b", 0, 1, "after its unlock", ct).ConfigureAwait(false);
            }
        }

        private static async Task DeadWardenAsync(CancellationToken ct)
        {
            await using (WardenNfsStateSetup s = await WardenNfsStateSetup.StartAsync(2, true, ct).ConfigureAwait(false))
            {
                await using NfsLockClient b = await s.LocksAsync(1, s.EditorCertificate, ct).ConfigureAwait(false);
                await using (NfsLockClient a = await s.LocksAsync(0, s.AdminCertificate, ct).ConfigureAwait(false))
                {
                    await GrantedAsync(a, s.Handle, "host-a", 0, 5, "NLM through Warden A", ct).ConfigureAwait(false);
                    await s.Warden(0).Nfs!.AbortAsync().ConfigureAwait(false);
                }

                DateTime killed = DateTime.UtcNow;
                while (DateTime.UtcNow < killed.AddSeconds(_Lease / 2))
                {
                    await DeniedAsync(b, s.Handle, "host-b", 0, 1, "before the lease ends", ct).ConfigureAwait(false);
                    await Task.Delay(1000, ct).ConfigureAwait(false);
                }

                // The janitor of a running cluster does this once a minute.
                await TestWait.UntilUtcAsync(killed.AddSeconds(_Lease + 1), ct).ConfigureAwait(false);
                await s.Fixture.Harness.Nodes[^1].Server.FileState!.RunMaintenanceAsync(ct).ConfigureAwait(false);
                Check.True(await b.LockAsync(s.Handle, "host-b", 1, 0, 1, true, false, ct).ConfigureAwait(false) != OpenNfsNlmV4Status.Granted, "its clients may still reclaim at another server");
                bool freed = await TestWait.UntilAsync(async () => await b.LockAsync(s.Handle, "host-b", 1, 0, 1, true, false, ct).ConfigureAwait(false) == OpenNfsNlmV4Status.Granted, ct, _Limit).ConfigureAwait(false);
                Check.True(freed, "released after the lease and the grace period");
            }
        }

        private static async Task KilledNodeAsync(CancellationToken ct)
        {
            await using (WardenNfsStateSetup s = await WardenNfsStateSetup.StartAsync(2, true, ct).ConfigureAwait(false))
            {
                await using NfsLockClient a = await s.LocksAsync(0, s.AdminCertificate, ct).ConfigureAwait(false);
                await using NfsLockClient b = await s.LocksAsync(1, s.EditorCertificate, ct).ConfigureAwait(false);
                await using NfsTestMount ma = await s.MountAsync(0, s.AdminCertificate, ct).ConfigureAwait(false);
                await using NfsTestMount mb = await s.MountAsync(1, s.EditorCertificate, ct).ConfigureAwait(false);
                NfsV40TestClient ca = await NfsV40TestClient.StartAsync(ma.Client, "four-a", "open", ct).ConfigureAwait(false);
                NfsV40TestClient cb = await NfsV40TestClient.StartAsync(mb.Client, "four-b", "open", ct).ConfigureAwait(false);
                OpenNfsV40StateId open = await OpenedAsync(ca, OpenNfsV40ShareDeny.Write, "NFSv4 through Warden A", ct).ConfigureAwait(false);
                await GrantedAsync(a, s.Handle, "host-a", 0, 5, "NLM through Warden A", ct).ConfigureAwait(false);
                await s.Fixture.Harness.StopNodeAsync(0, ct).ConfigureAwait(false);

                // The dead node may have left a grace period, and calls to it fail before Warden leaves it.
                for (int i = 0; i < 10; i++)
                {
                    OpenNfsNlmV4Status status = await b.LockAsync(s.Handle, "host-b", 1, 0, 1, true, false, ct).ConfigureAwait(false);
                    Check.True(status != OpenNfsNlmV4Status.Granted, "the lock outlives the node: " + status);
                    OpenNfsV40Status opened = (await cb.OpenAsync("k", OpenNfsV40ShareAccess.Write, OpenNfsV40ShareDeny.None, ct).ConfigureAwait(false)).Status;
                    Check.True(opened != OpenNfsV40Status.Ok, "the open outlives the node: " + opened);
                    await Task.Delay(500, ct).ConfigureAwait(false);
                }

                Check.True(await TestWait.UntilAsync(async () => await a.LockAsync(s.Handle, "host-a", 1, 6, 1, true, false, ct).ConfigureAwait(false) == OpenNfsNlmV4Status.Granted, ct, TimeSpan.FromSeconds(60)).ConfigureAwait(false), "Warden A's client goes on");
                await DeniedAsync(b, s.Handle, "host-b", 6, 1, "a lock taken after it", ct).ConfigureAwait(false);
                await DeniedAsync(b, s.Handle, "host-b", 0, 1, "and the one before", ct).ConfigureAwait(false);
                await UnlockedAsync(a, s.Handle, "host-a", 0, 0, ct).ConfigureAwait(false);
                await GrantedAsync(b, s.Handle, "host-b", 0, 0, "after the unlock", ct).ConfigureAwait(false);
                Check.Equal(OpenNfsV40Status.Ok, await ca.CloseAsync(s.Handle, open, ct).ConfigureAwait(false), "CLOSE");
            }
        }

        private static async Task NodesDownAsync(CancellationToken ct)
        {
            await using (WardenNfsStateSetup s = await WardenNfsStateSetup.StartAsync(1, false, ct).ConfigureAwait(false))
            {
                await using NfsLockClient a = await s.LocksAsync(0, s.AdminCertificate, ct).ConfigureAwait(false);
                await using NfsTestMount mount = await s.MountAsync(0, s.AdminCertificate, ct).ConfigureAwait(false);
                NfsV40TestClient four = await NfsV40TestClient.StartAsync(mount.Client, "four", "open", ct).ConfigureAwait(false);
                OpenNfsV40StateId open = await OpenedAsync(four, OpenNfsV40ShareDeny.None, "NFSv4", ct).ConfigureAwait(false);
                await GrantedAsync(a, s.Handle, "host-a", 0, 5, "with a node", ct).ConfigureAwait(false);
                await s.Fixture.Harness.StopNodeAsync(0, ct).ConfigureAwait(false);

                Check.True(!await IsGrantedAsync(() => a.LockAsync(s.Handle, "host-a", 1, 6, 1, true, false, ct)).ConfigureAwait(false), "an NLM lock nobody can decide");
                bool locked = false;
                try
                {
                    locked = (await four.LockAsync(s.Handle, open, 7, 1, ct).ConfigureAwait(false)).IsSuccess;
                }
                catch (OpenNfsClientException)
                {
                }

                Check.False(locked, "an NFSv4 lock nobody can decide");
                await UnlockedAsync(a, s.Handle, "host-a", 0, 5, ct).ConfigureAwait(false);
                Check.True(s.Warden(0).Nfs!.StateCount > 0, "the nodes are told later");
            }
        }

        private static async Task LeaseLostAsync(CancellationToken ct)
        {
            await using (WardenNfsStateSetup s = await WardenNfsStateSetup.StartAsync(2, false, ct).ConfigureAwait(false))
            {
                WardenHarness h = s.Fixture.Harness;
                await using (NfsLockClient a = await s.LocksAsync(0, s.AdminCertificate, ct).ConfigureAwait(false))
                {
                    await GrantedAsync(a, s.Handle, "host-a", 0, 5, "before", ct).ConfigureAwait(false);
                    Check.True(await WardenInstances.EndLeasesAsync(h, ct).ConfigureAwait(false) >= 1, "Warden is registered");

                    Check.True(!await IsGrantedAsync(() => a.LockAsync(s.Handle, "host-a", 1, 6, 1, true, false, ct)).ConfigureAwait(false), "a lock under the lost registration");
                }

                string last = "nothing";
                bool served = await TestWait.UntilAsync(async () =>
                {
                    try
                    {
                        await using NfsLockClient again = await s.LocksAsync(0, s.AdminCertificate, ct).ConfigureAwait(false);
                        OpenNfsNlmV4Status answer = await again.LockAsync(s.Handle, "host-c", 1, 0, 1, true, false, ct).ConfigureAwait(false);
                        last = answer.ToString();
                        return answer == OpenNfsNlmV4Status.Granted;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        last = ex.Message;
                        return false;
                    }
                }, ct, TimeSpan.FromSeconds(90)).ConfigureAwait(false);
                Check.True(served, "new clients are served, and the lost locks are released (last answer: " + last + ")");
            }
        }

        private static async Task IsolationAsync(CancellationToken ct)
        {
            await using (WardenNfsStateSetup s = await WardenNfsStateSetup.StartAsync(1, false, ct).ConfigureAwait(false))
            {
                WardenHarness h = s.Fixture.Harness;
                Tenant other = await h.TenantAsync("nfs-b", ct).ConfigureAwait(false);
                CredentialSecret stranger = await h.CredentialAsync(other.Id, "admin@nfs-b.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                await s.OfferAsync(other, stranger, ct).ConfigureAwait(false);
                X509Certificate2 strange = (await s.Fixture.RegisterAsync(stranger.Credential, "stranger", ct).ConfigureAwait(false)).Key;
                await using NfsLockClient mine = await s.LocksAsync(0, s.AdminCertificate, ct).ConfigureAwait(false);
                await using NfsLockClient colleague = await s.LocksAsync(0, s.EditorCertificate, ct).ConfigureAwait(false);
                await using NfsLockClient theirs = await s.LocksAsync(0, strange, ct).ConfigureAwait(false);
                byte[] their;
                await using (NfsTestMount mount = await s.MountAsync(0, strange, ct).ConfigureAwait(false))
                {
                    their = (await mount.HandleAsync("k", ct).ConfigureAwait(false)).Handle!;
                }

                await GrantedAsync(mine, s.Handle, "host", 0, 5, "a tenant's lock", ct).ConfigureAwait(false);
                await GrantedAsync(theirs, their, "host", 0, 5, "the same lock in another tenant's container", ct).ConfigureAwait(false);
                await QuietlyAsync(() => theirs.UnlockAsync(s.Handle, "host", 1, 0, 0, ct)).ConfigureAwait(false);
                await DeniedAsync(colleague, s.Handle, "probe", 0, 1, "another tenant cannot release it", ct).ConfigureAwait(false);
                await DeniedAsync(colleague, s.Handle, "host", 0, 1, "another principal of the same host name does not own it", ct).ConfigureAwait(false);
                await UnlockedAsync(colleague, s.Handle, "host", 0, 0, ct).ConfigureAwait(false);
                await DeniedAsync(colleague, s.Handle, "probe", 0, 1, "nor release it", ct).ConfigureAwait(false);
                await UnlockedAsync(theirs, their, "host", 0, 0, ct).ConfigureAwait(false);
                await DeniedAsync(colleague, s.Handle, "probe", 0, 1, "nor does an unlock in the other container", ct).ConfigureAwait(false);
                await UnlockedAsync(mine, s.Handle, "host", 0, 0, ct).ConfigureAwait(false);

                // OpenNFS takes two NFSv4 clients that call themselves the same for one that restarted, whatever their certificates:
                // the second ends the first one's state. It must not get at it.
                await using NfsTestMount a = await s.MountAsync(0, s.AdminCertificate, ct).ConfigureAwait(false);
                await using NfsTestMount b = await s.MountAsync(0, strange, ct).ConfigureAwait(false);
                NfsV40TestClient ca = await NfsV40TestClient.StartAsync(a.Client, "four-a", "open", ct).ConfigureAwait(false);
                OpenNfsV40StateId oa = await OpenedAsync(ca, OpenNfsV40ShareDeny.Both, "a tenant's open", ct).ConfigureAwait(false);
                NfsV40TestClient cb = await NfsV40TestClient.StartAsync(b.Client, "four-b", "open", ct).ConfigureAwait(false);
                OpenNfsV40StateId ob = await OpenedAsync(cb, OpenNfsV40ShareDeny.Both, "the same in another tenant", ct).ConfigureAwait(false);
                NfsV40TestClient thief = await NfsV40TestClient.StartAsync(b.Client, "four-c", "open", ct).ConfigureAwait(false);
                await QuietlyAsync(() => thief.CloseAsync(s.Handle, oa, ct)).ConfigureAwait(false);
                await using SmbTestClient smb = await s.SmbAsync(0, ct).ConfigureAwait(false);
                await WardenSmbFixture.RefusedAsync(() => SmbOpenAsync(smb, SmbTestClient.ShareAll, ct), NtStatus.SharingViolation, "the open is still there").ConfigureAwait(false);
                Check.Equal(OpenNfsV40Status.Ok, await cb.CloseAsync(their, ob, ct).ConfigureAwait(false), "CLOSE");
                await WardenSmbFixture.RefusedAsync(() => SmbOpenAsync(smb, SmbTestClient.ShareAll, ct), NtStatus.SharingViolation, "and after the other's close").ConfigureAwait(false);
            }
        }

        private static async Task NlmReleaseAsync(CancellationToken ct)
        {
            await using (WardenNfsStateSetup s = await WardenNfsStateSetup.StartAsync(1, false, ct).ConfigureAwait(false))
            {
                await using NfsLockClient holder = await s.LocksAsync(0, s.EditorCertificate, ct).ConfigureAwait(false);
                await using NfsLockClient admin = await s.LocksAsync(0, s.AdminCertificate, ct).ConfigureAwait(false);
                WardenNfsLockWatch watch = s.Warden(0).Nfs!.Locks;
                bool answers = true;
                watch.Probe = (address, token) => Task.FromResult(answers);

                await GrantedAsync(holder, s.Handle, "host", 0, 5, "before the restart", ct).ConfigureAwait(false);
                await GrantedAsync(holder, s.Handle, "bystander", 6, 1, "another host", ct).ConfigureAwait(false);
                Check.Equal(OpenNfsNlmV4Status.Granted, await holder.LockAsync(s.Handle, "host", 9, 9, 1, true, false, 3, ct).ConfigureAwait(false), "the first lock after the client's restart");
                await GrantedAsync(admin, s.Handle, "probe", 0, 5, "what it held before is released", ct).ConfigureAwait(false);
                await DeniedAsync(admin, s.Handle, "probe", 6, 1, "another host's lock is not", ct).ConfigureAwait(false);
                await DeniedAsync(admin, s.Handle, "probe", 9, 1, "nor the new one", ct).ConfigureAwait(false);
                await UnlockedAsync(admin, s.Handle, "probe", 0, 5, ct).ConfigureAwait(false);
                await UnlockedAsync(holder, s.Handle, "host", 0, 0, ct).ConfigureAwait(false);
                await holder.UnlockAsync(s.Handle, "host", 9, 0, 0, ct).ConfigureAwait(false);

                // A silent client that answers keeps its locks. One that does not is given three chances.
                s.Fixture.Harness.Settings.DataPlane.Nfs.LockClientTimeoutSeconds = 30;
                for (int i = 0; i < 5; i++) await watch.CheckAsync(ct).ConfigureAwait(false);
                await DeniedAsync(admin, s.Handle, "probe", 6, 1, "a client that is there", ct).ConfigureAwait(false);
                answers = false;
                for (int i = 0; i < 5; i++) await watch.CheckAsync(ct).ConfigureAwait(false);
                await DeniedAsync(admin, s.Handle, "probe", 6, 1, "a client that was heard a moment ago", ct).ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromSeconds(31), ct).ConfigureAwait(false);
                for (int i = 0; i < 4; i++) await watch.CheckAsync(ct).ConfigureAwait(false);
                await GrantedAsync(admin, s.Handle, "probe", 6, 1, "a dead client's lock is released", ct).ConfigureAwait(false);
                await UnlockedAsync(admin, s.Handle, "probe", 6, 1, ct).ConfigureAwait(false);

                await GrantedAsync(holder, s.Handle, "host", 0, 5, "before the credential is disabled", ct).ConfigureAwait(false);
                CredentialService credentials = s.Fixture.Harness.Credentials;
                Credential credential = await credentials.ReadAsync(s.Tenant.Id, s.Editor.Credential.Id, ct).ConfigureAwait(false);
                credential.Active = false;
                await credentials.UpdateAsync(s.Tenant.Id, credential, ct).ConfigureAwait(false);
                Check.True(await TestWait.UntilAsync(async () => await admin.LockAsync(s.Handle, "probe", 1, 0, 5, true, false, ct).ConfigureAwait(false) == OpenNfsNlmV4Status.Granted, ct, _Limit).ConfigureAwait(false), "released once the credential is disabled");
            }
        }

        private static async Task RecordedOnceAsync(CancellationToken ct)
        {
            await using (WardenNfsStateSetup s = await WardenNfsStateSetup.StartAsync(2, true, ct).ConfigureAwait(false))
            {
                WardenHarness h = s.Fixture.Harness;
                CredentialSecret viewer = await h.CredentialAsync(s.Tenant.Id, "viewer@nfs-a.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                X509Certificate2 viewerCertificate = (await s.Fixture.RegisterAsync(viewer.Credential, "viewer", ct).ConfigureAwait(false)).Key;
                await using NfsLockClient a = await s.LocksAsync(0, s.AdminCertificate, ct).ConfigureAwait(false);
                await using NfsLockClient b = await s.LocksAsync(1, s.EditorCertificate, ct).ConfigureAwait(false);
                await using NfsLockClient v = await s.LocksAsync(0, viewerCertificate, ct).ConfigureAwait(false);
                await using NfsTestMount ma = await s.MountAsync(0, s.AdminCertificate, ct).ConfigureAwait(false);
                await using NfsTestMount mb = await s.MountAsync(1, s.EditorCertificate, ct).ConfigureAwait(false);
                NfsV40TestClient ca = await NfsV40TestClient.StartAsync(ma.Client, "four-a", "open", ct).ConfigureAwait(false);
                NfsV40TestClient cb = await NfsV40TestClient.StartAsync(mb.Client, "four-b", "open", ct).ConfigureAwait(false);
                using (WardenMetricCapture warden = new WardenMetricCapture())
                using (TelemetryCapture node = new TelemetryCapture())
                {
                    await GrantedAsync(a, s.Handle, "host-a", 0, 5, "NLM through Warden A", ct).ConfigureAwait(false);
                    CheckCount(warden, node, "LOCK", 1, 0);
                    await DeniedAsync(b, s.Handle, "host-b", 4, 2, "NLM through Warden B", ct).ConfigureAwait(false);
                    CheckCount(warden, node, "LOCK", 1, 1);
                    // OpenNFS takes a refused lock back at the host. That is no unlock of a client.
                    CheckCount(warden, node, "LOCKU", 0, 0);
                    Check.True(await v.LockAsync(s.Handle, "host-v", 1, 8, 1, true, false, ct).ConfigureAwait(false) != OpenNfsNlmV4Status.Granted, "a viewer's lock");
                    Check.Equal(1L, warden.Sum(WardenTelemetry.FileOperationDurationSeconds, "protocol=nfs", "operation=LOCK", "outcome=denied"), "a refusal is Warden's");
                    CheckCount(warden, node, "LOCK", 1, 1);

                    OpenNfsV40StateId oa = await OpenedAsync(ca, OpenNfsV40ShareDeny.None, "NFSv4 through Warden A", ct).ConfigureAwait(false);
                    CheckCount(warden, node, "OPEN", 1, 0);
                    Check.Equal(OpenNfsV40Status.ShareDenied, (await cb.OpenAsync("k", OpenNfsV40ShareAccess.Read, OpenNfsV40ShareDeny.Write, ct).ConfigureAwait(false)).Status, "an open that denies writes, with a writer at Warden A");
                    CheckCount(warden, node, "OPEN", 1, 1);
                    OpenNfsV40LockResult la = await ca.LockAsync(s.Handle, oa, 5, 2, ct).ConfigureAwait(false);
                    Check.Equal(OpenNfsV40Status.Ok, la.Status, "LOCK");
                    CheckCount(warden, node, "LOCK", 2, 1);
                    Check.Equal(1.0, node.Sum("pepperx.files.conflicts", "pepperx.protocol", "nfs", "pepperx.kind", "lock"), "one lock conflict");
                    Check.Equal(1.0, node.Sum("pepperx.files.conflicts", "pepperx.protocol", "nfs", "pepperx.kind", "share"), "one share conflict");
                    await h.Nodes[^1].Server.FileState!.PublishStatisticsAsync(ct).ConfigureAwait(false);
                    Check.Equal(1.0, node.Observe("pepperx.files.opens", "pepperx.protocol", "nfs"), "one open");
                    Check.Equal(2.0, node.Observe("pepperx.files.locks", "pepperx.protocol", "nfs"), "two locks");

                    Check.Equal(OpenNfsV40Status.Ok, (await ca.UnlockAsync(s.Handle, la.StateId!, 5, 2, ct).ConfigureAwait(false)).Status, "LOCKU");
                    CheckCount(warden, node, "LOCKU", 1, 0);
                    await UnlockedAsync(a, s.Handle, "host-a", 0, 5, ct).ConfigureAwait(false);
                    CheckCount(warden, node, "LOCKU", 2, 0);
                    Check.Equal(OpenNfsV40Status.Ok, await ca.CloseAsync(s.Handle, oa, ct).ConfigureAwait(false), "CLOSE");
                    CheckCount(warden, node, "CLOSE", 1, 0);
                    await h.Nodes[0].Server.FileState!.PublishStatisticsAsync(ct).ConfigureAwait(false);
                    Check.Equal(0.0, node.Observe("pepperx.files.opens", "pepperx.protocol", "nfs"), "no open is left");
                    Check.Equal(0.0, node.Observe("pepperx.files.locks", "pepperx.protocol", "nfs"), "no lock is left");
                    Check.Equal(warden.Sum(WardenTelemetry.RequestsTotal, "protocol=nfs"), warden.Sum(WardenTelemetry.FileOperationDurationSeconds, "protocol=nfs"), "each request has one duration");
                    foreach (System.Diagnostics.Activity span in node.Spans)
                    {
                        foreach (KeyValuePair<string, object?> tag in span.TagObjects)
                        {
                            string value = tag.Value?.ToString() ?? String.Empty;
                            if (span.OperationName.StartsWith("nfs ", StringComparison.Ordinal)) Check.False(value.Contains("host-", StringComparison.Ordinal) || value.Contains(s.BackendName, StringComparison.Ordinal) || value.Contains(s.Tenant.Id, StringComparison.Ordinal), span.OperationName + " says " + tag.Key + "=" + value);
                        }
                    }
                }
            }
        }

        private static void CheckCount(WardenMetricCapture warden, TelemetryCapture node, string operation, int done, int refused)
        {
            Check.Equal((long)done, warden.Sum(WardenTelemetry.FileOperationDurationSeconds, "protocol=nfs", "operation=" + operation, "outcome=success"), operation + " done, at Warden");
            Check.Equal((long)refused, warden.Sum(WardenTelemetry.FileOperationDurationSeconds, "protocol=nfs", "operation=" + operation, "outcome=client_error"), operation + " refused, at Warden");
            Check.Equal(done, node.Of("pepperx.files.operation.duration").FindAll(m => m.Matches("pepperx.protocol", "nfs", "pepperx.operation", operation, "pepperx.status", "ok")).Count, operation + " done, at the node");
            Check.Equal(refused, node.Of("pepperx.files.operation.duration").FindAll(m => m.Matches("pepperx.protocol", "nfs", "pepperx.operation", operation, "pepperx.status", "client_error")).Count, operation + " refused, at the node");
        }

        private static async Task GrantedAsync(NfsLockClient client, byte[] handle, string caller, ulong offset, ulong length, string what, CancellationToken ct)
        {
            Check.Equal(OpenNfsNlmV4Status.Granted, await client.LockAsync(handle, caller, 1, offset, length, true, false, ct).ConfigureAwait(false), what);
        }

        private static async Task DeniedAsync(NfsLockClient client, byte[] handle, string caller, ulong offset, ulong length, string what, CancellationToken ct)
        {
            Check.Equal(OpenNfsNlmV4Status.Denied, await client.LockAsync(handle, caller, 1, offset, length, true, false, ct).ConfigureAwait(false), what);
        }

        private static async Task UnlockedAsync(NfsLockClient client, byte[] handle, string caller, ulong offset, ulong length, CancellationToken ct)
        {
            Check.Equal(OpenNfsNlmV4Status.Granted, await client.UnlockAsync(handle, caller, 1, offset, length, ct).ConfigureAwait(false), "unlock by " + caller);
        }

        private static async Task<OpenNfsV40StateId> OpenedAsync(NfsV40TestClient client, OpenNfsV40ShareDeny deny, string what, CancellationToken ct)
        {
            (OpenNfsV40Status Status, OpenNfsV40StateId? State) opened = await client.OpenAsync("k", OpenNfsV40ShareAccess.Both, deny, ct).ConfigureAwait(false);
            Check.Equal(OpenNfsV40Status.Ok, opened.Status, what);
            return opened.State!;
        }

        private static Task<OpenCifsClientOpenHandle> SmbOpenAsync(SmbTestClient client, uint share, CancellationToken ct)
        {
            return client.OpenAsync("k", SmbTestClient.ReadWrite, share, Smb2CreateDisposition.Open, ct);
        }

        private static Smb2LockElement[] SmbLock(ulong offset, ulong length)
        {
            return new Smb2LockElement[] { new Smb2LockElement { Offset = offset, Length = length, Flags = Smb2LockFlags.ExclusiveLock | Smb2LockFlags.FailImmediately } };
        }

        private static async Task<bool> IsGrantedAsync(Func<Task<OpenNfsNlmV4Status>> call)
        {
            try
            {
                return await call().ConfigureAwait(false) == OpenNfsNlmV4Status.Granted;
            }
            catch (OpenNfsClientException)
            {
                return false;
            }
        }

        // What the server answers does not matter, only what it does.
        private static async Task QuietlyAsync<T>(Func<Task<T>> call)
        {
            try
            {
                await call().ConfigureAwait(false);
            }
            catch (OpenNfsClientException)
            {
            }
        }
    }
}
