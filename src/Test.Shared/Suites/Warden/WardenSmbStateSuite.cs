namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Client;
    using OpenCIFS.Protocol;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Services;
    using PepperX.Server;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Core.Telemetry;
    using PepperX.Warden.Server.Settings;
    using Test.Shared.FileProtocols;
    using Touchstone.Core;

    /// <summary>
    /// SMB opens, locks, share modes, and delete marks through Warden as the nodes hold them (FP10.6): between two Wardens, a
    /// node's own SMB and NFS clients, and after a Warden or a node died; and change notifications from every protocol (FP12.1).
    /// </summary>
    public static class WardenSmbStateSuite
    {
        private const string _SuiteId = "WardenSmbState";
        private const string _NodeUser = "nodeuser";
        private const string _NodePassword = "a long password of a node";
        private const int _LeaseSeconds = 15;
        private const uint _ReadOnly = 0x00120089U;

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
            string? durable = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden SMB state on the nodes (FP10.6, FP12.1)",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "TwoWardens", "Share modes, byte-range locks, waiting locks, and delete-on-close hold between clients of two Wardens in front of two nodes", TwoWardensAsync, null, durable),
                    new TestCaseDescriptor(_SuiteId, "ContainerAccess", "Withdrawing a container over SMB or making it read-only reaches connected clients of both Wardens, administrators too, drops what they hold up writers with, and leaves REST alone; offering it again needs no new connection (FP29.2)", ContainerAccessAsync, null, durable),
                    new TestCaseDescriptor(_SuiteId, "NodeClients", "They hold between clients of Warden and a node's own SMB and NFS clients, in both directions", NodeClientsAsync, null, durable),
                    new TestCaseDescriptor(_SuiteId, "KilledWarden", "What clients of a killed Warden held is released after its lease and not before; the other Warden stays usable", KilledWardenAsync, null, durable),
                    new TestCaseDescriptor(_SuiteId, "KilledNode", "A killed node loses no lock or share mode of a Warden client, which goes on over the other node", KilledNodeAsync, null, durable),
                    new TestCaseDescriptor(_SuiteId, "NodesDown", "While no node answers, opens, locks, and reads are refused; closing and unlocking work", NodesDownAsync, null, durable),
                    new TestCaseDescriptor(_SuiteId, "LeaseLost", "A Warden whose lease ended closes its SMB connections, registers under a new name, and serves again", LeaseLostAsync, null, durable),
                    new TestCaseDescriptor(_SuiteId, "Notifications", "A client that watches a folder hears of changes made over REST, by another connection, through another Warden, and at a node; clients of another tenant or without the right to read do not", NotificationsAsync, null, durable),
                    new TestCaseDescriptor(_SuiteId, "RecordedOnce", "A lock, a refused lock, and an unlock through Warden are recorded once by Warden and once by the node, and the node's gauges count what Warden's clients hold", RecordedOnceAsync, null, durable),
                    new TestCaseDescriptor(_SuiteId, "SizesDuringFlush", "Asking either Warden for a file while a client's writes are being committed gives the size with the writes, never the one before", SizesDuringFlushAsync),
                    new TestCaseDescriptor(_SuiteId, "HoldRelease", "An administrator of the tenant, and a system administrator over REST, WebSockets, and MCP, lists and releases what a client of another Warden holds; other tenants and roles cannot; every release is audited", HoldReleaseAsync)
                });
        }

        private static async Task<WardenSmbStateSetup> SetupAsync(CancellationToken ct, int nodes = 2, bool everySurface = false)
        {
            WardenSmbFixture f = await WardenSmbFixture.StartAsync(null, ct, o =>
            {
                // A Memory node keeps its state itself: both Wardens front the one node.
                bool durable = TestTarget.Current == TestTargetEnum.Durable;
                o.NodeCount = durable ? nodes : 1;
                o.Cluster = durable;
                o.Websockets = everySurface;
                o.McpHttp = everySurface;
                o.ConfigureNode = s =>
                {
                    s.Files.LockLeaseSeconds = _LeaseSeconds;
                    s.Smb.Enabled = true;
                    s.Smb.Hostname = "127.0.0.1";
                    s.Smb.Port = WardenTestPorts.Free();
                };
            }).ConfigureAwait(false);
            try
            {
                WardenHarness h = f.Harness;
                Tenant tenant = await h.TenantAsync("smb-a", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@smb-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                CredentialSecret editor = await h.CredentialAsync(tenant.Id, "ed@smb-a.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false);
                await f.ContainerAsync(admin, "open", ct).ConfigureAwait(false);
                await f.PutAsync(admin, "open", "k", "0123456789", ct).ConfigureAwait(false);
                await f.SmbAsync(tenant.Id, true, true, false, PepperX.Warden.Core.Enums.SmbEncryptionEnum.Off, ct).ConfigureAwait(false);
                WardenSettings second = await h.StartReplicaAsync(ct).ConfigureAwait(false);
                FrontendContainer container = (await h.Server.Database!.Containers.ReadByNameAsync(tenant.Id, "open", ct).ConfigureAwait(false))!;
                return new WardenSmbStateSetup(f, tenant, admin, editor, second.DataPlane.Smb.Port, container.BackendName);
            }
            catch
            {
                await f.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        private static async Task HoldReleaseAsync(CancellationToken ct)
        {
            await using (WardenSmbStateSetup s = await SetupAsync(ct, 2, true).ConfigureAwait(false))
            {
                WardenHarness h = s.Fixture.Harness;
                WardenHoldApi api = new WardenHoldApi(h, s.Tenant.Id);
                Dictionary<string, string> admin = WardenHarness.Headers(s.Admin);
                string systemToken = await h.AdminTokenAsync(ct).ConfigureAwait(false);
                Dictionary<string, string> system = WardenHarness.Bearer(systemToken, null);
                Tenant other = await h.TenantAsync("smb-b", ct).ConfigureAwait(false);
                CredentialSecret stranger = await h.CredentialAsync(other.Id, "admin@smb-b.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                Dictionary<string, string> foreign = WardenHarness.Headers(stranger);
                WardenHoldApi others = new WardenHoldApi(h, other.Id);

                await using SmbTestClient a = await s.FirstAsync(s.Admin, ct).ConfigureAwait(false);
                await using SmbTestClient b = await s.SecondAsync(s.Editor, ct).ConfigureAwait(false);
                OpenCifsClientOpenHandle hb = await b.OpenAsync("k", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
                await b.Connection.LockAsync(hb, new Smb2LockElement[] { new Smb2LockElement { Offset = 0, Length = 4, Flags = Smb2LockFlags.ExclusiveLock | Smb2LockFlags.FailImmediately } }, ct).ConfigureAwait(false);

                List<System.Text.Json.JsonElement> holds = await api.ListAsync(admin, String.Empty, ct).ConfigureAwait(false);
                Check.Equal(2, holds.Count, "an open and a lock: " + String.Join(" ", holds.Select(x => x.GetRawText())));
                System.Text.Json.JsonElement held = holds.Single(x => String.Equals(WardenHoldApi.Text(x, "kind"), "lock", StringComparison.OrdinalIgnoreCase));
                System.Text.Json.JsonElement open = holds.Single(x => String.Equals(WardenHoldApi.Text(x, "kind"), "open", StringComparison.OrdinalIgnoreCase));
                Check.Equal("open", WardenHoldApi.Text(open, "container"), "the tenant's name of the container, not the node's");
                Check.Equal("k", WardenHoldApi.Text(open, "path"), "path");
                Check.True(WardenHoldApi.Text(open, "clientName").Contains("127.0.0.1", StringComparison.Ordinal), "the client behind Warden, not Warden: " + open.GetRawText());
                string lockId = WardenHoldApi.Text(held, "id");
                string openId = WardenHoldApi.Text(open, "id");
                string client = WardenHoldApi.Text(open, "clientId");

                Dictionary<string, string> editor = WardenHarness.Headers(s.Editor);
                await api.CallAsync(editor, String.Empty, null, 403, "an editor cannot list", ct).ConfigureAwait(false);
                await api.CallAsync(editor, "/release", new { Id = lockId }, 403, "or release, not even its own", ct).ConfigureAwait(false);
                await api.CallAsync(foreign, String.Empty, null, 404, "another tenant's administrator does not see the tenant", ct).ConfigureAwait(false);
                await api.CallAsync(foreign, "/release", new { Id = lockId }, 404, "or release in it", ct).ConfigureAwait(false);
                Check.Equal(0, (await others.ListAsync(foreign, String.Empty, ct).ConfigureAwait(false)).Count, "a tenant without containers sees nothing");
                await others.CallAsync(foreign, "/release", new { Id = lockId }, 404, "the ID of another tenant's lock is unknown in its own", ct).ConfigureAwait(false);
                await others.CallAsync(foreign, "/release", new { ClientId = client }, 404, "and so is the client", ct).ConfigureAwait(false);
                await others.CallAsync(foreign, "/release", new { ClientId = client, Containers = new string[] { s.BackendName, "open" } }, 404, "whatever containers it names", ct).ConfigureAwait(false);
                foreach (Dictionary<string, string> refused in new Dictionary<string, string>[] { admin, foreign, editor })
                {
                    WardenRestReply list = await h.RestAsync(HttpMethod.Get, "/v1.0/admin/files/holds", refused, null, ct).ConfigureAwait(false);
                    Check.Equal(403, list.Status, "the nodes' list is for system administrators: " + list);
                    WardenRestReply release = await h.RestAsync(HttpMethod.Post, "/v1.0/admin/files/holds/release", refused, "{\"Id\":\"" + lockId + "\"}", ct).ConfigureAwait(false);
                    Check.Equal(403, release.Status, "and so is the release: " + release);
                }

                await api.CallAsync(admin, "/release", new { }, 400, "neither an ID nor a client", ct).ConfigureAwait(false);
                Check.Equal(2, (await api.ListAsync(admin, String.Empty, ct).ConfigureAwait(false)).Count, "nothing was released so far");

                await api.ReleaseAsync(admin, new { Id = lockId, Reason = "ticket 7" }, 1, "the lock", ct).ConfigureAwait(false);
                AuditRecord record = (await api.AuditedAsync(s.Tenant.Id, "ticket 7", 1, ct).ConfigureAwait(false))[0];
                Check.True(record.StatusDescription!.Contains("open/k", StringComparison.Ordinal) && record.StatusDescription.Contains("1 released", StringComparison.Ordinal), "what was released: " + record.StatusDescription);
                Check.Equal(s.Admin.Credential.Id, record.PrincipalId, "and by whom");
                OpenCifsClientOpenHandle ha = await a.OpenAsync("k", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
                await a.Connection.LockAsync(ha, new Smb2LockElement[] { new Smb2LockElement { Offset = 0, Length = 4, Flags = Smb2LockFlags.ExclusiveLock | Smb2LockFlags.FailImmediately } }, ct).ConfigureAwait(false);
                await FsHoldSuite.ExpectAsync(() => b.Connection.LockAsync(hb, new Smb2LockElement[] { new Smb2LockElement { Offset = 0, Length = 4, Flags = Smb2LockFlags.Unlock } }, ct), NtStatus.RangeNotLocked, "Warden B's memory let the lock go").ConfigureAwait(false);
                await a.Connection.CloseAsync(ha, false, ct).ConfigureAwait(false);

                await api.ReleaseAsync(admin, new { ClientId = client }, 1, "all of the client", ct).ConfigureAwait(false);
                await FsHoldSuite.ExpectAsync(() => b.Connection.WriteAsync(hb, new byte[1], 0, ct), NtStatus.FileClosed, "Warden B closed the open").ConfigureAwait(false);
                Check.Equal(0, (await api.ListAsync(admin, String.Empty, ct).ConfigureAwait(false)).Count, "nothing is held");

                // The system administrator, over the nodes' own operations.
                for (int i = 0; i < 3; i++)
                {
                    await b.OpenAsync("system" + i, SmbTestClient.ReadWrite, SmbTestClient.ShareNone, Smb2CreateDisposition.Create, ct).ConfigureAwait(false);
                }

                WardenRestReply all = await h.RestAsync(HttpMethod.Get, "/v1.0/admin/files/holds?protocol=Smb", system, null, ct).ConfigureAwait(false);
                Check.Equal(200, all.Status, "a system administrator lists: " + all);
                List<System.Text.Json.JsonElement> listed = all.Json().RootElement.GetProperty("Objects").EnumerateArray().ToList();
                Check.Equal(3, listed.Count, "three opens: " + all);
                Check.True(listed.All(x => WardenHoldApi.Text(x, "Container") == s.BackendName), "with the nodes' names");
                string[] ids = listed.Select(x => WardenHoldApi.Text(x, "Id")).ToArray();
                WardenRestReply rest = await h.RestAsync(HttpMethod.Post, "/v1.0/admin/files/holds/release", system, "{\"Id\":\"" + ids[0] + "\",\"Reason\":\"rest\"}", ct).ConfigureAwait(false);
                Check.Equal(200, rest.Status, "REST: " + rest);
                Check.Equal(1, rest.Json().RootElement.GetProperty("Released").GetInt32(), "REST: " + rest);
                await using (WardenWsClient ws = await h.WebsocketAsync(WardenHarness.Bearer(systemToken, s.Tenant.Id), ct).ConfigureAwait(false))
                {
                    string answer = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"FileHoldRelease\",\"Body\":{\"Id\":\"" + ids[1] + "\",\"Reason\":\"websocket\"}}", ct).ConfigureAwait(false);
                    Check.True(answer.Contains("\"Released\":1", StringComparison.Ordinal), "WebSocket: " + answer);
                }

                WardenMcpHttpClient mcp = h.Mcp(system);
                await mcp.InitializeAsync(ct).ConfigureAwait(false);
                WardenRestReply tool = await mcp.CallAsync("pepperx_file_hold_release", "{\"id\":\"" + ids[2] + "\",\"reason\":\"mcp\"}", ct).ConfigureAwait(false);
                Check.False(WardenMcpHttpClient.Failed(tool), "MCP: " + tool);
                Check.Equal(0, (await api.ListAsync(admin, String.Empty, ct).ConfigureAwait(false)).Count, "all three are released");
                for (int i = 0; i < 3; i++) await api.AuditedAsync(null, ids[i], 1, ct).ConfigureAwait(false);
                await api.AuditedAsync(null, String.Empty, 5, ct).ConfigureAwait(false);

                WardenMcpHttpClient tenantMcp = h.Mcp(admin);
                await tenantMcp.InitializeAsync(ct).ConfigureAwait(false);
                WardenRestReply hidden = await tenantMcp.CallAsync("pepperx_file_hold_list", "{}", ct).ConfigureAwait(false);
                Check.True(WardenMcpHttpClient.Failed(hidden), "a tenant administrator has no such tool: " + hidden);
                await using (WardenWsClient ws = await h.WebsocketAsync(admin, ct).ConfigureAwait(false))
                {
                    string answer = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"FileHoldEnumerate\",\"Body\":{}}", ct).ConfigureAwait(false);
                    Check.True(answer.Contains("403", StringComparison.Ordinal), "nor the WebSocket operation: " + answer);
                }
            }
        }

        private static async Task SizesDuringFlushAsync(CancellationToken ct)
        {
            // One node: writes that are not committed show only on the node that took them.
            await using (WardenSmbStateSetup s = await SetupAsync(ct, 1).ConfigureAwait(false))
            {
                byte[] content = Encoding.ASCII.GetBytes("content");
                const int files = 24;
                List<SmbTestClient> readers = new List<SmbTestClient>();
                await using SmbTestClient writer = await s.FirstAsync(s.Admin, ct).ConfigureAwait(false);
                try
                {
                    for (int i = 0; i < 6; i++) readers.Add(i < 4 ? await s.FirstAsync(s.Admin, ct).ConfigureAwait(false) : await s.SecondAsync(s.Admin, ct).ConfigureAwait(false));
                    for (int round = 0; round < 6; round++)
                    {
                        string folder = "round" + round;
                        await writer.Share.Directories.CreateAsync(folder, ct).ConfigureAwait(false);
                        OpenCifsClientOpenHandle[] open = new OpenCifsClientOpenHandle[files];
                        for (int i = 0; i < files; i++)
                        {
                            open[i] = await writer.OpenAsync(folder + "/f" + i, SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Create, ct).ConfigureAwait(false);
                            await writer.Connection.WriteAsync(open[i], content, 0, ct).ConfigureAwait(false);
                        }

                        int file = 0;
                        Task flushing = Task.Run(async () =>
                        {
                            for (int i = 0; i < files; i++)
                            {
                                Volatile.Write(ref file, i);
                                await writer.Connection.FlushAsync(open[i], ct).ConfigureAwait(false);
                            }
                        }, ct);
                        await Task.WhenAll(readers.Select((reader, index) => Task.Run(async () =>
                        {
                            string through = " through Warden " + (index < 4 ? "A" : "B");
                            do
                            {
                                if (index % 2 == 0)
                                {
                                    string name = "f" + Volatile.Read(ref file);
                                    OpenCifsClientOpenHandle asked = await reader.OpenAsync(folder + "/" + name, SmbTestClient.ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
                                    byte[] standard = await reader.Connection.QueryInfoAsync(asked, FileInformationClass.StandardInformation, cancellationToken: ct).ConfigureAwait(false);
                                    Check.Equal((long)content.Length, BitConverter.ToInt64(standard, 8), "the size of " + name + " by its handle" + through);
                                    await reader.Connection.CloseAsync(asked, false, ct).ConfigureAwait(false);
                                }
                                else
                                {
                                    foreach (OpenCifsClientDirectoryEntry entry in await reader.Share.Directories.EnumerateAsync(folder, "f*", ct).ConfigureAwait(false))
                                        Check.Equal((ulong)content.Length, (ulong)entry.EndOfFile, "the size of " + entry.FileName + " in a listing" + through);
                                }
                            }
                            while (!flushing.IsCompleted);
                        }, ct))).ConfigureAwait(false);
                        await flushing.ConfigureAwait(false);
                        foreach (OpenCifsClientOpenHandle handle in open) await writer.Connection.CloseAsync(handle, false, ct).ConfigureAwait(false);
                    }
                }
                finally
                {
                    foreach (SmbTestClient reader in readers) await reader.DisposeAsync().ConfigureAwait(false);
                }
            }
        }

        private static async Task ContainerAccessAsync(CancellationToken ct)
        {
            await using (WardenSmbStateSetup s = await SetupAsync(ct).ConfigureAwait(false))
            {
                WardenHarness h = s.Fixture.Harness;
                await s.Fixture.ContainerAsync(s.Admin, "side", ct).ConfigureAwait(false);
                string id = (await h.Server.Database!.Containers.ReadByNameAsync(s.Tenant.Id, "open", ct).ConfigureAwait(false))!.Id;
                string path = "/v1.0/tenants/" + s.Tenant.Id + "/containers/" + id + "/file-access";
                CredentialSecret viewer = await h.CredentialAsync(s.Tenant.Id, "viewer@access.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                await using SmbTestClient a = await s.FirstAsync(s.Admin, ct).ConfigureAwait(false);
                await using SmbTestClient b = await s.SecondAsync(s.Admin, ct).ConfigureAwait(false);
                await using SmbTestClient reader = await s.SecondAsync(viewer, ct).ConfigureAwait(false);
                byte[] text = Encoding.UTF8.GetBytes("changed");

                OpenCifsClientOpenHandle held = await OpenAsync(b, SmbTestClient.ShareNone, ct).ConfigureAwait(false);
                await s.Fixture.ManageAsync(HttpMethod.Put, path, "{\"readOnly\":true}", 200, ct).ConfigureAwait(false);
                await WardenSmbFixture.BecomesRefusedAsync(() => b.Connection.WriteAsync(held, text, 0, ct), NtStatus.AccessDenied, "an administrator's open file at Warden B can no longer be written", ct).ConfigureAwait(false);
                await WardenSmbFixture.BecomesRefusedAsync(() => OpenAsync(a, SmbTestClient.ShareAll, ct), NtStatus.AccessDenied, "nor opened to write through Warden A", ct).ConfigureAwait(false);
                await WardenSmbFixture.RefusedAsync(() => a.Share.Files.DeleteAsync("k", ct), NtStatus.AccessDenied, "nor deleted").ConfigureAwait(false);
                await WardenSmbFixture.RefusedAsync(() => a.Share.Directories.CreateAsync("dir", ct), NtStatus.AccessDenied, "nor a folder made").ConfigureAwait(false);
                await WardenSmbFixture.RefusedAsync(() => a.Share.Files.RenameAsync("k", "k2", false, ct), NtStatus.AccessDenied, "nor anything renamed").ConfigureAwait(false);
                Check.NotNull(await s.Fixture.AuditedAsync(s.Tenant.Id, AuditEventTypeEnum.AuthorizationDenied, "read-only for NFS and SMB", ct).ConfigureAwait(false), "the refusals say why in the audit log");
                Check.True(await TestWait.UntilAsync(async () => await ReadsAsync(a, ct).ConfigureAwait(false), ct, TimeSpan.FromSeconds(15)).ConfigureAwait(false), "an exclusive open of someone who may only read holds up nobody");
                await b.Connection.CloseAsync(held, false, ct).ConfigureAwait(false);
                Check.True(await ReadsAsync(reader, ct).ConfigureAwait(false), "a viewer reads as before");
                await s.Fixture.PutAsync(s.Admin, "open", "k", "0123456789", ct).ConfigureAwait(false);

                // Read-only takes away and never gives: a viewer still may not write when it ends.
                await s.Fixture.ManageAsync(HttpMethod.Put, path, "{\"readOnly\":false}", 200, ct).ConfigureAwait(false);
                Check.True(await TestWait.UntilAsync(async () => await SucceedsAsync(() => a.Share.Files.WriteAllBytesAsync("k", text, ct)).ConfigureAwait(false), ct, TimeSpan.FromSeconds(15)).ConfigureAwait(false), "written again");
                await WardenSmbFixture.RefusedAsync(() => reader.Share.Files.WriteAllBytesAsync("k", text, ct), NtStatus.AccessDenied, "a viewer writes").ConfigureAwait(false);

                await s.Fixture.ManageAsync(HttpMethod.Put, path, "{\"smb\":false}", 200, ct).ConfigureAwait(false);
                await WardenSmbFixture.BecomesRefusedAsync(() => a.Share.Files.ReadAllBytesAsync("k", ct), NtStatus.AccessDenied, "a withdrawn container is not read through Warden A", ct).ConfigureAwait(false);
                await WardenSmbFixture.BecomesRefusedAsync(() => b.Share.Files.ReadAllBytesAsync("k", ct), NtStatus.AccessDenied, "nor through Warden B", ct).ConfigureAwait(false);
                await WardenSmbFixture.RefusedAsync(() => a.Share.Directories.EnumerateAsync(String.Empty, "*", ct), NtStatus.AccessDenied, "nor listed").ConfigureAwait(false);
                await WardenSmbFixture.RefusedAsync(() => s.FirstAsync(s.Admin, ct), NtStatus.AccessDenied, "nor connected through Warden A").ConfigureAwait(false);
                await WardenSmbFixture.RefusedAsync(() => s.SecondAsync(s.Admin, ct), NtStatus.AccessDenied, "nor through Warden B").ConfigureAwait(false);
                Check.NotNull(await s.Fixture.AuditedAsync(s.Tenant.Id, AuditEventTypeEnum.AuthorizationDenied, "not offered over SMB", ct).ConfigureAwait(false), "audited with the reason");
                Check.Equal(200, (await s.Fixture.GetAsync(s.Admin, "open", "k", ct).ConfigureAwait(false)).Status, "REST reads it");
                await s.Fixture.PutAsync(s.Admin, "open", "k", "over REST", ct).ConfigureAwait(false);

                await using SmbTestClient beside = await s.Fixture.ConnectAsync(s.Admin, "side", ct).ConfigureAwait(false);
                await s.Fixture.ManageAsync(HttpMethod.Put, path, "{\"smb\":true}", 200, ct).ConfigureAwait(false);
                Check.True(await TestWait.UntilAsync(async () => await ReadsAsync(a, ct).ConfigureAwait(false) && await ReadsAsync(b, ct).ConfigureAwait(false), ct, TimeSpan.FromSeconds(15)).ConfigureAwait(false), "offered again, the connected clients go on");
                OpenCifsShareSession late = await beside.Client.OpenShareAsync("open", ct).ConfigureAwait(false);
                Check.Equal("over REST", Encoding.UTF8.GetString(await late.Files.ReadAllBytesAsync("k", ct).ConfigureAwait(false)), "as does one that signed in while it was withdrawn");
            }
        }

        private static Task<bool> ReadsAsync(SmbTestClient client, CancellationToken ct)
        {
            return SucceedsAsync(() => client.Share.Files.ReadAllBytesAsync("k", ct));
        }

        private static async Task<bool> SucceedsAsync(Func<Task> action)
        {
            try
            {
                await action().ConfigureAwait(false);
                return true;
            }
            catch (OpenCifsClientException)
            {
                return false;
            }
        }

        private static async Task TwoWardensAsync(CancellationToken ct)
        {
            await using (WardenSmbStateSetup s = await SetupAsync(ct).ConfigureAwait(false))
            {
                await using SmbTestClient a = await s.FirstAsync(s.Admin, ct).ConfigureAwait(false);
                await using SmbTestClient b = await s.SecondAsync(s.Editor, ct).ConfigureAwait(false);

                OpenCifsClientOpenHandle held = await OpenAsync(a, SmbTestClient.ShareNone, ct).ConfigureAwait(false);
                await RefusedOpenAsync(b, "an exclusive open through Warden A refuses Warden B", ct).ConfigureAwait(false);
                await a.Connection.CloseAsync(held, false, ct).ConfigureAwait(false);
                held = await OpenAsync(b, SmbTestClient.ShareNone, ct).ConfigureAwait(false);
                await RefusedOpenAsync(a, "and the other way", ct).ConfigureAwait(false);
                await b.Connection.CloseAsync(held, false, ct).ConfigureAwait(false);

                OpenCifsClientOpenHandle ha = await OpenAsync(a, SmbTestClient.ShareAll, ct).ConfigureAwait(false);
                OpenCifsClientOpenHandle hb = await OpenAsync(b, SmbTestClient.ShareAll, ct).ConfigureAwait(false);
                await a.Connection.LockAsync(ha, Lock(0, 5), ct).ConfigureAwait(false);
                await WardenSmbFixture.RefusedAsync(() => b.Connection.LockAsync(hb, Lock(4, 2), ct), NtStatus.LockNotGranted, "an overlapping lock through Warden B").ConfigureAwait(false);
                await WardenSmbFixture.RefusedAsync(() => b.Connection.WriteAsync(hb, new byte[] { 1 }, 0, ct), NtStatus.FileLockConflict, "a write through Warden B into the locked range").ConfigureAwait(false);
                await b.Connection.LockAsync(hb, Lock(5, 5), ct).ConfigureAwait(false);
                Task waiting = b.Connection.LockAsync(hb, new Smb2LockElement[] { new Smb2LockElement { Offset = 0, Length = 1, Flags = Smb2LockFlags.ExclusiveLock } }, ct);
                await Task.Delay(500, ct).ConfigureAwait(false);
                Check.False(waiting.IsCompleted, "a lock that waits for Warden A's client waits");
                await a.Connection.CloseAsync(ha, false, ct).ConfigureAwait(false);
                await waiting.WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
                await b.Connection.CloseAsync(hb, false, ct).ConfigureAwait(false);

                // Many clients of both ask for one byte at once: one gets it.
                for (int round = 0; round < 10; round++)
                {
                    ha = await OpenAsync(a, SmbTestClient.ShareAll, ct).ConfigureAwait(false);
                    hb = await OpenAsync(b, SmbTestClient.ShareAll, ct).ConfigureAwait(false);
                    bool[] got = await Task.WhenAll(TryLockAsync(a, ha, ct), TryLockAsync(b, hb, ct)).ConfigureAwait(false);
                    Check.True(got[0] != got[1], "exactly one of two racing locks is granted: " + got[0] + ", " + got[1]);
                    await a.Connection.CloseAsync(ha, false, ct).ConfigureAwait(false);
                    await b.Connection.CloseAsync(hb, false, ct).ConfigureAwait(false);
                }

                // Warden A's client marks the file, Warden B's closes it last.
                hb = await OpenAsync(b, SmbTestClient.ShareAll, ct).ConfigureAwait(false);
                OpenCifsClientOpenHandle doomed = await a.OpenAsync("k", SmbTestClient.ReadWrite | 0x00010000U, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct, Smb2OplockLevel.None, Smb2CreateOptions.DeleteOnClose).ConfigureAwait(false);
                await a.Connection.CloseAsync(doomed, false, ct).ConfigureAwait(false);
                await WardenSmbFixture.RefusedAsync(() => a.OpenAsync("k", SmbTestClient.ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct), NtStatus.DeletePending, "a file marked for deletion").ConfigureAwait(false);
                Check.Equal(200, (await s.Fixture.GetAsync(s.Admin, "open", "k", ct).ConfigureAwait(false)).Status, "the file is there while Warden B's client has it open");
                await b.Connection.CloseAsync(hb, false, ct).ConfigureAwait(false);
                Check.True(await TestWait.UntilAsync(async () => (await s.Fixture.GetAsync(s.Admin, "open", "k", ct).ConfigureAwait(false)).Status == 404, ct, TimeSpan.FromSeconds(10)).ConfigureAwait(false), "the last close deletes it");
                foreach (PepperX.Warden.Server.WardenServer server in s.Fixture.Harness.Servers) Check.Equal(0, server.Smb!.State.Count, "nothing is left");
            }
        }

        private static async Task NodeClientsAsync(CancellationToken ct)
        {
            await using (WardenSmbStateSetup s = await SetupAsync(ct).ConfigureAwait(false))
            {
                PepperXServer node = s.Fixture.Harness.Nodes[^1].Server;
                await node.SmbAccounts!.CreateAsync(new SmbAccountRequest { Name = _NodeUser, Uid = 1000, Gid = 1000, Password = _NodePassword }, ct).ConfigureAwait(false);
                await node.SmbShares!.CreateAsync(new SmbShareRequest { Name = "nodeshare", ContainerName = s.BackendName, ClientNetworks = new List<string> { "127.0.0.0/8" }, Accounts = new List<string> { _NodeUser } }, ct).ConfigureAwait(false);
                await node.Smb!.RefreshAsync(ct).ConfigureAwait(false);
                await using SmbTestClient w = await s.FirstAsync(s.Editor, ct).ConfigureAwait(false);
                await using SmbTestClient n = await SmbTestClient.ConnectAsync(s.Fixture.Harness.Nodes[^1].Settings!.Smb.Port, "nodeshare", _NodeUser, _NodePassword, ct).ConfigureAwait(false);

                OpenCifsClientOpenHandle held = await OpenAsync(w, SmbTestClient.ShareNone, ct).ConfigureAwait(false);
                await RefusedOpenAsync(n, "an exclusive open through Warden refuses the node's SMB client", ct).ConfigureAwait(false);
                await w.Connection.CloseAsync(held, false, ct).ConfigureAwait(false);
                held = await OpenAsync(n, SmbTestClient.ShareNone, ct).ConfigureAwait(false);
                await RefusedOpenAsync(w, "and the other way", ct).ConfigureAwait(false);
                await n.Connection.CloseAsync(held, false, ct).ConfigureAwait(false);
                OpenCifsClientOpenHandle hw = await OpenAsync(w, SmbTestClient.ShareAll, ct).ConfigureAwait(false);
                OpenCifsClientOpenHandle hn = await OpenAsync(n, SmbTestClient.ShareAll, ct).ConfigureAwait(false);
                await w.Connection.LockAsync(hw, Lock(0, 5), ct).ConfigureAwait(false);
                await WardenSmbFixture.RefusedAsync(() => n.Connection.LockAsync(hn, Lock(4, 1), ct), NtStatus.LockNotGranted, "the node's client against Warden's lock").ConfigureAwait(false);
                await n.Connection.LockAsync(hn, Lock(5, 5), ct).ConfigureAwait(false);
                await WardenSmbFixture.RefusedAsync(() => w.Connection.LockAsync(hw, Lock(9, 1), ct), NtStatus.LockNotGranted, "Warden's client against the node's lock").ConfigureAwait(false);
                await n.Connection.CloseAsync(hn, false, ct).ConfigureAwait(false);

                // An NFS client, as the state another server sends for it.
                FileSystemApiService files = node.FileSystem!;
                string instance = "warden-nfs" + Guid.NewGuid().ToString("N");
                string token = (await files.RegisterInstanceAsync(instance, new FileStateInstanceRequest { Protocol = FileStateProtocolEnum.Nfs, Secret = new string('s', 32) }, ct).ConfigureAwait(false)).Token!;
                long id = (await files.ResolveAsync(s.BackendName, "k", false, ct).ConfigureAwait(false)).Object!.ObjectId;
                FileNfsStateRequest request = new FileNfsStateRequest
                {
                    Container = s.BackendName,
                    ObjectId = id,
                    ClientId = instance + "|c",
                    Identity = "warden:t:c",
                    OpenId = instance + "|o",
                    OpenOwner = "c",
                    LockOwner = new FileNfsLockOwner { Caller = "c", Handle = "01" }
                };
                Check.Equal(FileNfsStateOutcomeEnum.Conflict, (await NfsAsync(files, instance, token, request, FileNfsStateOperationEnum.AcquireLock, 0, 0, 2, 1, ct).ConfigureAwait(false)).Outcome, "an NFS lock over Warden's SMB lock");
                Check.Equal(FileNfsStateOutcomeEnum.Done, (await NfsAsync(files, instance, token, request, FileNfsStateOperationEnum.AcquireLock, 0, 0, 7, 1, ct).ConfigureAwait(false)).Outcome, "an NFS lock beside it");
                await WardenSmbFixture.RefusedAsync(() => w.Connection.LockAsync(hw, Lock(7, 1), ct), NtStatus.LockNotGranted, "Warden's SMB client against the NFS lock").ConfigureAwait(false);
                await WardenSmbFixture.RefusedAsync(() => w.Connection.WriteAsync(hw, new byte[] { 1 }, 7, ct), NtStatus.FileLockConflict, "and its write").ConfigureAwait(false);
                await w.Connection.CloseAsync(hw, false, ct).ConfigureAwait(false);
                Check.Equal(FileNfsStateOutcomeEnum.Done, (await NfsAsync(files, instance, token, request, FileNfsStateOperationEnum.AddOpen, 1, 2, 0, 0, ct).ConfigureAwait(false)).Outcome, "an NFS open that denies writes");
                await RefusedOpenAsync(w, "Warden's SMB writer against it", ct).ConfigureAwait(false);
            }
        }

        private static async Task KilledWardenAsync(CancellationToken ct)
        {
            await using (WardenSmbStateSetup s = await SetupAsync(ct).ConfigureAwait(false))
            {
                WardenHarness h = s.Fixture.Harness;
                await using SmbTestClient b = await s.SecondAsync(s.Editor, ct).ConfigureAwait(false);
                await using (SmbTestClient a = await s.FirstAsync(s.Admin, ct).ConfigureAwait(false))
                {
                    await OpenAsync(a, SmbTestClient.ShareNone, ct).ConfigureAwait(false);
                    await RefusedOpenAsync(b, "held through Warden A", ct).ConfigureAwait(false);
                    await h.Server.Smb!.AbortAsync().ConfigureAwait(false);
                }

                DateTime killed = DateTime.UtcNow;
                await h.Nodes[^1].Server.FileState!.RunMaintenanceAsync(ct).ConfigureAwait(false);
                await RefusedOpenAsync(b, "still held before the lease ends", ct).ConfigureAwait(false);
                await TestWait.UntilUtcAsync(killed.AddSeconds(_LeaseSeconds + 1), ct).ConfigureAwait(false);
                await h.Nodes[^1].Server.FileState!.RunMaintenanceAsync(ct).ConfigureAwait(false);
                OpenCifsClientOpenHandle open = await OpenAsync(b, SmbTestClient.ShareNone, ct).ConfigureAwait(false);
                await b.Connection.CloseAsync(open, false, ct).ConfigureAwait(false);
            }
        }

        private static async Task KilledNodeAsync(CancellationToken ct)
        {
            await using (WardenSmbStateSetup s = await SetupAsync(ct).ConfigureAwait(false))
            {
                await using SmbTestClient a = await s.FirstAsync(s.Admin, ct).ConfigureAwait(false);
                await using SmbTestClient b = await s.SecondAsync(s.Editor, ct).ConfigureAwait(false);
                OpenCifsClientOpenHandle ha = await OpenAsync(a, SmbTestClient.ShareAll, ct).ConfigureAwait(false);
                OpenCifsClientOpenHandle hb = await OpenAsync(b, SmbTestClient.ShareAll, ct).ConfigureAwait(false);
                await a.Connection.LockAsync(ha, Lock(0, 5), ct).ConfigureAwait(false);
                await s.Fixture.Harness.StopNodeAsync(0, ct).ConfigureAwait(false);

                await WardenSmbFixture.RefusedAsync(() => b.Connection.LockAsync(hb, Lock(0, 1), ct), NtStatus.LockNotGranted, "the lock outlives the node").ConfigureAwait(false);
                await a.Connection.WriteAsync(ha, new byte[] { 65 }, 0, ct).ConfigureAwait(false);
                await a.Connection.LockAsync(ha, Lock(6, 1), ct).ConfigureAwait(false);
                await WardenSmbFixture.RefusedAsync(() => b.Connection.LockAsync(hb, Lock(6, 1), ct), NtStatus.LockNotGranted, "a lock taken after it").ConfigureAwait(false);
                await a.Connection.CloseAsync(ha, false, ct).ConfigureAwait(false);
                await b.Connection.LockAsync(hb, Lock(0, 10), ct).ConfigureAwait(false);
                await b.Connection.CloseAsync(hb, false, ct).ConfigureAwait(false);
            }
        }

        private static async Task NodesDownAsync(CancellationToken ct)
        {
            await using (WardenSmbStateSetup s = await SetupAsync(ct, 1).ConfigureAwait(false))
            {
                await using SmbTestClient a = await s.FirstAsync(s.Admin, ct).ConfigureAwait(false);
                OpenCifsClientOpenHandle one = await OpenAsync(a, SmbTestClient.ShareAll, ct).ConfigureAwait(false);
                await a.Connection.LockAsync(one, Lock(0, 5), ct).ConfigureAwait(false);
                await s.Fixture.Harness.StopNodeAsync(0, ct).ConfigureAwait(false);
                await WardenSmbFixture.RefusedAsync(() => a.Connection.LockAsync(one, Lock(6, 1), ct), NtStatus.LockNotGranted, "a lock nobody can decide").ConfigureAwait(false);
                await WardenSmbFixture.RefusedAsync(() => a.Connection.ReadAsync(one, 1, 0, 0, ct), NtStatus.FileLockConflict, "a read that locks may forbid").ConfigureAwait(false);
                await a.Connection.LockAsync(one, new Smb2LockElement[] { new Smb2LockElement { Offset = 0, Length = 5, Flags = Smb2LockFlags.Unlock } }, ct).ConfigureAwait(false);
                await a.Connection.CloseAsync(one, false, ct).ConfigureAwait(false);
                Check.Equal(1, s.Fixture.Harness.Server.Smb!.State.Count, "the nodes are told later");
            }
        }

        private static async Task LeaseLostAsync(CancellationToken ct)
        {
            await using (WardenSmbStateSetup s = await SetupAsync(ct).ConfigureAwait(false))
            {
                WardenHarness h = s.Fixture.Harness;
                await using SmbTestClient a = await s.FirstAsync(s.Admin, ct).ConfigureAwait(false);
                OpenCifsClientOpenHandle held = await OpenAsync(a, SmbTestClient.ShareNone, ct).ConfigureAwait(false);
                Check.True(await WardenInstances.EndLeasesAsync(h, ct).ConfigureAwait(false) >= 2, "both Wardens are registered");

                await h.Nodes[0].Server.FileState!.RunMaintenanceAsync(ct).ConfigureAwait(false);
                // A node checks at most once a second that an instance that only reads is live.
                await Task.Delay(1200, ct).ConfigureAwait(false);
                bool refused = false;
                try
                {
                    // The node has let the open go: its handle must not write any more.
                    await a.Connection.WriteAsync(held, new byte[] { 66 }, 0, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    refused = true;
                }

                Check.True(refused, "a handle of the lost registration is refused");
                Check.True(await TestWait.UntilAsync(async () =>
                {
                    try
                    {
                        await using SmbTestClient again = await s.FirstAsync(s.Admin, ct).ConfigureAwait(false);
                        OpenCifsClientOpenHandle open = await OpenAsync(again, SmbTestClient.ShareNone, ct).ConfigureAwait(false);
                        await again.Connection.CloseAsync(open, false, ct).ConfigureAwait(false);
                        return true;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        return false;
                    }
                }, ct, TimeSpan.FromSeconds(30)).ConfigureAwait(false), "a new connection is served");
            }
        }

        private static async Task NotificationsAsync(CancellationToken ct)
        {
            await using (WardenSmbStateSetup s = await SetupAsync(ct).ConfigureAwait(false))
            {
                WardenSmbFixture f = s.Fixture;
                WardenHarness h = f.Harness;
                Tenant other = await h.TenantAsync("smb-b", ct).ConfigureAwait(false);
                CredentialSecret stranger = await h.CredentialAsync(other.Id, "admin@smb-b.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                await f.ContainerAsync(stranger, "open", ct).ConfigureAwait(false);
                await f.SmbAsync(other.Id, true, true, false, PepperX.Warden.Core.Enums.SmbEncryptionEnum.Off, ct).ConfigureAwait(false);
                await using SmbWatcher watcher = await SmbWatcher.StartAsync(f.Port, "open", String.Empty, s.Editor.Credential.AccessKey, s.Editor.SecretKey, ct).ConfigureAwait(false);
                await using SmbWatcher outside = await SmbWatcher.StartAsync(f.Port, "open", String.Empty, stranger.Credential.AccessKey, stranger.SecretKey, ct).ConfigureAwait(false);
                await using SmbTestClient b = await s.SecondAsync(s.Admin, ct).ConfigureAwait(false);
                await using SmbTestClient same = await s.FirstAsync(s.Admin, ct).ConfigureAwait(false);

                await watcher.ExpectAsync("a write over REST", () => f.PutAsync(s.Admin, "open", "rest.txt", "1", ct), ct, "Added rest.txt").ConfigureAwait(false);
                await watcher.ExpectAsync("a write in a new folder", () => f.PutAsync(s.Admin, "open", "new/a.txt", "1", ct), ct, "Added new", "Added new\\a.txt").ConfigureAwait(false);
                List<string> seen = await watcher.ExpectAsync("a second file in it", () => f.PutAsync(s.Admin, "open", "new/b.txt", "1", ct), ct, "Added new\\b.txt").ConfigureAwait(false);
                Check.False(seen.Contains("Added new"), "the folder is not new any more");
                await watcher.ExpectAsync("another connection", () => same.Share.Files.WriteAllBytesAsync("same.txt", new byte[] { 1 }, ct), ct, "Added same.txt").ConfigureAwait(false);
                await watcher.ExpectAsync("another Warden", () => b.Share.Files.WriteAllBytesAsync("far.txt", new byte[] { 1 }, ct), ct, "Added far.txt").ConfigureAwait(false);
                await watcher.ExpectAsync("a rename through it", () => b.Share.Files.RenameAsync("far.txt", "near.txt", false, ct), ct, "RenamedOldName far.txt", "RenamedNewName near.txt").ConfigureAwait(false);
                await watcher.ExpectAsync("a delete at a node", async () =>
                {
                    using HttpResponseMessage gone = await h.Http.DeleteAsync(h.Nodes[^1].BaseUrl + "/v1.0/containers/" + s.BackendName + "/object?key=near.txt", ct).ConfigureAwait(false);
                    Check.True(gone.IsSuccessStatusCode, "the node deletes: " + (int)gone.StatusCode);
                }, ct, "Removed near.txt").ConfigureAwait(false);
                Check.Equal(0, outside.Snapshot().Count, "a client of another tenant, on a share of the same name, hears nothing: " + String.Join(", ", outside.Snapshot()));

                // Without the right to read, a watch that is still there tells nothing.
                await f.ManageAsync(HttpMethod.Put, "/v1.0/tenants/" + s.Tenant.Id + "/credentials/" + s.Editor.Credential.Id, "{\"active\":false}", 200, ct).ConfigureAwait(false);
                await Task.Delay(2000, ct).ConfigureAwait(false);
                int before = watcher.Snapshot().Count;
                await f.PutAsync(s.Admin, "open", "secret.txt", "1", ct).ConfigureAwait(false);
                await Task.Delay(1500, ct).ConfigureAwait(false);
                Check.Equal(before, watcher.Snapshot().Count, "a disabled credential hears nothing");
            }
        }

        private static async Task RecordedOnceAsync(CancellationToken ct)
        {
            await using (WardenSmbStateSetup s = await SetupAsync(ct).ConfigureAwait(false))
            {
                WardenHarness h = s.Fixture.Harness;
                CredentialSecret viewer = await h.CredentialAsync(s.Tenant.Id, "viewer@smb-a.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                using (WardenMetricCapture warden = new WardenMetricCapture())
                using (TelemetryCapture node = new TelemetryCapture())
                await using (SmbTestClient a = await s.FirstAsync(s.Editor, ct).ConfigureAwait(false))
                await using (SmbTestClient b = await s.SecondAsync(s.Admin, ct).ConfigureAwait(false))
                await using (SmbTestClient v = await s.FirstAsync(viewer, ct).ConfigureAwait(false))
                {
                    OpenCifsClientOpenHandle ha = await OpenAsync(a, SmbTestClient.ShareAll, ct).ConfigureAwait(false);
                    OpenCifsClientOpenHandle hb = await OpenAsync(b, SmbTestClient.ShareAll, ct).ConfigureAwait(false);
                    await a.Connection.LockAsync(ha, Lock(0, 5), ct).ConfigureAwait(false);
                    await b.Connection.LockAsync(hb, Lock(5, 1), ct).ConfigureAwait(false);
                    CheckLocks(warden, node, 2, "after two locks");
                    await h.Nodes[^1].Server.FileState!.PublishStatisticsAsync(ct).ConfigureAwait(false);
                    Check.Equal(2.0, node.Observe("pepperx.files.opens", "pepperx.protocol", "smb"), "two opens");
                    Check.Equal(2.0, node.Observe("pepperx.files.locks", "pepperx.protocol", "smb"), "two locks");

                    await a.Connection.LockAsync(ha, new Smb2LockElement[] { new Smb2LockElement { Offset = 0, Length = 5, Flags = Smb2LockFlags.Unlock } }, ct).ConfigureAwait(false);
                    CheckLocks(warden, node, 3, "an unlock counts too");
                    await b.Connection.CloseAsync(hb, false, ct).ConfigureAwait(false);
                    CheckLocks(warden, node, 3, "a lock that goes with its open does not");

                    OpenCifsClientOpenHandle hv = await v.OpenAsync("k", _ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
                    await WardenSmbFixture.RefusedAsync(() => v.Connection.LockAsync(hv, Lock(0, 1), ct), NtStatus.InvalidParameter, "a viewer's lock").ConfigureAwait(false);
                    Check.Equal(1L, warden.Sum(WardenTelemetry.FileOperationDurationSeconds, "protocol=smb", "operation=LOCK", "outcome=denied"), "a refusal is Warden's");
                    CheckLocks(warden, node, 3, "and does not reach a node");
                    await a.Connection.CloseAsync(ha, false, ct).ConfigureAwait(false);
                    await h.Nodes[0].Server.FileState!.PublishStatisticsAsync(ct).ConfigureAwait(false);
                    Check.Equal(0.0, node.Observe("pepperx.files.opens", "pepperx.protocol", "smb"), "no open is left");
                    Check.Equal(0.0, node.Observe("pepperx.files.locks", "pepperx.protocol", "smb"), "no lock is left");
                    Check.Equal(warden.Sum(WardenTelemetry.RequestsTotal, "protocol=smb"), warden.Sum(WardenTelemetry.FileOperationDurationSeconds, "protocol=smb"), "each request has one duration");
                }
            }
        }

        private static void CheckLocks(WardenMetricCapture warden, TelemetryCapture node, int expected, string when)
        {
            Check.Equal((long)expected, warden.Sum(WardenTelemetry.FileOperationDurationSeconds, "protocol=smb", "operation=LOCK", "outcome=success"), "at Warden, " + when);
            Check.Equal(expected, node.Of("pepperx.files.operation.duration").FindAll(m => m.Matches("pepperx.protocol", "smb", "pepperx.operation", "LOCK", "pepperx.status", "ok")).Count, "at the node, " + when);
        }

        private static async Task<FileNfsStateResult> NfsAsync(FileSystemApiService files, string instance, string token, FileNfsStateRequest request, FileNfsStateOperationEnum operation, int access, int deny, ulong offset, ulong length, CancellationToken ct)
        {
            request.Operation = operation;
            request.Access = access;
            request.Deny = deny;
            request.Ranges = new List<FileStateRange> { new FileStateRange { Offset = offset, Length = length, Exclusive = true } };
            request.Sequence++;
            return await files.NfsStateAsync(instance, request, token, ct).ConfigureAwait(false);
        }

        private static async Task<bool> TryLockAsync(SmbTestClient client, OpenCifsClientOpenHandle handle, CancellationToken ct)
        {
            try
            {
                await client.Connection.LockAsync(handle, Lock(0, 1), ct).ConfigureAwait(false);
                return true;
            }
            catch (OpenCifsClientException)
            {
                return false;
            }
        }

        private static Task<OpenCifsClientOpenHandle> OpenAsync(SmbTestClient client, uint share, CancellationToken ct)
        {
            return client.OpenAsync("k", SmbTestClient.ReadWrite, share, Smb2CreateDisposition.Open, ct);
        }

        private static Task RefusedOpenAsync(SmbTestClient client, string what, CancellationToken ct)
        {
            return WardenSmbFixture.RefusedAsync(() => OpenAsync(client, SmbTestClient.ShareAll, ct), NtStatus.SharingViolation, what);
        }

        private static Smb2LockElement[] Lock(ulong offset, ulong length)
        {
            return new Smb2LockElement[] { new Smb2LockElement { Offset = offset, Length = length, Flags = Smb2LockFlags.ExclusiveLock | Smb2LockFlags.FailImmediately } };
        }
    }
}
