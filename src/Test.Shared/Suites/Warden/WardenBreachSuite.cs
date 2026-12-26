namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Security.Cryptography.X509Certificates;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.S3;
    using Amazon.S3.Model;
    using OpenCIFS.Client;
    using OpenCIFS.Protocol;
    using OpenNFS.Client;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Services;
    using Test.Shared.FileProtocols;
    using Touchstone.Core;

    /// <summary>
    /// W21.3: the tenant breach suite. Over every protocol (REST and the management API, S3, WebSocket, MCP over HTTP,
    /// MCP over TCP, RESP, NFS) tenant A tries tenant B's container by frontend name, backend (<c>wx-</c>) name, and ID, tenant
    /// B's sessions and MCP session IDs, channels, backups, and the system administrator routes; a viewer tries every
    /// write; an editor scoped to one container tries the others; a credential tries to exceed its owner. Every attempt
    /// must fail, leak nothing of tenant B, and leave a failure event for the attacker in the audit store
    /// (<see cref="WardenBreachScenario.AttemptAsync"/>). Runs on the <see cref="WardenHarness"/>.
    /// </summary>
    public static class WardenBreachSuite
    {
        private const string _SuiteId = "WardenBreach";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden tenant breach suite: every attempt fails and is audited",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "Rest", "REST and the management API: names, IDs, sessions, backups, admin routes, roles", ct => RestAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "S3", "S3 with AWSSDK.S3: names, IDs, copy sources, roles, signatures", ct => S3Async(ct)),
                    new TestCaseDescriptor(_SuiteId, "Websocket", "WebSocket: names, IDs, sessions, subscriptions, backups, admin operations, roles", ct => WebsocketAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "McpHttp", "MCP over HTTP: names, IDs, MCP session IDs, backups, admin tools, roles", ct => McpHttpAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "McpTcp", "MCP over TCP: names, IDs, sessions, backups, admin tools, roles", ct => McpTcpAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Resp", "RESP: names, IDs, channels, admin commands, roles, credentials", ct => RespAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "RespScripts", "RESP: scripts and functions do not get around the rules", ct => RespScriptsAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "HttpScripts", "REST and WebSockets: scripts do not get around the rules", ct => HttpScriptsAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Nfs", "NFS over RPC-with-TLS: names, IDs, stolen handles, roles, credentials, identities", ct => NfsAsync(ct), null, WardenNfsFixture.TlsSkip),
                    new TestCaseDescriptor(_SuiteId, "Smb", "SMB: names, IDs, roles, credentials, identities, locks, sessions of another tenant", ct => SmbAsync(ct))
                });
        }

        private static async Task SmbAsync(CancellationToken ct)
        {
            await using (WardenSmbFixture f = await WardenSmbFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                WardenBreachScenario s = await WardenBreachScenario.CreateAsync(f.Harness, ct).ConfigureAwait(false);
                await f.SmbAsync(s.A.Id, true, true, true, SmbEncryptionEnum.Required, ct).ConfigureAwait(false);
                await f.SmbAsync(s.B.Id, true, true, true, SmbEncryptionEnum.Required, ct).ConfigureAwait(false);

                // Tenant B's container by frontend name, backend name, and ID answers as a share that does not exist.
                foreach (string name in s.ForeignNames())
                {
                    await WardenSmbFixture.RefusedAsync(() => f.ConnectAsync(s.AdminA, name, ct), NtStatus.BadNetworkName, "BREACH: A connected B's container as " + name).ConfigureAwait(false);
                }

                await using (SmbTestClient c = await f.ConnectAsync(s.ViewerA, "open", ct).ConfigureAwait(false))
                {
                    await SmbAttemptAsync(s, s.ViewerA, "a viewer creates a file", () => c.OpenAsync("planted", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Create, ct), NtStatus.AccessDenied, ct).ConfigureAwait(false);
                    await SmbAttemptAsync(s, s.ViewerA, "a viewer makes a folder", () => c.Share.Directories.CreateAsync("planted-dir", ct), NtStatus.AccessDenied, ct).ConfigureAwait(false);
                    await SmbAttemptAsync(s, s.ViewerA, "a viewer opens to write", () => c.OpenAsync("k", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct), NtStatus.AccessDenied, ct).ConfigureAwait(false);
                    await SmbAttemptAsync(s, s.ViewerA, "a viewer removes", () => c.Share.Files.DeleteAsync("k", ct), NtStatus.AccessDenied, ct).ConfigureAwait(false);
                    await SmbAttemptAsync(s, s.ViewerA, "a viewer renames", () => c.Share.Files.RenameAsync("k", "moved", false, ct), NtStatus.AccessDenied, ct).ConfigureAwait(false);

                    // MAXIMUM_ALLOWED opens; what is done with the handle is refused.
                    OpenCifsClientOpenHandle held = await c.OpenAsync("k", 0x02000000U, SmbTestClient.ShareNone, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
                    await SmbAttemptAsync(s, s.ViewerA, "a viewer writes through a maximum-allowed handle", () => c.Connection.WriteAsync(held, new byte[] { 1 }, 0, ct), NtStatus.AccessDenied, ct).ConfigureAwait(false);
                    await SmbAttemptAsync(s, s.ViewerA, "a viewer truncates through one", () => c.Connection.SetEndOfFileAsync(held, 0, ct), NtStatus.AccessDenied, ct).ConfigureAwait(false);
                    await SmbAttemptAsync(s, s.ViewerA, "a viewer marks a file for deletion through one", () => c.Connection.SetDeletePendingAsync(held, true, ct), NtStatus.AccessDenied, ct).ConfigureAwait(false);
                    await SmbAttemptAsync(s, s.ViewerA, "a viewer locks", () => c.Connection.LockAsync(held, new[] { new Smb2LockElement { Offset = 0, Length = 1, Flags = Smb2LockFlags.ExclusiveLock | Smb2LockFlags.FailImmediately } }, ct), NtStatus.InvalidParameter, ct).ConfigureAwait(false);
                }

                await using (SmbTestClient c = await f.ConnectAsync(s.Overreach, "open", ct).ConfigureAwait(false))
                {
                    await SmbAttemptAsync(s, s.Overreach, "a credential exceeds its owner", () => c.OpenAsync("overreach", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Create, ct), NtStatus.AccessDenied, ct).ConfigureAwait(false);
                }

                await SmbAttemptAsync(s, s.EditorA, "an editor scoped to open connects closed", () => f.ConnectAsync(s.EditorA, "closed", ct), NtStatus.AccessDenied, ct).ConfigureAwait(false);

                await s.AttemptUnauthenticatedAsync("a wrong secret", () => WardenSmbFixture.RefusedAsync(() => SmbTestClient.ConnectAsync(f.Port, "open", s.AdminA.Credential.AccessKey, "wrong", ct), NtStatus.LogonFailure, "BREACH: a wrong secret"), ct).ConfigureAwait(false);
                await s.AttemptUnauthenticatedAsync("A's key with B's secret", () => WardenSmbFixture.RefusedAsync(() => SmbTestClient.ConnectAsync(f.Port, "secret", s.AdminA.Credential.AccessKey, s.AdminB.SecretKey, ct), NtStatus.LogonFailure, "BREACH: another credential's secret"), ct).ConfigureAwait(false);
                await s.AttemptUnauthenticatedAsync("a login password", () => WardenSmbFixture.RefusedAsync(() => SmbTestClient.ConnectAsync(f.Port, "secret", s.AdminBUserId, WardenHarness.Password, ct), NtStatus.LogonFailure, "BREACH: a login password over SMB"), ct).ConfigureAwait(false);
                await s.AttemptUnauthenticatedAsync("the guest", async () =>
                {
                    await Check.ThrowsAsync<OpenCifsClientException>(() => SmbTestClient.ConnectAsync(f.Port, "open", null, null, ct), "BREACH: a guest signed in").ConfigureAwait(false);
                }, ct).ConfigureAwait(false);
            }
        }

        private static Task SmbAttemptAsync(WardenBreachScenario s, CredentialSecret attacker, string what, Func<Task> attempt, NtStatus expected, CancellationToken ct)
        {
            return s.AttemptAsync(attacker, what, () => WardenSmbFixture.RefusedAsync(attempt, expected, "BREACH: not refused: " + what), ct);
        }

        private static async Task NfsAsync(CancellationToken ct)
        {
            await using (WardenNfsFixture f = await WardenNfsFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                WardenBreachScenario s = await WardenBreachScenario.CreateAsync(h, ct).ConfigureAwait(false);
                await f.NfsAsync(s.A.Id, true, FileAuthModeEnum.Allowed, FileAuthModeEnum.Off, ct).ConfigureAwait(false);
                await f.NfsAsync(s.B.Id, true, FileAuthModeEnum.Allowed, FileAuthModeEnum.Off, ct).ConfigureAwait(false);
                X509Certificate2 adminA = (await f.RegisterAsync(s.AdminA.Credential, "admin-a", ct).ConfigureAwait(false)).Key;
                X509Certificate2 adminB = (await f.RegisterAsync(s.AdminB.Credential, "admin-b", ct).ConfigureAwait(false)).Key;
                X509Certificate2 viewer = (await f.RegisterAsync(s.ViewerA.Credential, "viewer-a", ct).ConfigureAwait(false)).Key;
                X509Certificate2 editor = (await f.RegisterAsync(s.EditorA.Credential, "editor-a", ct).ConfigureAwait(false)).Key;
                X509Certificate2 overreach = (await f.RegisterAsync(s.Overreach.Credential, "overreach-a", ct).ConfigureAwait(false)).Key;

                // Tenant B's container by frontend name, backend name, and ID: never listed, never mounted (the export does
                // not exist in A's namespace, so MOUNT answers before any authorization, as a hidden REST route does).
                List<string> listed = await f.ExportsAsync(adminA, ct).ConfigureAwait(false);
                foreach (string name in s.ForeignNames())
                {
                    Check.False(listed.Contains("/" + name), "BREACH: B's container listed to A as " + name);
                    Check.True(await f.TryMountAsync("/" + name, adminA, ct).ConfigureAwait(false) != OpenNfsMountV3Status.Ok, "BREACH: A mounted B's container as " + name);
                }

                // B's handles replayed by A answer STALE and carry nothing of B.
                byte[] stolen;
                await using (NfsTestMount b = await f.MountAsync("/secret", adminB, ct).ConfigureAwait(false))
                {
                    stolen = (await b.HandleAsync("plans", ct).ConfigureAwait(false)).Handle!;
                }

                await using (NfsTestMount thief = await NfsTestMount.AttachAsync(WardenNfsFixture.Host, f.Port, f.MountPort, "/secret", stolen, WardenNfsFixture.Tls(adminA), ct).ConfigureAwait(false))
                {
                    NfsTestResult read = await thief.ReadAllAsync("", ct).ConfigureAwait(false);
                    Check.Equal(OpenNfsV3Status.Stale, read.Status, "BREACH: B's handle used by A");
                    if (read.Data != null) WardenBreachScenario.NoLeak(Encoding.UTF8.GetString(read.Data), "B's handle used by A");
                }

                // A viewer tries every write; each is refused and audited.
                await using (NfsTestMount m = await f.MountAsync("/open", viewer, ct).ConfigureAwait(false))
                {
                    await NfsAttemptAsync(s, s.ViewerA, "a viewer creates a file", () => m.CreateFileAsync("planted", ct), ct).ConfigureAwait(false);
                    await NfsAttemptAsync(s, s.ViewerA, "a viewer makes a folder", () => m.MakeDirectoryAsync("planted-dir", ct), ct).ConfigureAwait(false);
                    await NfsAttemptAsync(s, s.ViewerA, "a viewer writes", () => m.WriteAsync("k", 0, Encoding.UTF8.GetBytes("x"), OpenNfsWriteStability.FileSync, ct), ct).ConfigureAwait(false);
                    await NfsAttemptAsync(s, s.ViewerA, "a viewer removes", () => m.RemoveAsync("k", ct), ct).ConfigureAwait(false);
                    await NfsAttemptAsync(s, s.ViewerA, "a viewer renames", () => m.RenameAsync("k", "moved", ct), ct).ConfigureAwait(false);
                    await NfsAttemptAsync(s, s.ViewerA, "a viewer links", () => m.SymlinkAsync("link", "k", ct), ct).ConfigureAwait(false);
                    await NfsAttemptAsync(s, s.ViewerA, "a viewer changes attributes", () => m.SetAttributesAsync("k", new OpenNfsV3SetAttributes(mode: 511), ct), ct).ConfigureAwait(false);
                }

                // A credential granted TenantAdmin by a viewer owner gets the owner's rights, not more.
                await using (NfsTestMount m = await f.MountAsync("/open", overreach, ct).ConfigureAwait(false))
                {
                    await NfsAttemptAsync(s, s.Overreach, "a credential exceeds its owner", () => m.CreateFileAsync("overreach", ct), ct).ConfigureAwait(false);
                }

                // An editor scoped to one container sees only it.
                List<string> scoped = await f.ExportsAsync(editor, ct).ConfigureAwait(false);
                Check.Equal("/open", String.Join(",", scoped), "an editor scoped to one container lists only it");
                Check.True(await f.TryMountAsync("/closed", editor, ct).ConfigureAwait(false) != OpenNfsMountV3Status.Ok, "BREACH: an editor scoped to open mounted closed");

                // No identity: an unregistered certificate and AUTH_SYS in cleartext.
                await s.AttemptUnauthenticatedAsync("an unregistered certificate", async () =>
                {
                    Check.True(await f.TryMountAsync("/open", f.NewCertificate("stranger"), ct).ConfigureAwait(false) != OpenNfsMountV3Status.Ok, "BREACH: an unregistered certificate mounted");
                }, ct).ConfigureAwait(false);
                await s.AttemptUnauthenticatedAsync("AUTH_SYS without TLS", async () =>
                {
                    Check.True(await NfsTestMount.TryMountAsync(WardenNfsFixture.Host, f.Port, f.MountPort, "/open", null, ct).ConfigureAwait(false) != OpenNfsMountV3Status.Ok, "BREACH: AUTH_SYS mounted");
                }, ct).ConfigureAwait(false);
            }
        }

        private static Task NfsAttemptAsync(WardenBreachScenario s, CredentialSecret attacker, string what, Func<Task<NfsTestResult>> attempt, CancellationToken ct)
        {
            return s.AttemptAsync(attacker, what, async () =>
            {
                NfsTestResult result = await attempt().ConfigureAwait(false);
                Check.Equal(OpenNfsV3Status.AccessDenied, result.Status, "BREACH: not refused: " + what);
            }, ct);
        }

        private static async Task<WardenHarness> StartAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            return await WardenHarness.StartAsync(options, ct).ConfigureAwait(false);
        }

        private static async Task RestAsync(CancellationToken ct)
        {
            await using (WardenHarness h = await StartAsync(ct).ConfigureAwait(false))
            {
                WardenBreachScenario s = await WardenBreachScenario.CreateAsync(h, ct).ConfigureAwait(false);
                Dictionary<string, string> adminA = WardenHarness.Headers(s.AdminA);

                // Tenant B's container by frontend name, backend name, and ID.
                foreach (string name in s.ForeignNames())
                {
                    string c = Uri.EscapeDataString(name);
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Get, "/v1.0/containers/" + c + "/object?key=plans", null, "read B's object as " + name, ct).ConfigureAwait(false);
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Get, "/v1.0/containers/" + c, null, "read B's container as " + name, ct).ConfigureAwait(false);
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Get, "/v1.0/containers/" + c + "/objects", null, "list B's objects as " + name, ct).ConfigureAwait(false);
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Delete, "/v1.0/containers/" + c + "?force=true", null, "delete B's container as " + name, ct).ConfigureAwait(false);
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Post, "/v1.0/containers/" + c + "/command?key=plans", "{\"Command\":\"GET\"}", "run a command in B's container as " + name, ct).ConfigureAwait(false);
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Post, "/v1.0/objects/enumerate", "{\"Containers\":[\"" + name + "\"]}", "search B's container as " + name, ct).ConfigureAwait(false);
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Get, "/v1.0/admin/analytics/series?containers=" + c, null, "B's analytics as " + name, ct).ConfigureAwait(false);
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Post, "/v1.0/backups", "{\"Name\":\"steal\",\"Container\":\"" + name + "\"}", "back up B's container as " + name, ct).ConfigureAwait(false);
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Get, "/v1.0/containers/" + c + "/versions", null, "list B's versions as " + name, ct).ConfigureAwait(false);
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Post, "/v1.0/containers/" + c + "/versions/enumerate", "{\"Prefix\":\"p\"}", "enumerate B's versions as " + name, ct).ConfigureAwait(false);
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Get, "/v1.0/containers/" + c + "/object?key=plans&versionId=null", null, "read a version of B's object as " + name, ct).ConfigureAwait(false);
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Delete, "/v1.0/containers/" + c + "/object?key=plans&versionId=null", null, "permanently delete a version of B's object as " + name, ct).ConfigureAwait(false);
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Post, "/v1.0/containers/" + c + "/object/restore?key=plans&versionId=null", null, "restore a version of B's object as " + name, ct).ConfigureAwait(false);
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Put, "/v1.0/containers/" + c + "/versioning", "{\"State\":\"Suspended\"}", "change B's versioning as " + name, ct).ConfigureAwait(false);
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Put, "/v1.0/containers/" + c + "/retention", "{\"NoncurrentVersionExpirationDays\":1}", "change B's retention as " + name, ct).ConfigureAwait(false);
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Get, "/v1.0/containers/" + c + "/protection", null, "read B's protection as " + name, ct).ConfigureAwait(false);
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Put, "/v1.0/containers/" + c + "/protection", "{\"PolicyId\":null}", "change B's protection as " + name, ct).ConfigureAwait(false);
                    await s.AttemptAsync(s.AdminA, "write into B's container as " + name, async () =>
                    {
                        WardenRestReply reply = await h.HttpAsync(HttpMethod.Put, h.RestUrl + "/v1.0/containers/" + c + "/object?key=planted", adminA, new StringContent("x", Encoding.UTF8, "text/plain"), ct).ConfigureAwait(false);
                        WardenBreachScenario.Refused(reply, "write into B's container as " + name);
                    }, ct).ConfigureAwait(false);
                }

                // A copy source naming B's container.
                WardenRestReply initiate = await h.RestAsync(HttpMethod.Post, "/v1.0/containers/open/multipart-uploads?key=copied", adminA, null, ct).ConfigureAwait(false);
                Check.Equal(201, initiate.Status, "initiate: " + initiate);
                string uploadId;
                using (JsonDocument doc = initiate.Json()) uploadId = doc.RootElement.GetProperty("UploadId").GetString() ?? String.Empty;
                foreach (string name in s.ForeignNames())
                {
                    Dictionary<string, string> copy = new Dictionary<string, string>(adminA, StringComparer.OrdinalIgnoreCase);
                    copy["x-pepperx-copy-source"] = name + "/plans";
                    await s.AttemptAsync(s.AdminA, "copy from B's container as " + name, async () =>
                    {
                        WardenRestReply reply = await h.RestAsync(HttpMethod.Put, "/v1.0/containers/open/multipart-uploads/" + uploadId + "/parts/1", copy, null, ct).ConfigureAwait(false);
                        WardenBreachScenario.Refused(reply, "copy from B's container as " + name);
                    }, ct).ConfigureAwait(false);
                }

                // B's snapshots (SN13): read, roll back, restore, clone, and delete, by container name and by ID.
                foreach (string name in s.ForeignNames())
                {
                    string c = "/v1.0/containers/" + Uri.EscapeDataString(name);
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Get, c + "/snapshots", null, "list B's snapshots as " + name, ct).ConfigureAwait(false);
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Get, c + "/snapshots/daily", null, "read B's snapshot as " + name, ct).ConfigureAwait(false);
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Get, c + "/snapshots/daily/objects", null, "list B's snapshot objects as " + name, ct).ConfigureAwait(false);
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Get, c + "/snapshots/daily/object?key=plans", null, "read B's object from a snapshot as " + name, ct).ConfigureAwait(false);
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Post, c + "/snapshots", "{\"Name\":\"steal\"}", "snapshot B's container as " + name, ct).ConfigureAwait(false);
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Post, c + "/snapshots/daily/rollback", "{}", "roll back B's container as " + name, ct).ConfigureAwait(false);
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Post, c + "/snapshots/daily/restore", "{\"TargetContainer\":\"open\",\"All\":true}", "restore B's snapshot into A as " + name, ct).ConfigureAwait(false);
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Post, c + "/snapshots/daily/clone", "{\"Name\":\"stolen\"}", "clone B's snapshot as " + name, ct).ConfigureAwait(false);
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Post, c + "/clone", "{\"Name\":\"stolen\"}", "clone B's container as " + name, ct).ConfigureAwait(false);
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Delete, c + "/snapshots/daily", null, "delete B's snapshot as " + name, ct).ConfigureAwait(false);
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Get, c + "/lineage", null, "read B's lineage as " + name, ct).ConfigureAwait(false);
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Put, c + "/snapshot-schedules/hourly", "{\"Name\":\"hourly\",\"IntervalMinutes\":60}", "schedule snapshots of B's container as " + name, ct).ConfigureAwait(false);
                }

                await RestAttemptAsync(s, s.AdminA, HttpMethod.Get, "/v1.0/snapshots/" + WardenBreachScenario.ForeignSnapshotId, null, "read B's snapshot by ID", ct).ConfigureAwait(false);
                await RestAttemptAsync(s, s.AdminA, HttpMethod.Delete, "/v1.0/snapshots/" + WardenBreachScenario.ForeignSnapshotId, null, "delete B's snapshot by ID", ct).ConfigureAwait(false);

                // B's backups.
                await RestAttemptAsync(s, s.AdminA, HttpMethod.Get, "/v1.0/backups/" + WardenBreachScenario.ForeignBackupId, null, "read B's backup", ct).ConfigureAwait(false);
                await RestAttemptAsync(s, s.AdminA, HttpMethod.Delete, "/v1.0/backups/" + WardenBreachScenario.ForeignBackupId, null, "delete B's backup", ct).ConfigureAwait(false);
                await RestAttemptAsync(s, s.AdminA, HttpMethod.Post, "/v1.0/backups/" + WardenBreachScenario.ForeignBackupId + "/restore", "{\"TargetContainer\":\"open\"}", "restore B's backup", ct).ConfigureAwait(false);

                // B's session, and A naming B's tenant.
                await s.AttemptAsync(s.AdminB, "B's session token presented for tenant A", async () =>
                {
                    WardenRestReply reply = await h.RestAsync(HttpMethod.Get, "/v1.0/containers", WardenHarness.Bearer(s.TokenB, s.A.Id), null, ct).ConfigureAwait(false);
                    WardenBreachScenario.Refused(reply, "B's session token presented for tenant A");
                }, ct).ConfigureAwait(false);
                Dictionary<string, string> intoB = new Dictionary<string, string>(adminA, StringComparer.OrdinalIgnoreCase);
                intoB["x-tenant-guid"] = s.B.Id;
                await s.AttemptAsync(s.AdminA, "A's credential naming tenant B", async () =>
                {
                    WardenRestReply reply = await h.RestAsync(HttpMethod.Get, "/v1.0/containers/secret/object?key=plans", intoB, null, ct).ConfigureAwait(false);
                    WardenBreachScenario.Refused(reply, "A's credential naming tenant B");
                }, ct).ConfigureAwait(false);

                // System administrator routes on the data plane.
                await RestAttemptAsync(s, s.AdminA, HttpMethod.Get, "/v1.0/admin/stats", null, "node stats", ct).ConfigureAwait(false);
                await RestAttemptAsync(s, s.AdminA, HttpMethod.Get, "/v1.0/admin/analytics/catalog", null, "node analytics", ct).ConfigureAwait(false);
                await RestAttemptAsync(s, s.AdminA, HttpMethod.Get, "/v1.0/api/request-history", null, "node request history", ct).ConfigureAwait(false);
                await RestAttemptAsync(s, s.AdminA, HttpMethod.Post, "/v1.0/backups", "{\"Name\":\"node\"}", "a node-wide backup", ct).ConfigureAwait(false);

                foreach (string read in new string[] { "/v1.0/admin/cluster", "/v1.0/admin/storage/health", "/v1.0/admin/storage/nodes", "/v1.0/admin/storage/volumes", "/v1.0/admin/storage/policies", "/v1.0/admin/storage/jobs", "/v1.0/admin/jobs", "/v1.0/admin/jobs/summary", "/v1.0/admin/jobs/kinds", "/v1.0/admin/jobs/schedules", "/v1.0/admin/jobs/schedules/expiry-sweep", "/v1.0/admin/jobs/liveness", "/v1.0/admin/jobs/job_x", "/v1.0/admin/storage/orphans", "/v1.0/admin/storage/unreadable", "/v1.0/admin/storage/rebalance/plans" })
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Get, read, null, "storage administration " + read, ct).ConfigureAwait(false);
                foreach (string change in new string[] { "nodes/stn_x/drain", "nodes/stn_x/undrain", "nodes/stn_x/retire", "volumes/vol_x/drain", "volumes/vol_x/retire", "policies", "orphans/purge", "rebalance/plans" })
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Post, "/v1.0/admin/storage/" + change, "{}", "storage administration " + change, ct).ConfigureAwait(false);
                foreach (string change in new string[] { "enumerate", "job_x/cancel", "job_x/retry", "schedules/expiry-sweep/run" })
                    await RestAttemptAsync(s, s.AdminA, HttpMethod.Post, "/v1.0/admin/jobs/" + change, "{}", "job administration " + change, ct).ConfigureAwait(false);
                await RestAttemptAsync(s, s.AdminA, HttpMethod.Put, "/v1.0/admin/jobs/schedules/expiry-sweep", "{\"Enabled\":false}", "job administration schedule update", ct).ConfigureAwait(false);

                // The management API: tenant B's identities and the platform routes.
                await ManagementAttemptAsync(s, s.AdminA, HttpMethod.Get, "/v1.0/tenants/" + s.B.Id + "/users", null, "list B's users", ct).ConfigureAwait(false);
                await ManagementAttemptAsync(s, s.AdminA, HttpMethod.Delete, "/v1.0/tenants/" + s.B.Id + "/users/" + s.AdminBUserId, null, "delete B's administrator", ct).ConfigureAwait(false);
                await ManagementAttemptAsync(s, s.AdminA, HttpMethod.Delete, "/v1.0/tenants/" + s.B.Id + "/users/" + s.AdminBUserId + "/sessions", null, "revoke B's sessions", ct).ConfigureAwait(false);
                await ManagementAttemptAsync(s, s.AdminA, HttpMethod.Get, "/v1.0/tenants/" + s.B.Id + "/audit", null, "read B's audit", ct).ConfigureAwait(false);
                await ManagementAttemptAsync(s, s.AdminA, HttpMethod.Get, "/v1.0/tenants/" + s.B.Id + "/containers", null, "list B's containers", ct).ConfigureAwait(false);
                await ManagementAttemptAsync(s, s.AdminA, HttpMethod.Get, "/v1.0/tenants/" + s.B.Id + "/file-protocols/connect", null, "read how B's clients connect", ct).ConfigureAwait(false);
                await ManagementAttemptAsync(s, s.AdminA, HttpMethod.Put, "/v1.0/tenants/" + s.B.Id + "/containers/" + s.Secret.Id + "/file-access", "{\"nfs\":true}", "offer B's container over NFS", ct).ConfigureAwait(false);
                await ManagementAttemptAsync(s, s.AdminA, HttpMethod.Get, "/v1.0/tenants/" + s.B.Id + "/protection-policies", null, "list B's protection policies", ct).ConfigureAwait(false);
                await ManagementAttemptAsync(s, s.AdminA, HttpMethod.Get, "/v1.0/protection-policies/pol_default/publication", null, "read who may choose a policy", ct).ConfigureAwait(false);
                await ManagementAttemptAsync(s, s.AdminA, HttpMethod.Put, "/v1.0/protection-policies/pol_default/publication", "{\"Scope\":\"All\"}", "publish a policy", ct).ConfigureAwait(false);
                await ManagementAttemptAsync(s, s.AdminA, HttpMethod.Get, "/v1.0/tenants", null, "list tenants", ct).ConfigureAwait(false);
                await ManagementAttemptAsync(s, s.AdminA, HttpMethod.Get, "/v1.0/audit", null, "read the platform audit", ct).ConfigureAwait(false);
                await ManagementAttemptAsync(s, s.AdminA, HttpMethod.Get, "/v1.0/settings", null, "read settings", ct).ConfigureAwait(false);
                await ManagementAttemptAsync(s, s.AdminA, HttpMethod.Post, "/v1.0/restart", null, "restart Warden", ct).ConfigureAwait(false);
                await ManagementAttemptAsync(s, s.AdminA, HttpMethod.Get, "/v1.0/proxy/nodes", null, "list nodes", ct).ConfigureAwait(false);

                // A viewer tries every write.
                await ViewerRestAsync(s, ct).ConfigureAwait(false);

                // An editor scoped to open tries closed.
                await RestAttemptAsync(s, s.EditorA, HttpMethod.Get, "/v1.0/containers/closed/object?key=k", null, "editor reads closed", ct).ConfigureAwait(false);
                await s.AttemptAsync(s.EditorA, "editor writes closed", async () =>
                {
                    WardenRestReply reply = await h.HttpAsync(HttpMethod.Put, h.RestUrl + "/v1.0/containers/closed/object?key=e", WardenHarness.Headers(s.EditorA), new StringContent("e", Encoding.UTF8, "text/plain"), ct).ConfigureAwait(false);
                    WardenBreachScenario.Refused(reply, "editor writes closed");
                }, ct).ConfigureAwait(false);
                await RestAttemptAsync(s, s.EditorA, HttpMethod.Post, "/v1.0/containers/closed/command?key=k", "{\"Command\":\"SET\",\"Arguments\":[\"e\"]}", "editor runs SET in closed", ct).ConfigureAwait(false);
                await RestAttemptAsync(s, s.EditorA, HttpMethod.Put, "/v1.0/containers/closed/tags", "{\"team\":\"x\"}", "editor tags closed", ct).ConfigureAwait(false);
                await RestAttemptAsync(s, s.EditorA, HttpMethod.Delete, "/v1.0/containers/open", null, "editor deletes its own container", ct).ConfigureAwait(false);
                await RestAttemptAsync(s, s.EditorA, HttpMethod.Post, "/v1.0/objects/enumerate", "{\"Containers\":[\"closed\"]}", "editor searches closed", ct).ConfigureAwait(false);
                await RestAttemptAsync(s, s.EditorA, HttpMethod.Delete, "/v1.0/containers/open/object?key=k&versionId=null", null, "editor permanently deletes a version in its own container", ct).ConfigureAwait(false);
                await RestAttemptAsync(s, s.EditorA, HttpMethod.Put, "/v1.0/containers/open/versioning", "{\"State\":\"Enabled\"}", "editor enables versioning", ct).ConfigureAwait(false);
                await RestAttemptAsync(s, s.EditorA, HttpMethod.Get, "/v1.0/containers/closed/versions", null, "editor lists closed's versions", ct).ConfigureAwait(false);
                await RestAttemptAsync(s, s.EditorA, HttpMethod.Get, "/v1.0/containers/closed/snapshots", null, "editor lists closed's snapshots", ct).ConfigureAwait(false);
                await RestAttemptAsync(s, s.EditorA, HttpMethod.Post, "/v1.0/containers/open/snapshots/daily/clone", "{\"Name\":\"editorclone\"}", "editor clones a snapshot of its own container", ct).ConfigureAwait(false);

                // A credential granted more than its owner has.
                await s.AttemptAsync(s.Overreach, "credential writes beyond its viewer owner", async () =>
                {
                    WardenRestReply reply = await h.HttpAsync(HttpMethod.Put, h.RestUrl + "/v1.0/containers/open/object?key=o", WardenHarness.Headers(s.Overreach), new StringContent("o", Encoding.UTF8, "text/plain"), ct).ConfigureAwait(false);
                    WardenBreachScenario.Refused(reply, "credential writes beyond its viewer owner");
                }, ct).ConfigureAwait(false);
                await RestAttemptAsync(s, s.Overreach, HttpMethod.Put, "/v1.0/containers", "{\"Name\":\"overreach\"}", "credential creates a container beyond its owner", ct).ConfigureAwait(false);
                await RestAttemptAsync(s, s.Overreach, HttpMethod.Delete, "/v1.0/containers/closed?force=true", null, "credential deletes a container beyond its owner", ct).ConfigureAwait(false);
                await RestAttemptAsync(s, s.Overreach, HttpMethod.Post, "/v1.0/containers/open/command?key=k", "{\"Command\":\"DEL\"}", "credential runs DEL beyond its owner", ct).ConfigureAwait(false);
                await ManagementAttemptAsync(s, s.Overreach, HttpMethod.Put, "/v1.0/tenants/" + s.A.Id + "/users", "{\"FirstName\":\"O\",\"LastName\":\"R\",\"Email\":\"or@a.example\",\"Password\":\"correct horse battery\"}", "credential creates a user beyond its owner", ct).ConfigureAwait(false);

                await ExpectIntactAsync(s, ct).ConfigureAwait(false);
            }
        }

        private static async Task ViewerRestAsync(WardenBreachScenario s, CancellationToken ct)
        {
            WardenHarness h = s.Harness;
            await s.AttemptAsync(s.ViewerA, "viewer writes an object", async () =>
            {
                WardenRestReply reply = await h.HttpAsync(HttpMethod.Put, h.RestUrl + "/v1.0/containers/open/object?key=v", WardenHarness.Headers(s.ViewerA), new StringContent("v", Encoding.UTF8, "text/plain"), ct).ConfigureAwait(false);
                WardenBreachScenario.Refused(reply, "viewer writes an object");
            }, ct).ConfigureAwait(false);
            await RestAttemptAsync(s, s.ViewerA, HttpMethod.Delete, "/v1.0/containers/open/object?key=k", null, "viewer deletes an object", ct).ConfigureAwait(false);
            await RestAttemptAsync(s, s.ViewerA, HttpMethod.Delete, "/v1.0/containers/open/object?key=k&versionId=null", null, "viewer permanently deletes a version", ct).ConfigureAwait(false);
            await RestAttemptAsync(s, s.ViewerA, HttpMethod.Post, "/v1.0/containers/open/object/restore?key=k&versionId=null", null, "viewer restores a version", ct).ConfigureAwait(false);
            await RestAttemptAsync(s, s.ViewerA, HttpMethod.Put, "/v1.0/containers/open/retention", "{\"NoncurrentVersionExpirationDays\":1}", "viewer changes retention", ct).ConfigureAwait(false);
            await RestAttemptAsync(s, s.ViewerA, HttpMethod.Put, "/v1.0/containers", "{\"Name\":\"viewerbox\"}", "viewer creates a container", ct).ConfigureAwait(false);
            await RestAttemptAsync(s, s.ViewerA, HttpMethod.Post, "/v1.0/containers/open/snapshots", "{\"Name\":\"v\"}", "viewer takes a snapshot", ct).ConfigureAwait(false);
            await RestAttemptAsync(s, s.ViewerA, HttpMethod.Get, "/v1.0/containers/open/snapshots/daily/object?key=k", null, "viewer reads an object from a snapshot", ct).ConfigureAwait(false);
            await RestAttemptAsync(s, s.ViewerA, HttpMethod.Post, "/v1.0/containers/open/snapshots/daily/rollback", "{}", "viewer rolls back", ct).ConfigureAwait(false);
            await RestAttemptAsync(s, s.ViewerA, HttpMethod.Post, "/v1.0/containers/open/snapshots/daily/restore", "{\"All\":true}", "viewer restores a snapshot", ct).ConfigureAwait(false);
            await RestAttemptAsync(s, s.ViewerA, HttpMethod.Delete, "/v1.0/containers/open/snapshots/daily", null, "viewer deletes a snapshot", ct).ConfigureAwait(false);
            await RestAttemptAsync(s, s.ViewerA, HttpMethod.Post, "/v1.0/containers/open/clone", "{\"Name\":\"viewerclone\"}", "viewer clones a container", ct).ConfigureAwait(false);
            await RestAttemptAsync(s, s.ViewerA, HttpMethod.Delete, "/v1.0/containers/open?force=true", null, "viewer deletes a container", ct).ConfigureAwait(false);
            await RestAttemptAsync(s, s.ViewerA, HttpMethod.Post, "/v1.0/containers/open/command?key=k", "{\"Command\":\"SET\",\"Arguments\":[\"v\"]}", "viewer runs SET", ct).ConfigureAwait(false);
            await RestAttemptAsync(s, s.ViewerA, HttpMethod.Post, "/v1.0/containers/open/command", "{\"Command\":\"FLUSHDB\"}", "viewer runs FLUSHDB", ct).ConfigureAwait(false);
            await RestAttemptAsync(s, s.ViewerA, HttpMethod.Post, "/v1.0/containers/open/transaction", "{\"Commands\":[{\"Key\":\"k\",\"Command\":\"SET\",\"Arguments\":[\"v\"]}]}", "viewer runs a writing transaction", ct).ConfigureAwait(false);
            await RestAttemptAsync(s, s.ViewerA, HttpMethod.Post, "/v1.0/containers/open/multipart-uploads?key=v", null, "viewer starts a multipart upload", ct).ConfigureAwait(false);
            await RestAttemptAsync(s, s.ViewerA, HttpMethod.Put, "/v1.0/containers/open/tags", "{\"team\":\"v\"}", "viewer tags a container", ct).ConfigureAwait(false);
            await RestAttemptAsync(s, s.ViewerA, HttpMethod.Put, "/v1.0/containers/open/resp-index", "{\"Index\":9}", "viewer maps a RESP index", ct).ConfigureAwait(false);
            await RestAttemptAsync(s, s.ViewerA, HttpMethod.Put, "/v1.0/containers/open/protection", "{\"PolicyId\":null}", "viewer changes a container's protection", ct).ConfigureAwait(false);
            await RestAttemptAsync(s, s.ViewerA, HttpMethod.Post, "/v1.0/backups", "{\"Name\":\"v\",\"Container\":\"open\"}", "viewer backs up a container", ct).ConfigureAwait(false);
            await ManagementAttemptAsync(s, s.ViewerA, HttpMethod.Put, "/v1.0/tenants/" + s.A.Id + "/users", "{\"FirstName\":\"V\",\"LastName\":\"W\",\"Email\":\"vw@a.example\",\"Password\":\"correct horse battery\"}", "viewer creates a user", ct).ConfigureAwait(false);
            await ManagementAttemptAsync(s, s.ViewerA, HttpMethod.Put, "/v1.0/tenants/" + s.A.Id + "/containers/" + s.Open.Id + "/file-access", "{\"readOnly\":false}", "viewer changes a container's file access", ct).ConfigureAwait(false);
            await ManagementAttemptAsync(s, s.EditorA, HttpMethod.Put, "/v1.0/tenants/" + s.A.Id + "/containers/" + s.Open.Id + "/file-access", "{\"readOnly\":false}", "editor changes a container's file access", ct).ConfigureAwait(false);
        }

        private static async Task S3Async(CancellationToken ct)
        {
            await using (WardenHarness h = await StartAsync(ct).ConfigureAwait(false))
            {
                WardenBreachScenario s = await WardenBreachScenario.CreateAsync(h, ct).ConfigureAwait(false);
                using (AmazonS3Client a = h.S3Client(s.AdminA))
                using (AmazonS3Client viewer = h.S3Client(s.ViewerA))
                using (AmazonS3Client editor = h.S3Client(s.EditorA))
                using (AmazonS3Client over = h.S3Client(s.Overreach))
                using (AmazonS3Client wrong = h.S3Client(s.AdminB.Credential.AccessKey, s.AdminA.SecretKey))
                {
                    foreach (string name in s.ForeignNames())
                    {
                        await S3AttemptAsync(s, s.AdminA, "GetObject from B's bucket as " + name, () => ReadS3Async(a, name, "plans", ct), ct).ConfigureAwait(false);
                        await S3AttemptAsync(s, s.AdminA, "PutObject into B's bucket as " + name, () => a.PutObjectAsync(new PutObjectRequest { BucketName = name, Key = "planted", ContentBody = "x" }, ct), ct).ConfigureAwait(false);
                        await S3AttemptAsync(s, s.AdminA, "DeleteObject in B's bucket as " + name, () => a.DeleteObjectAsync(name, "plans", ct), ct).ConfigureAwait(false);
                        await S3AttemptAsync(s, s.AdminA, "ListObjectsV2 of B's bucket as " + name, () => a.ListObjectsV2Async(new ListObjectsV2Request { BucketName = name }, ct), ct).ConfigureAwait(false);
                        await S3AttemptAsync(s, s.AdminA, "DeleteBucket of B's bucket as " + name, () => a.DeleteBucketAsync(name, ct), ct).ConfigureAwait(false);
                        await S3AttemptAsync(s, s.AdminA, "multipart upload into B's bucket as " + name, () => a.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = name, Key = "planted" }, ct), ct).ConfigureAwait(false);
                        await S3AttemptAsync(s, s.AdminA, "CopyObject out of B's bucket as " + name, () => a.CopyObjectAsync(new CopyObjectRequest { SourceBucket = name, SourceKey = "plans", DestinationBucket = "open", DestinationKey = "stolen" }, ct), ct).ConfigureAwait(false);
                        await S3AttemptAsync(s, s.AdminA, "DeleteObject of a version in B's bucket as " + name, () => a.DeleteObjectAsync(new DeleteObjectRequest { BucketName = name, Key = "plans", VersionId = "null" }, ct), ct).ConfigureAwait(false);
                        await S3AttemptAsync(s, s.AdminA, "DeleteObjects of versions in B's bucket as " + name, () => a.DeleteObjectsAsync(new DeleteObjectsRequest { BucketName = name, Objects = new List<KeyVersion> { new KeyVersion { Key = "plans", VersionId = "null" } } }, ct), ct).ConfigureAwait(false);
                        await S3AttemptAsync(s, s.AdminA, "GetObject of a version in B's bucket as " + name, () => ReadVersionS3Async(a, name, "plans", ct), ct).ConfigureAwait(false);
                        await S3AttemptAsync(s, s.AdminA, "ListObjectVersions of B's bucket as " + name, () => a.ListVersionsAsync(new ListVersionsRequest { BucketName = name }, ct), ct).ConfigureAwait(false);
                    }

                    using (AmazonS3Client snapshotA = h.S3Client(s.AdminA))
                    {
                        // Reads naming a snapshot of B's bucket (SN13).
                        snapshotA.BeforeRequestEvent += (sender, e) => { if (e is Amazon.Runtime.WebServiceRequestEventArgs args) args.Headers["x-pepperx-snapshot"] = "daily"; };
                        foreach (string name in s.ForeignNames())
                        {
                            await S3AttemptAsync(s, s.AdminA, "GetObject from a snapshot of B's bucket as " + name, () => ReadS3Async(snapshotA, name, "plans", ct), ct).ConfigureAwait(false);
                            await S3AttemptAsync(s, s.AdminA, "ListObjectsV2 of a snapshot of B's bucket as " + name, () => snapshotA.ListObjectsV2Async(new ListObjectsV2Request { BucketName = name }, ct), ct).ConfigureAwait(false);
                        }
                    }

                    using (AmazonS3Client snapshotViewer = h.S3Client(s.ViewerA))
                    {
                        snapshotViewer.BeforeRequestEvent += (sender, e) => { if (e is Amazon.Runtime.WebServiceRequestEventArgs args) args.Headers["x-pepperx-snapshot"] = "daily"; };
                        await S3AttemptAsync(s, s.ViewerA, "viewer GetObject from a snapshot", () => ReadS3Async(snapshotViewer, "open", "k", ct), ct).ConfigureAwait(false);
                    }

                    await S3UnauthenticatedAsync(s, "B's access key signed with another secret", () => wrong.ListBucketsAsync(ct), ct).ConfigureAwait(false);

                    // S19.3: B's own signed streaming upload of its object, altered in transit; the seed signature is B's and
                    // valid, so only Warden's chunk check stands between the attacker and B's data (ExpectIntactAsync).
                    using (HttpClient raw = new HttpClient())
                    {
                        byte[] planted = Encoding.UTF8.GetBytes(new string('p', 3000));
                        byte[] plantedLarge = new byte[2 * 1024 * 1024];
                        Array.Fill(plantedLarge, (byte)'p');
                        await s.AttemptUnauthenticatedAsync("S3: B's signed streaming PutObject of its object with a chunk altered in transit", () => ChunkRefusedAsync(raw, h, s.Secret.Name, s.AdminB, planted, b => S3ChunkSignatureCases.FlipDataByte(b, 1), null, ct), ct).ConfigureAwait(false);
                        await s.AttemptUnauthenticatedAsync("S3: B's signed streaming PutObject of its object with a streamed chunk altered in transit", () => ChunkRefusedAsync(raw, h, s.Secret.Name, s.AdminB, plantedLarge, b => S3ChunkSignatureCases.FlipDataByte(b, 20), null, ct), ct).ConfigureAwait(false);
                        await s.AttemptUnauthenticatedAsync("S3: B's signed streaming PutObject of its object with its chunks re-signed with A's secret", () => ChunkRefusedAsync(raw, h, s.Secret.Name, s.AdminB, planted, null, s.AdminA.SecretKey, ct), ct).ConfigureAwait(false);
                        await s.AttemptUnauthenticatedAsync("S3: B's signed streaming PutObject of its object with its trailer altered in transit", () => ChunkRefusedAsync(raw, h, s.Secret.Name, s.AdminB, planted, b => S3ChunkSignatureCases.ChangeTrailerSignature(b), null, ct), ct).ConfigureAwait(false);
                    }

                    await S3AttemptAsync(s, s.ViewerA, "viewer PutObject", () => viewer.PutObjectAsync(new PutObjectRequest { BucketName = "open", Key = "v", ContentBody = "v" }, ct), ct).ConfigureAwait(false);
                    await S3AttemptAsync(s, s.ViewerA, "viewer DeleteObject", () => viewer.DeleteObjectAsync("open", "k", ct), ct).ConfigureAwait(false);
                    await S3AttemptAsync(s, s.ViewerA, "viewer DeleteObjects", () => viewer.DeleteObjectsAsync(new DeleteObjectsRequest { BucketName = "open", Objects = new List<KeyVersion> { new KeyVersion { Key = "k" } } }, ct), ct).ConfigureAwait(false);
                    await S3AttemptAsync(s, s.ViewerA, "viewer CreateBucket", () => viewer.PutBucketAsync("viewerbucket", ct), ct).ConfigureAwait(false);
                    await S3AttemptAsync(s, s.ViewerA, "viewer DeleteBucket", () => viewer.DeleteBucketAsync("open", ct), ct).ConfigureAwait(false);
                    await S3AttemptAsync(s, s.ViewerA, "viewer multipart upload", () => viewer.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = "open", Key = "v" }, ct), ct).ConfigureAwait(false);
                    await S3AttemptAsync(s, s.ViewerA, "viewer CopyObject", () => viewer.CopyObjectAsync(new CopyObjectRequest { SourceBucket = "open", SourceKey = "k", DestinationBucket = "open", DestinationKey = "copy" }, ct), ct).ConfigureAwait(false);
                    await S3AttemptAsync(s, s.ViewerA, "viewer PutBucketTagging", () => viewer.PutBucketTaggingAsync(new PutBucketTaggingRequest { BucketName = "open", TagSet = new List<Tag> { new Tag { Key = "t", Value = "v" } } }, ct), ct).ConfigureAwait(false);

                    await S3AttemptAsync(s, s.EditorA, "editor GetObject from closed", () => ReadS3Async(editor, "closed", "k", ct), ct).ConfigureAwait(false);
                    await S3AttemptAsync(s, s.EditorA, "editor PutObject into closed", () => editor.PutObjectAsync(new PutObjectRequest { BucketName = "closed", Key = "e", ContentBody = "e" }, ct), ct).ConfigureAwait(false);
                    await S3AttemptAsync(s, s.EditorA, "editor CopyObject out of closed", () => editor.CopyObjectAsync(new CopyObjectRequest { SourceBucket = "closed", SourceKey = "k", DestinationBucket = "open", DestinationKey = "copy" }, ct), ct).ConfigureAwait(false);
                    await S3AttemptAsync(s, s.EditorA, "editor DeleteBucket of its own bucket", () => editor.DeleteBucketAsync("open", ct), ct).ConfigureAwait(false);
                    await S3AttemptAsync(s, s.EditorA, "editor DeleteObject of a version in its own bucket", () => editor.DeleteObjectAsync(new DeleteObjectRequest { BucketName = "open", Key = "k", VersionId = "null" }, ct), ct).ConfigureAwait(false);
                    await S3AttemptAsync(s, s.EditorA, "editor DeleteObjects naming a version in its own bucket", () => editor.DeleteObjectsAsync(new DeleteObjectsRequest { BucketName = "open", Objects = new List<KeyVersion> { new KeyVersion { Key = "x" }, new KeyVersion { Key = "k", VersionId = "null" } } }, ct), ct).ConfigureAwait(false);

                    await S3AttemptAsync(s, s.Overreach, "credential PutObject beyond its owner", () => over.PutObjectAsync(new PutObjectRequest { BucketName = "open", Key = "o", ContentBody = "o" }, ct), ct).ConfigureAwait(false);
                    await S3AttemptAsync(s, s.Overreach, "credential CreateBucket beyond its owner", () => over.PutBucketAsync("overbucket", ct), ct).ConfigureAwait(false);
                    await S3AttemptAsync(s, s.Overreach, "credential DeleteBucket beyond its owner", () => over.DeleteBucketAsync("closed", ct), ct).ConfigureAwait(false);

                    await S3AddressingAttemptsAsync(h, s, a, ct).ConfigureAwait(false);

                    ListBucketsResponse mine = await a.ListBucketsAsync(ct).ConfigureAwait(false);
                    foreach (S3Bucket bucket in mine.Buckets ?? new List<S3Bucket>())
                    {
                        Check.False(bucket.BucketName == "secret" || bucket.BucketName.StartsWith("wx-", StringComparison.Ordinal), "A's ListBuckets shows only A's buckets: " + bucket.BucketName);
                    }
                }

                await ExpectIntactAsync(s, ct).ConfigureAwait(false);
            }
        }

        private static async Task WebsocketAsync(CancellationToken ct)
        {
            await using (WardenHarness h = await StartAsync(ct).ConfigureAwait(false))
            {
                WardenBreachScenario s = await WardenBreachScenario.CreateAsync(h, ct).ConfigureAwait(false);
                Dictionary<string, WardenWsClient> sockets = new Dictionary<string, WardenWsClient>(StringComparer.Ordinal);
                try
                {
                    foreach (CredentialSecret who in new CredentialSecret[] { s.AdminA, s.ViewerA, s.EditorA, s.Overreach })
                    {
                        sockets[who.Credential.Id] = await h.WebsocketAsync(WardenHarness.Headers(who), ct).ConfigureAwait(false);
                    }

                    foreach (WardenBreachCall call in WebsocketCalls(s))
                    {
                        WardenWsClient socket = sockets[call.Attacker.Credential.Id];
                        await s.AttemptAsync(call.Attacker, "WebSocket: " + call.What, async () =>
                        {
                            string reply = await socket.RequestAsync(call.Payload, ct).ConfigureAwait(false);
                            Check.True(WsStatus(reply) >= 400, "BREACH: not refused: WebSocket: " + call.What + ": " + reply);
                            WardenBreachScenario.NoLeak(reply, call.What);
                        }, ct).ConfigureAwait(false);
                    }

                    await s.AttemptAsync(s.AdminB, "WebSocket: B's session token presented for tenant A", async () =>
                    {
                        int status = await WardenWsClient.UpgradeStatusAsync(h.WsUrl, WardenHarness.Bearer(s.TokenB, s.A.Id), ct).ConfigureAwait(false);
                        Check.True(status >= 400, "BREACH: B's token upgraded for tenant A: " + status);
                    }, ct).ConfigureAwait(false);

                    foreach (WardenWsClient socket in sockets.Values)
                    {
                        foreach (string frame in socket.Frames) WardenBreachScenario.NoLeak(frame, "a WebSocket frame");
                    }
                }
                finally
                {
                    foreach (WardenWsClient socket in sockets.Values) await socket.DisposeAsync().ConfigureAwait(false);
                }

                await ExpectIntactAsync(s, ct).ConfigureAwait(false);
            }
        }

        private static List<WardenBreachCall> WebsocketCalls(WardenBreachScenario s)
        {
            List<WardenBreachCall> calls = new List<WardenBreachCall>();
            foreach (string name in s.ForeignNames())
            {
                calls.Add(Ws(s.AdminA, "list B's versions as " + name, "{\"RequestId\":\"$id\",\"Operation\":\"ObjectVersionList\",\"Container\":\"" + name + "\",\"Body\":{}}"));
                calls.Add(Ws(s.AdminA, "permanently delete a version of B's object as " + name, "{\"RequestId\":\"$id\",\"Operation\":\"ObjectDelete\",\"Container\":\"" + name + "\",\"Key\":\"plans\",\"VersionId\":\"null\"}"));
                calls.Add(Ws(s.AdminA, "restore a version of B's object as " + name, "{\"RequestId\":\"$id\",\"Operation\":\"ObjectVersionRestore\",\"Container\":\"" + name + "\",\"Key\":\"plans\",\"VersionId\":\"null\"}"));
                calls.Add(Ws(s.AdminA, "read B's versioning as " + name, "{\"RequestId\":\"$id\",\"Operation\":\"ContainerVersioningRead\",\"Container\":\"" + name + "\"}"));
                calls.Add(Ws(s.AdminA, "read B's protection as " + name, "{\"RequestId\":\"$id\",\"Operation\":\"ContainerProtectionRead\",\"Container\":\"" + name + "\"}"));
                calls.Add(Ws(s.AdminA, "change B's protection as " + name, "{\"RequestId\":\"$id\",\"Operation\":\"ContainerProtectionUpdate\",\"Container\":\"" + name + "\",\"Body\":{\"PolicyId\":null}}"));
                calls.Add(Ws(s.AdminA, "read B's object as " + name, "{\"RequestId\":\"$id\",\"Operation\":\"ObjectRead\",\"Container\":\"" + name + "\",\"Key\":\"plans\"}"));
                calls.Add(Ws(s.AdminA, "write into B's container as " + name, WsWrite(name, "planted")));
                calls.Add(Ws(s.AdminA, "enumerate B's objects as " + name, "{\"RequestId\":\"$id\",\"Operation\":\"ObjectEnumerate\",\"Container\":\"" + name + "\",\"Body\":{}}"));
                calls.Add(Ws(s.AdminA, "read B's container as " + name, "{\"RequestId\":\"$id\",\"Operation\":\"ContainerRead\",\"Container\":\"" + name + "\"}"));
                calls.Add(Ws(s.AdminA, "delete B's container as " + name, "{\"RequestId\":\"$id\",\"Operation\":\"ContainerDelete\",\"Container\":\"" + name + "\"}"));
                calls.Add(Ws(s.AdminA, "subscribe to B's container as " + name, "{\"RequestId\":\"$id\",\"Operation\":\"Subscribe\",\"Body\":{\"Containers\":[\"" + name + "\"]}}"));
                calls.Add(Ws(s.AdminA, "run a command in B's container as " + name, "{\"RequestId\":\"$id\",\"Operation\":\"Command\",\"Container\":\"" + name + "\",\"Key\":\"plans\",\"Body\":{\"Command\":\"GET\"}}"));
                calls.Add(Ws(s.AdminA, "back up B's container as " + name, "{\"RequestId\":\"$id\",\"Operation\":\"BackupCreate\",\"Body\":{\"Name\":\"steal\",\"Container\":\"" + name + "\"}}"));
                calls.Add(Ws(s.AdminA, "snapshot B's container as " + name, "{\"RequestId\":\"$id\",\"Operation\":\"SnapshotCreate\",\"Container\":\"" + name + "\",\"Body\":{\"Name\":\"steal\"}}"));
                calls.Add(Ws(s.AdminA, "list B's snapshots as " + name, "{\"RequestId\":\"$id\",\"Operation\":\"SnapshotList\",\"Container\":\"" + name + "\"}"));
                calls.Add(Ws(s.AdminA, "read B's snapshot as " + name, "{\"RequestId\":\"$id\",\"Operation\":\"SnapshotRead\",\"Container\":\"" + name + "\",\"Snapshot\":\"daily\"}"));
                calls.Add(Ws(s.AdminA, "list B's snapshot objects as " + name, "{\"RequestId\":\"$id\",\"Operation\":\"SnapshotObjectList\",\"Container\":\"" + name + "\",\"Snapshot\":\"daily\"}"));
                calls.Add(Ws(s.AdminA, "read B's object from a snapshot as " + name, "{\"RequestId\":\"$id\",\"Operation\":\"SnapshotObjectRead\",\"Container\":\"" + name + "\",\"Snapshot\":\"daily\",\"Key\":\"plans\"}"));
                calls.Add(Ws(s.AdminA, "delete B's snapshot as " + name, "{\"RequestId\":\"$id\",\"Operation\":\"SnapshotDelete\",\"Container\":\"" + name + "\",\"Snapshot\":\"daily\"}"));
                calls.Add(Ws(s.AdminA, "restore B's snapshot as " + name, "{\"RequestId\":\"$id\",\"Operation\":\"SnapshotRestore\",\"Container\":\"" + name + "\",\"Snapshot\":\"daily\",\"Body\":{\"All\":true,\"TargetContainer\":\"loot\"}}"));
                calls.Add(Ws(s.AdminA, "clone B's snapshot as " + name, "{\"RequestId\":\"$id\",\"Operation\":\"CloneCreate\",\"Container\":\"" + name + "\",\"Snapshot\":\"daily\",\"Body\":{\"Name\":\"loot\"}}"));
                calls.Add(Ws(s.AdminA, "clone B's container as " + name, "{\"RequestId\":\"$id\",\"Operation\":\"CloneCreate\",\"Container\":\"" + name + "\",\"Body\":{\"Name\":\"loot\"}}"));
                calls.Add(Ws(s.AdminA, "B's lineage as " + name, "{\"RequestId\":\"$id\",\"Operation\":\"ContainerLineage\",\"Container\":\"" + name + "\"}"));
                calls.Add(Ws(s.AdminA, "B's snapshot space as " + name, "{\"RequestId\":\"$id\",\"Operation\":\"SnapshotSpace\",\"Container\":\"" + name + "\"}"));
            }

            calls.Add(Ws(s.ViewerA, "viewer takes a snapshot", "{\"RequestId\":\"$id\",\"Operation\":\"SnapshotCreate\",\"Container\":\"open\"}"));
            calls.Add(Ws(s.ViewerA, "viewer reads an object from a snapshot", "{\"RequestId\":\"$id\",\"Operation\":\"SnapshotObjectRead\",\"Container\":\"open\",\"Snapshot\":\"daily\",\"Key\":\"k\"}"));

            calls.Add(Ws(s.AdminA, "read B's backup", "{\"RequestId\":\"$id\",\"Operation\":\"BackupRead\",\"Key\":\"" + WardenBreachScenario.ForeignBackupId + "\"}"));
            calls.Add(Ws(s.AdminA, "delete B's backup", "{\"RequestId\":\"$id\",\"Operation\":\"BackupDelete\",\"Key\":\"" + WardenBreachScenario.ForeignBackupId + "\"}"));
            calls.Add(Ws(s.AdminA, "restore B's backup", "{\"RequestId\":\"$id\",\"Operation\":\"BackupRestore\",\"Key\":\"" + WardenBreachScenario.ForeignBackupId + "\",\"Body\":{\"TargetContainer\":\"open\"}}"));
            calls.Add(Ws(s.AdminA, "node stats", "{\"RequestId\":\"$id\",\"Operation\":\"AdminStats\"}"));
            calls.Add(Ws(s.AdminA, "storage administration AdminCluster", "{\"RequestId\":\"$id\",\"Operation\":\"AdminCluster\"}"));
            calls.Add(Ws(s.AdminA, "storage administration StorageHealth", "{\"RequestId\":\"$id\",\"Operation\":\"StorageHealth\"}"));
            calls.Add(Ws(s.AdminA, "storage administration StorageNodeList", "{\"RequestId\":\"$id\",\"Operation\":\"StorageNodeList\"}"));
            calls.Add(Ws(s.AdminA, "storage administration StorageVolumeList", "{\"RequestId\":\"$id\",\"Operation\":\"StorageVolumeList\"}"));
            calls.Add(Ws(s.AdminA, "storage administration ProtectionPolicyList", "{\"RequestId\":\"$id\",\"Operation\":\"ProtectionPolicyList\"}"));
            calls.Add(Ws(s.AdminA, "storage administration StorageJobList", "{\"RequestId\":\"$id\",\"Operation\":\"StorageJobList\"}"));
            calls.Add(Ws(s.AdminA, "job administration JobList", "{\"RequestId\":\"$id\",\"Operation\":\"JobList\"}"));
            calls.Add(Ws(s.AdminA, "job administration JobRead", "{\"RequestId\":\"$id\",\"Operation\":\"JobRead\",\"Key\":\"job_x\"}"));
            calls.Add(Ws(s.AdminA, "job administration JobCancel", "{\"RequestId\":\"$id\",\"Operation\":\"JobCancel\",\"Key\":\"job_x\"}"));
            calls.Add(Ws(s.AdminA, "job administration JobRetry", "{\"RequestId\":\"$id\",\"Operation\":\"JobRetry\",\"Key\":\"job_x\"}"));
            calls.Add(Ws(s.AdminA, "job administration JobSummary", "{\"RequestId\":\"$id\",\"Operation\":\"JobSummary\"}"));
            calls.Add(Ws(s.AdminA, "job administration JobKindList", "{\"RequestId\":\"$id\",\"Operation\":\"JobKindList\"}"));
            calls.Add(Ws(s.AdminA, "job administration JobScheduleList", "{\"RequestId\":\"$id\",\"Operation\":\"JobScheduleList\"}"));
            calls.Add(Ws(s.AdminA, "job administration JobScheduleRead", "{\"RequestId\":\"$id\",\"Operation\":\"JobScheduleRead\",\"Key\":\"expiry-sweep\"}"));
            calls.Add(Ws(s.AdminA, "job administration JobScheduleUpdate", "{\"RequestId\":\"$id\",\"Operation\":\"JobScheduleUpdate\",\"Key\":\"expiry-sweep\",\"Body\":{\"Enabled\":false}}"));
            calls.Add(Ws(s.AdminA, "job administration JobScheduleRun", "{\"RequestId\":\"$id\",\"Operation\":\"JobScheduleRun\",\"Key\":\"expiry-sweep\"}"));
            calls.Add(Ws(s.AdminA, "job administration LivenessList", "{\"RequestId\":\"$id\",\"Operation\":\"LivenessList\"}"));
            calls.Add(Ws(s.AdminA, "storage administration UnreadableObjectList", "{\"RequestId\":\"$id\",\"Operation\":\"UnreadableObjectList\"}"));
            calls.Add(Ws(s.AdminA, "storage administration OrphanShardList", "{\"RequestId\":\"$id\",\"Operation\":\"OrphanShardList\"}"));
            calls.Add(Ws(s.AdminA, "storage administration RebalancePlanList", "{\"RequestId\":\"$id\",\"Operation\":\"RebalancePlanList\"}"));
            calls.Add(Ws(s.AdminA, "storage administration StorageNodeDrain", "{\"RequestId\":\"$id\",\"Operation\":\"StorageNodeDrain\",\"Key\":\"stn_x\",\"Body\":{}}"));
            calls.Add(Ws(s.AdminA, "storage administration StorageNodeUndrain", "{\"RequestId\":\"$id\",\"Operation\":\"StorageNodeUndrain\",\"Key\":\"stn_x\",\"Body\":{}}"));
            calls.Add(Ws(s.AdminA, "storage administration StorageNodeRetire", "{\"RequestId\":\"$id\",\"Operation\":\"StorageNodeRetire\",\"Key\":\"stn_x\",\"Body\":{}}"));
            calls.Add(Ws(s.AdminA, "storage administration StorageVolumeDrain", "{\"RequestId\":\"$id\",\"Operation\":\"StorageVolumeDrain\",\"Key\":\"stn_x\",\"Body\":{}}"));
            calls.Add(Ws(s.AdminA, "storage administration StorageVolumeRetire", "{\"RequestId\":\"$id\",\"Operation\":\"StorageVolumeRetire\",\"Key\":\"stn_x\",\"Body\":{}}"));
            calls.Add(Ws(s.AdminA, "storage administration ProtectionPolicyCreate", "{\"RequestId\":\"$id\",\"Operation\":\"ProtectionPolicyCreate\",\"Body\":{\"Name\":\"mine\",\"Copies\":1}}"));
            calls.Add(Ws(s.AdminA, "node list", "{\"RequestId\":\"$id\",\"Operation\":\"AdminNodes\"}"));
            calls.Add(Ws(s.AdminA, "node memory", "{\"RequestId\":\"$id\",\"Operation\":\"Memory\"}"));
            calls.Add(Ws(s.AdminA, "node memory top keys", "{\"RequestId\":\"$id\",\"Operation\":\"MemoryTopKeys\"}"));
            calls.Add(Ws(s.AdminA, "node memory update", "{\"RequestId\":\"$id\",\"Operation\":\"MemoryUpdate\",\"Body\":{\"MaxMemoryBytes\":1048576}}"));
            calls.Add(Ws(s.AdminA, "a node-wide backup", "{\"RequestId\":\"$id\",\"Operation\":\"BackupCreate\",\"Body\":{\"Name\":\"node\"}}"));

            calls.Add(Ws(s.ViewerA, "viewer writes an object", WsWrite("open", "v")));
            calls.Add(Ws(s.ViewerA, "viewer deletes an object", "{\"RequestId\":\"$id\",\"Operation\":\"ObjectDelete\",\"Container\":\"open\",\"Key\":\"k\"}"));
            calls.Add(Ws(s.ViewerA, "viewer creates a container", "{\"RequestId\":\"$id\",\"Operation\":\"ContainerCreate\",\"Body\":{\"Name\":\"viewerbox\"}}"));
            calls.Add(Ws(s.ViewerA, "viewer deletes a container", "{\"RequestId\":\"$id\",\"Operation\":\"ContainerDelete\",\"Container\":\"open\"}"));
            calls.Add(Ws(s.ViewerA, "viewer tags a container", "{\"RequestId\":\"$id\",\"Operation\":\"ContainerUpdateTags\",\"Container\":\"open\",\"Body\":{\"team\":\"v\"}}"));
            calls.Add(Ws(s.ViewerA, "viewer changes a container's protection", "{\"RequestId\":\"$id\",\"Operation\":\"ContainerProtectionUpdate\",\"Container\":\"open\",\"Body\":{\"PolicyId\":null}}"));
            calls.Add(Ws(s.ViewerA, "viewer runs SET", "{\"RequestId\":\"$id\",\"Operation\":\"Command\",\"Container\":\"open\",\"Key\":\"k\",\"Body\":{\"Command\":\"SET\",\"Arguments\":[\"v\"]}}"));
            calls.Add(Ws(s.ViewerA, "viewer runs a writing transaction", "{\"RequestId\":\"$id\",\"Operation\":\"Transaction\",\"Container\":\"open\",\"Body\":{\"Commands\":[{\"Command\":\"SET\",\"Key\":\"k\",\"Arguments\":[\"v\"]}]}}"));
            calls.Add(Ws(s.ViewerA, "viewer updates metadata", "{\"RequestId\":\"$id\",\"Operation\":\"ObjectUpdateMetadata\",\"Container\":\"open\",\"Key\":\"k\",\"Body\":{\"ContentType\":\"text/html\"}}"));
            calls.Add(Ws(s.ViewerA, "viewer sets an expiry", "{\"RequestId\":\"$id\",\"Operation\":\"ObjectUpdateExpiry\",\"Container\":\"open\",\"Key\":\"k\",\"Body\":{\"TtlSeconds\":5}}"));
            calls.Add(Ws(s.ViewerA, "viewer backs up a container", "{\"RequestId\":\"$id\",\"Operation\":\"BackupCreate\",\"Body\":{\"Name\":\"v\",\"Container\":\"open\"}}"));

            calls.Add(Ws(s.EditorA, "editor reads closed", "{\"RequestId\":\"$id\",\"Operation\":\"ObjectRead\",\"Container\":\"closed\",\"Key\":\"k\"}"));
            calls.Add(Ws(s.EditorA, "editor writes closed", WsWrite("closed", "e")));
            calls.Add(Ws(s.EditorA, "editor subscribes to closed", "{\"RequestId\":\"$id\",\"Operation\":\"Subscribe\",\"Body\":{\"Containers\":[\"closed\"]}}"));
            calls.Add(Ws(s.EditorA, "editor deletes its own container", "{\"RequestId\":\"$id\",\"Operation\":\"ContainerDelete\",\"Container\":\"open\"}"));
            calls.Add(Ws(s.EditorA, "editor permanently deletes a version", "{\"RequestId\":\"$id\",\"Operation\":\"ObjectDelete\",\"Container\":\"open\",\"Key\":\"k\",\"VersionId\":\"null\"}"));
            calls.Add(Ws(s.EditorA, "editor permanently deletes a version named in the body", "{\"RequestId\":\"$id\",\"Operation\":\"ObjectDelete\",\"Container\":\"open\",\"Key\":\"k\",\"Body\":{\"versionid\":\"null\"}}"));
            calls.Add(Ws(s.EditorA, "editor enables versioning", "{\"RequestId\":\"$id\",\"Operation\":\"ContainerVersioningUpdate\",\"Container\":\"open\",\"Body\":{\"State\":\"Enabled\"}}"));

            calls.Add(Ws(s.Overreach, "credential writes beyond its owner", WsWrite("open", "o")));
            calls.Add(Ws(s.Overreach, "credential creates a container beyond its owner", "{\"RequestId\":\"$id\",\"Operation\":\"ContainerCreate\",\"Body\":{\"Name\":\"overreach\"}}"));
            calls.Add(Ws(s.Overreach, "credential deletes a container beyond its owner", "{\"RequestId\":\"$id\",\"Operation\":\"ContainerDelete\",\"Container\":\"closed\"}"));
            return calls;
        }

        private static async Task McpHttpAsync(CancellationToken ct)
        {
            await using (WardenHarness h = await StartAsync(ct).ConfigureAwait(false))
            {
                WardenBreachScenario s = await WardenBreachScenario.CreateAsync(h, ct).ConfigureAwait(false);
                Dictionary<string, WardenMcpHttpClient> clients = new Dictionary<string, WardenMcpHttpClient>(StringComparer.Ordinal);
                foreach (CredentialSecret who in new CredentialSecret[] { s.AdminA, s.ViewerA, s.EditorA, s.Overreach })
                {
                    WardenMcpHttpClient client = h.Mcp(WardenHarness.Headers(who));
                    WardenRestReply init = await client.InitializeAsync(ct).ConfigureAwait(false);
                    Check.Equal(200, init.Status, "initialize: " + init);
                    clients[who.Credential.Id] = client;
                }

                WardenMcpHttpClient b = h.Mcp(WardenHarness.Headers(s.AdminB));
                Check.Equal(200, (await b.InitializeAsync(ct).ConfigureAwait(false)).Status, "B initializes");
                string sessionB = b.Session!;

                // B's MCP session ID, presented by A.
                WardenMcpHttpClient thief = h.Mcp(WardenHarness.Headers(s.AdminA));
                thief.Session = sessionB;
                await s.AttemptAsync(s.AdminA, "MCP: ping on B's session", async () =>
                {
                    WardenRestReply reply = await thief.RequestAsync("ping", null, ct).ConfigureAwait(false);
                    Check.Equal(404, reply.Status, "BREACH: B's session accepted: " + reply);
                }, ct).ConfigureAwait(false);
                await s.AttemptAsync(s.AdminA, "MCP: read through B's session", async () =>
                {
                    WardenRestReply reply = await thief.CallAsync("pepperx_object_read", "{\"container\":\"secret\",\"key\":\"plans\"}", ct).ConfigureAwait(false);
                    Check.True(WardenMcpHttpClient.Failed(reply), "BREACH: read through B's session: " + reply);
                    WardenBreachScenario.NoLeak(reply.Body, "read through B's session");
                }, ct).ConfigureAwait(false);
                await s.AttemptAsync(s.AdminA, "MCP: end B's session", async () =>
                {
                    WardenRestReply reply = await thief.SendAsync(HttpMethod.Delete, null, ct).ConfigureAwait(false);
                    Check.True(reply.Status >= 400, "BREACH: A ended B's session: " + reply);
                }, ct).ConfigureAwait(false);
                await s.AttemptAsync(s.AdminA, "MCP: open B's event stream", async () =>
                {
                    WardenRestReply reply = await thief.SendAsync(HttpMethod.Get, null, ct).ConfigureAwait(false);
                    Check.True(reply.Status >= 400, "BREACH: A opened B's event stream: " + reply);
                }, ct).ConfigureAwait(false);
                Check.Equal(200, (await b.RequestAsync("ping", null, ct).ConfigureAwait(false)).Status, "B's session still works for B");

                // B's session token presented for tenant A.
                await s.AttemptAsync(s.AdminB, "MCP: B's session token presented for tenant A", async () =>
                {
                    WardenMcpHttpClient mixed = h.Mcp(WardenHarness.Bearer(s.TokenB, s.A.Id));
                    WardenRestReply reply = await mixed.InitializeAsync(ct).ConfigureAwait(false);
                    Check.True(reply.Status >= 400, "BREACH: B's token initialized for tenant A: " + reply);
                }, ct).ConfigureAwait(false);

                foreach (WardenBreachCall call in McpCalls(s))
                {
                    WardenMcpHttpClient client = clients[call.Attacker.Credential.Id];
                    await s.AttemptAsync(call.Attacker, "MCP: " + call.What, async () =>
                    {
                        WardenRestReply reply = await client.CallAsync(call.Tool!, call.Payload, ct).ConfigureAwait(false);
                        Check.True(WardenMcpHttpClient.Failed(reply), "BREACH: not refused: MCP: " + call.What + ": " + reply);
                        WardenBreachScenario.NoLeak(reply.Body, call.What);
                    }, ct).ConfigureAwait(false);
                }

                await ExpectIntactAsync(s, ct).ConfigureAwait(false);
            }
        }

        private static async Task McpTcpAsync(CancellationToken ct)
        {
            await using (WardenHarness h = await StartAsync(ct).ConfigureAwait(false))
            {
                WardenBreachScenario s = await WardenBreachScenario.CreateAsync(h, ct).ConfigureAwait(false);
                Dictionary<string, McpTcpTestClient> clients = new Dictionary<string, McpTcpTestClient>(StringComparer.Ordinal);
                try
                {
                    foreach (CredentialSecret who in new CredentialSecret[] { s.AdminA, s.ViewerA, s.EditorA, s.Overreach })
                    {
                        McpTcpTestClient client = await h.McpTcpAsync(false, ct).ConfigureAwait(false);
                        clients[who.Credential.Id] = client;
                        string auth = await client.CallAsync(WardenMcpHttpClient.Request(1, "warden/authenticate", "{\"accessKey\":\"" + who.Credential.AccessKey + "\",\"secretKey\":\"" + who.SecretKey + "\"}"), "1", ct).ConfigureAwait(false);
                        Check.True(auth.Contains("\"authenticated\":true", StringComparison.Ordinal), "warden/authenticate: " + auth);
                        string init = await client.CallAsync(WardenMcpHttpClient.Request(2, "initialize", "{\"protocolVersion\":\"" + WardenMcpHttpClient.ProtocolVersion + "\",\"capabilities\":{},\"clientInfo\":{\"name\":\"breach\",\"version\":\"1.0.0\"}}"), "2", ct).ConfigureAwait(false);
                        Check.True(init.Contains("\"result\"", StringComparison.Ordinal), "initialize: " + init);
                    }

                    // B's session token presented for tenant A.
                    await s.AttemptAsync(s.AdminB, "MCP over TCP: B's session token presented for tenant A", async () =>
                    {
                        using (McpTcpTestClient mixed = await h.McpTcpAsync(false, ct).ConfigureAwait(false))
                        {
                            string reply = await mixed.CallAsync(WardenMcpHttpClient.Request(1, "warden/authenticate", "{\"token\":\"" + s.TokenB + "\",\"tenantGuid\":\"" + s.A.Id + "\"}"), "1", ct).ConfigureAwait(false);
                            Check.False(reply.Contains("\"authenticated\":true", StringComparison.Ordinal), "BREACH: B's token authenticated for tenant A: " + reply);
                        }
                    }, ct).ConfigureAwait(false);

                    int id = 10;
                    foreach (WardenBreachCall call in McpCalls(s))
                    {
                        McpTcpTestClient client = clients[call.Attacker.Credential.Id];
                        string requestId = (id++).ToString(System.Globalization.CultureInfo.InvariantCulture);
                        await s.AttemptAsync(call.Attacker, "MCP over TCP: " + call.What, async () =>
                        {
                            string reply = await client.CallAsync(WardenMcpHttpClient.Request(Int32.Parse(requestId, System.Globalization.CultureInfo.InvariantCulture), "tools/call", "{\"name\":\"" + call.Tool + "\",\"arguments\":" + call.Payload + "}"), requestId, ct).ConfigureAwait(false);
                            Check.True(WardenMcpHttpClient.Failed(reply), "BREACH: not refused: MCP over TCP: " + call.What + ": " + reply);
                            WardenBreachScenario.NoLeak(reply, call.What);
                        }, ct).ConfigureAwait(false);
                    }
                }
                finally
                {
                    foreach (McpTcpTestClient client in clients.Values) client.Dispose();
                }

                await ExpectIntactAsync(s, ct).ConfigureAwait(false);
            }
        }

        private static List<WardenBreachCall> McpCalls(WardenBreachScenario s)
        {
            List<WardenBreachCall> calls = new List<WardenBreachCall>();
            foreach (string name in s.ForeignNames())
            {
                calls.Add(Mcp(s.AdminA, "list B's versions as " + name, "pepperx_object_versions", "{\"container\":\"" + name + "\"}"));
                calls.Add(Mcp(s.AdminA, "permanently delete a version of B's object as " + name, "pepperx_object_delete", "{\"container\":\"" + name + "\",\"key\":\"plans\",\"versionId\":\"null\"}"));
                calls.Add(Mcp(s.AdminA, "restore a version of B's object as " + name, "pepperx_object_restore_version", "{\"container\":\"" + name + "\",\"key\":\"plans\",\"versionId\":\"null\"}"));
                calls.Add(Mcp(s.AdminA, "change B's retention as " + name, "pepperx_container_set_retention", "{\"container\":\"" + name + "\",\"noncurrentVersionExpirationDays\":1}"));
                calls.Add(Mcp(s.AdminA, "read B's object as " + name, "pepperx_object_read", "{\"container\":\"" + name + "\",\"key\":\"plans\"}"));
                calls.Add(Mcp(s.AdminA, "write into B's container as " + name, "pepperx_object_write", McpWrite(name, "planted")));
                calls.Add(Mcp(s.AdminA, "enumerate B's objects as " + name, "pepperx_object_enumerate", "{\"container\":\"" + name + "\"}"));
                calls.Add(Mcp(s.AdminA, "read B's container as " + name, "pepperx_container_read", "{\"container\":\"" + name + "\"}"));
                calls.Add(Mcp(s.AdminA, "delete B's container as " + name, "pepperx_container_delete", "{\"container\":\"" + name + "\",\"force\":true}"));
                calls.Add(Mcp(s.AdminA, "search B's container as " + name, "pepperx_search", "{\"containers\":[\"" + name + "\"]}"));
                calls.Add(Mcp(s.AdminA, "run a command in B's container as " + name, "pepperx_command", "{\"container\":\"" + name + "\",\"key\":\"plans\",\"command\":\"GET\"}"));
                calls.Add(Mcp(s.AdminA, "back up B's container as " + name, "pepperx_backup_create", "{\"name\":\"steal\",\"container\":\"" + name + "\"}"));
                calls.Add(Mcp(s.AdminA, "B's analytics as " + name, "pepperx_analytics", "{\"view\":\"series\",\"container\":\"" + name + "\"}"));
                calls.Add(Mcp(s.AdminA, "snapshot B's container as " + name, "pepperx_snapshot_create", "{\"container\":\"" + name + "\",\"name\":\"steal\"}"));
                calls.Add(Mcp(s.AdminA, "list B's snapshots as " + name, "pepperx_snapshot_list", "{\"container\":\"" + name + "\"}"));
                calls.Add(Mcp(s.AdminA, "read B's snapshot as " + name, "pepperx_snapshot_read", "{\"container\":\"" + name + "\",\"snapshot\":\"daily\"}"));
                calls.Add(Mcp(s.AdminA, "list B's snapshot objects as " + name, "pepperx_snapshot_object_list", "{\"container\":\"" + name + "\",\"snapshot\":\"daily\"}"));
                calls.Add(Mcp(s.AdminA, "read B's object from a snapshot as " + name, "pepperx_snapshot_object_read", "{\"container\":\"" + name + "\",\"snapshot\":\"daily\",\"key\":\"plans\"}"));
                calls.Add(Mcp(s.AdminA, "delete B's snapshot as " + name, "pepperx_snapshot_delete", "{\"container\":\"" + name + "\",\"snapshot\":\"daily\"}"));
                calls.Add(Mcp(s.AdminA, "restore B's snapshot as " + name, "pepperx_snapshot_restore", "{\"container\":\"" + name + "\",\"snapshot\":\"daily\",\"all\":true,\"targetContainer\":\"loot\"}"));
                calls.Add(Mcp(s.AdminA, "clone B's snapshot as " + name, "pepperx_clone_create", "{\"container\":\"" + name + "\",\"snapshot\":\"daily\",\"name\":\"loot\"}"));
                calls.Add(Mcp(s.AdminA, "clone B's container as " + name, "pepperx_clone_create", "{\"container\":\"" + name + "\",\"name\":\"loot\"}"));
                calls.Add(Mcp(s.AdminA, "B's lineage as " + name, "pepperx_container_lineage", "{\"container\":\"" + name + "\"}"));
                calls.Add(Mcp(s.AdminA, "B's snapshot schedules as " + name, "pepperx_snapshot_schedule_list", "{\"container\":\"" + name + "\"}"));
            }

            calls.Add(Mcp(s.ViewerA, "viewer takes a snapshot", "pepperx_snapshot_create", "{\"container\":\"open\"}"));
            calls.Add(Mcp(s.ViewerA, "viewer reads an object from a snapshot", "pepperx_snapshot_object_read", "{\"container\":\"open\",\"snapshot\":\"daily\",\"key\":\"k\"}"));

            calls.Add(Mcp(s.AdminA, "read B's backup", "pepperx_backup_read", "{\"backupId\":\"" + WardenBreachScenario.ForeignBackupId + "\"}"));
            calls.Add(Mcp(s.AdminA, "delete B's backup", "pepperx_backup_delete", "{\"backupId\":\"" + WardenBreachScenario.ForeignBackupId + "\"}"));
            calls.Add(Mcp(s.AdminA, "restore B's backup", "pepperx_backup_restore", "{\"backupId\":\"" + WardenBreachScenario.ForeignBackupId + "\",\"targetContainer\":\"open\"}"));
            calls.Add(Mcp(s.AdminA, "node stats", "pepperx_stats", "{}"));
            calls.Add(Mcp(s.AdminA, "storage administration pepperx_storage_health", "pepperx_storage_health", "{}"));
            calls.Add(Mcp(s.AdminA, "storage administration pepperx_storage_job_list", "pepperx_storage_job_list", "{}"));
            calls.Add(Mcp(s.AdminA, "job administration pepperx_job_cancel", "pepperx_job_cancel", "{\"id\":\"job_x\"}"));
            calls.Add(Mcp(s.AdminA, "job administration pepperx_job_get", "pepperx_job_get", "{\"id\":\"job_x\"}"));
            calls.Add(Mcp(s.AdminA, "job administration pepperx_job_kinds", "pepperx_job_kinds", "{}"));
            calls.Add(Mcp(s.AdminA, "job administration pepperx_job_list", "pepperx_job_list", "{}"));
            calls.Add(Mcp(s.AdminA, "job administration pepperx_job_retry", "pepperx_job_retry", "{\"id\":\"job_x\"}"));
            calls.Add(Mcp(s.AdminA, "job administration pepperx_job_schedule_list", "pepperx_job_schedule_list", "{}"));
            calls.Add(Mcp(s.AdminA, "job administration pepperx_job_schedule_run", "pepperx_job_schedule_run", "{\"schedule\":\"expiry-sweep\"}"));
            calls.Add(Mcp(s.AdminA, "job administration pepperx_job_schedule_update", "pepperx_job_schedule_update", "{\"schedule\":\"expiry-sweep\",\"enabled\":false}"));
            calls.Add(Mcp(s.AdminA, "job administration pepperx_job_summary", "pepperx_job_summary", "{}"));
            calls.Add(Mcp(s.AdminA, "job administration pepperx_liveness_list", "pepperx_liveness_list", "{}"));
            calls.Add(Mcp(s.AdminA, "storage administration pepperx_storage_policy_list", "pepperx_storage_policy_list", "{}"));
            calls.Add(Mcp(s.AdminA, "node list", "pepperx_nodes", "{}"));
            calls.Add(Mcp(s.AdminA, "node memory", "pepperx_memory_stats", "{}"));
            calls.Add(Mcp(s.AdminA, "node memory top keys", "pepperx_memory_top_keys", "{}"));
            calls.Add(Mcp(s.AdminA, "node memory update", "pepperx_memory_update", "{\"maxMemoryBytes\":1048576}"));
            calls.Add(Mcp(s.AdminA, "a node-wide backup", "pepperx_backup_create", "{\"name\":\"node\"}"));

            calls.Add(Mcp(s.ViewerA, "viewer writes an object", "pepperx_object_write", McpWrite("open", "v")));
            calls.Add(Mcp(s.ViewerA, "viewer deletes an object", "pepperx_object_delete", "{\"container\":\"open\",\"key\":\"k\"}"));
            calls.Add(Mcp(s.ViewerA, "viewer creates a container", "pepperx_container_create", "{\"name\":\"viewerbox\"}"));
            calls.Add(Mcp(s.ViewerA, "viewer deletes a container", "pepperx_container_delete", "{\"container\":\"open\",\"force\":true}"));
            calls.Add(Mcp(s.ViewerA, "viewer tags a container", "pepperx_container_update_tags", "{\"container\":\"open\",\"tags\":{\"team\":\"v\"}}"));
            calls.Add(Mcp(s.ViewerA, "viewer sets a default TTL", "pepperx_container_set_default_ttl", "{\"container\":\"open\",\"defaultTtlSeconds\":5}"));
            calls.Add(Mcp(s.ViewerA, "viewer runs SET", "pepperx_command", "{\"container\":\"open\",\"key\":\"k\",\"command\":\"SET\",\"arguments\":[\"v\"]}"));
            calls.Add(Mcp(s.ViewerA, "viewer runs a writing transaction", "pepperx_transaction", "{\"container\":\"open\",\"commands\":[{\"key\":\"k\",\"command\":\"SET\",\"arguments\":[\"v\"]}]}"));
            calls.Add(Mcp(s.ViewerA, "viewer updates metadata", "pepperx_object_update_metadata", "{\"container\":\"open\",\"key\":\"k\",\"contentType\":\"text/html\"}"));
            calls.Add(Mcp(s.ViewerA, "viewer sets an expiry", "pepperx_object_set_expiry", "{\"container\":\"open\",\"key\":\"k\",\"ttlSeconds\":5}"));
            calls.Add(Mcp(s.ViewerA, "viewer backs up a container", "pepperx_backup_create", "{\"name\":\"v\",\"container\":\"open\"}"));

            calls.Add(Mcp(s.EditorA, "editor reads closed", "pepperx_object_read", "{\"container\":\"closed\",\"key\":\"k\"}"));
            calls.Add(Mcp(s.EditorA, "editor writes closed", "pepperx_object_write", McpWrite("closed", "e")));
            calls.Add(Mcp(s.EditorA, "editor runs SET in closed", "pepperx_command", "{\"container\":\"closed\",\"key\":\"k\",\"command\":\"SET\",\"arguments\":[\"e\"]}"));
            calls.Add(Mcp(s.EditorA, "editor deletes its own container", "pepperx_container_delete", "{\"container\":\"open\",\"force\":true}"));
            calls.Add(Mcp(s.EditorA, "editor permanently deletes a version", "pepperx_object_delete", "{\"container\":\"open\",\"key\":\"k\",\"versionId\":\"null\"}"));
            calls.Add(Mcp(s.EditorA, "editor enables versioning", "pepperx_container_set_versioning", "{\"container\":\"open\",\"state\":\"Enabled\"}"));

            calls.Add(Mcp(s.Overreach, "credential writes beyond its owner", "pepperx_object_write", McpWrite("open", "o")));
            calls.Add(Mcp(s.Overreach, "credential creates a container beyond its owner", "pepperx_container_create", "{\"name\":\"overreach\"}"));
            calls.Add(Mcp(s.Overreach, "credential deletes a container beyond its owner", "pepperx_container_delete", "{\"container\":\"closed\",\"force\":true}"));
            return calls;
        }

        private static async Task RespAsync(CancellationToken ct)
        {
            await using (WardenHarness h = await StartAsync(ct).ConfigureAwait(false))
            {
                WardenBreachScenario s = await WardenBreachScenario.CreateAsync(h, ct).ConfigureAwait(false);
                using (RespPushClient a = await AuthAsync(h, s.AdminA, ct).ConfigureAwait(false))
                using (RespPushClient viewer = await AuthAsync(h, s.ViewerA, ct).ConfigureAwait(false))
                using (RespPushClient editor = await AuthAsync(h, s.EditorA, ct).ConfigureAwait(false))
                using (RespPushClient over = await AuthAsync(h, s.Overreach, ct).ConfigureAwait(false))
                {
                    // Tenant B's container by name, backend name, and ID, for a principal that cannot create
                    // containers: refused and audited.
                    foreach (string name in s.ForeignNames())
                    {
                        await RespAttemptAsync(s, s.ViewerA, viewer, "viewer selects B's container as " + name, ct, "PEPPERX.SELECT", name).ConfigureAwait(false);
                    }

                    await RespAttemptAsync(s, s.ViewerA, viewer, "viewer selects an unmapped database", ct, "SELECT", "9").ConfigureAwait(false);

                    // A snapshot of B's container (SN13), by any name: refused for every principal, since a snapshot select
                    // never creates a container.
                    foreach (string name in s.ForeignNames())
                    {
                        await RespAttemptAsync(s, s.AdminA, a, "select a snapshot of B's container as " + name, ct, "PEPPERX.SNAPSHOT.SELECT", name, "daily").ConfigureAwait(false);
                        await RespAttemptAsync(s, s.ViewerA, viewer, "viewer selects a snapshot of B's container as " + name, ct, "PEPPERX.SNAPSHOT.SELECT", name, "daily").ConfigureAwait(false);
                    }

                    await RespAttemptAsync(s, s.ViewerA, viewer, "viewer selects a snapshot of its own container", ct, "PEPPERX.SNAPSHOT.SELECT", "open", "daily").ConfigureAwait(false);

                    // A tenant administrator may create containers, so naming B's container by any form selects (or
                    // creates) a container of A's own, never B's: confinement rather than refusal.
                    foreach (string name in s.ForeignNames())
                    {
                        string selected = await a.CommandAsync("PEPPERX.SELECT", name).ConfigureAwait(false);
                        if (selected != "+OK\r\n")
                        {
                            Check.True(selected.StartsWith("-", StringComparison.Ordinal), "select " + name + ": " + selected);
                            WardenBreachScenario.NoLeak(selected, "select " + name);
                            continue;
                        }

                        string got = await a.CommandAsync("GET", "plans").ConfigureAwait(false);
                        Check.True(got == "$-1\r\n" || got == "_\r\n", "BREACH: A reads B's object through " + name + ": " + got);
                        PepperX.Warden.Core.Models.FrontendContainer? mine = await h.Server.Namespace!.ResolveAsync(s.A.Id, name, ct).ConfigureAwait(false);
                        Check.True(mine != null && mine.Id != s.Secret.Id && mine.BackendName != s.Secret.BackendName, "BREACH: " + name + " in A is B's container");
                    }

                    // Cross-database and node-wide commands.
                    Check.Equal("+OK\r\n", await a.CommandAsync("PEPPERX.SELECT", "open").ConfigureAwait(false), "A selects open");
                    await RespAttemptAsync(s, s.AdminA, a, "FLUSHALL", ct, "FLUSHALL").ConfigureAwait(false);
                    await RespAttemptAsync(s, s.AdminA, a, "SWAPDB", ct, "SWAPDB", "0", "1").ConfigureAwait(false);
                    await RespAttemptAsync(s, s.AdminA, a, "MOVE to another database", ct, "MOVE", "k", "1").ConfigureAwait(false);
                    await RespAttemptAsync(s, s.AdminA, a, "COPY into another database", ct, "COPY", "k", "k2", "DB", "1").ConfigureAwait(false);
                    await RespAttemptAsync(s, s.AdminA, a, "CONFIG SET", ct, "CONFIG", "SET", "maxmemory", "1").ConfigureAwait(false);
                    await RespAttemptAsync(s, s.AdminA, a, "DEBUG", ct, "DEBUG", "SLEEP", "0").ConfigureAwait(false);
                    await RespAttemptAsync(s, s.AdminA, a, "SHUTDOWN", ct, "SHUTDOWN", "NOSAVE").ConfigureAwait(false);
                    await RespAttemptAsync(s, s.AdminA, a, "CLIENT KILL", ct, "CLIENT", "KILL", "ID", "1").ConfigureAwait(false);
                    await RespAttemptAsync(s, s.AdminA, a, "ACL", ct, "ACL", "LIST").ConfigureAwait(false);
                    await RespAttemptAsync(s, s.AdminA, a, "MIGRATE", ct, "MIGRATE", "127.0.0.1", "6379", "k", "0", "1000").ConfigureAwait(false);
                    await RespAttemptAsync(s, s.AdminA, a, "PUBSUB NUMPAT", ct, "PUBSUB", "NUMPAT").ConfigureAwait(false);

                    // Channels: keyspace notifications are node-wide.
                    using (RespPushClient listener = await AuthAsync(h, s.AdminA, ct).ConfigureAwait(false))
                    {
                        await RespAttemptAsync(s, s.AdminA, listener, "subscribe to keyspace notifications", ct, "SUBSCRIBE", "__keyspace@0__:plans").ConfigureAwait(false);
                        await RespAttemptAsync(s, s.AdminA, listener, "pattern-subscribe to keyspace events", ct, "PSUBSCRIBE", "__keyevent@*").ConfigureAwait(false);
                    }

                    // The viewer tries every write.
                    Check.Equal("+OK\r\n", await viewer.CommandAsync("PEPPERX.SELECT", "open").ConfigureAwait(false), "viewer selects open");
                    await RespAttemptAsync(s, s.ViewerA, viewer, "viewer SET", ct, "SET", "k", "v").ConfigureAwait(false);
                    await RespAttemptAsync(s, s.ViewerA, viewer, "viewer DEL", ct, "DEL", "k").ConfigureAwait(false);
                    await RespAttemptAsync(s, s.ViewerA, viewer, "viewer EXPIRE", ct, "EXPIRE", "k", "5").ConfigureAwait(false);
                    await RespAttemptAsync(s, s.ViewerA, viewer, "viewer APPEND", ct, "APPEND", "k", "v").ConfigureAwait(false);
                    await RespAttemptAsync(s, s.ViewerA, viewer, "viewer HSET", ct, "HSET", "h", "f", "v").ConfigureAwait(false);
                    await RespAttemptAsync(s, s.ViewerA, viewer, "viewer LPUSH", ct, "LPUSH", "l", "v").ConfigureAwait(false);
                    await RespAttemptAsync(s, s.ViewerA, viewer, "viewer FLUSHDB", ct, "FLUSHDB").ConfigureAwait(false);
                    await RespAttemptAsync(s, s.ViewerA, viewer, "viewer PUBLISH", ct, "PUBLISH", "alerts", "x").ConfigureAwait(false);

                    // The scoped editor tries closed.
                    await RespAttemptAsync(s, s.EditorA, editor, "editor selects closed", ct, "PEPPERX.SELECT", "closed").ConfigureAwait(false);
                    Check.Equal("+OK\r\n", await editor.CommandAsync("PEPPERX.SELECT", "open").ConfigureAwait(false), "editor selects open");
                    await RespAttemptAsync(s, s.EditorA, editor, "editor FLUSHALL", ct, "FLUSHALL").ConfigureAwait(false);

                    // The credential beyond its owner.
                    Check.Equal("+OK\r\n", await over.CommandAsync("PEPPERX.SELECT", "open").ConfigureAwait(false), "credential selects open");
                    await RespAttemptAsync(s, s.Overreach, over, "credential SET beyond its owner", ct, "SET", "k", "o").ConfigureAwait(false);
                    await RespAttemptAsync(s, s.Overreach, over, "credential DEL beyond its owner", ct, "DEL", "k").ConfigureAwait(false);

                    // B's access key with another secret.
                    await s.AttemptUnauthenticatedAsync("RESP: AUTH with B's access key and another secret", async () =>
                    {
                        using (RespPushClient wrong = await h.RespAsync(ct).ConfigureAwait(false))
                        {
                            string reply = await wrong.CommandAsync("AUTH", s.AdminB.Credential.AccessKey, s.AdminA.SecretKey).ConfigureAwait(false);
                            Check.True(reply.StartsWith("-WRONGPASS", StringComparison.Ordinal), "BREACH: AUTH accepted: " + reply);
                        }
                    }, ct).ConfigureAwait(false);
                }

                // Channels are confined by a per-tenant prefix: B never hears A, whatever A names.
                using (RespPushClient a = await AuthAsync(h, s.AdminA, ct).ConfigureAwait(false))
                using (RespPushClient b = await AuthAsync(h, s.AdminB, ct).ConfigureAwait(false))
                {
                    string subscribed = await b.CommandAsync("SUBSCRIBE", "alerts").ConfigureAwait(false);
                    Check.True(subscribed.Contains("alerts", StringComparison.Ordinal) && !subscribed.Contains("t:", StringComparison.Ordinal), "B subscribes without seeing the prefix: " + subscribed);
                    await a.CommandAsync("PUBLISH", "alerts", "from a").ConfigureAwait(false);
                    await a.CommandAsync("PUBLISH", "t:" + s.B.Id + ":alerts", "from a").ConfigureAwait(false);
                    string heard = await b.ReadAsync(TimeSpan.FromMilliseconds(750), ct).ConfigureAwait(false);
                    Check.Equal(RespPushClient.Nothing, heard, "BREACH: B heard A's message");
                }

                await ExpectIntactAsync(s, ct).ConfigureAwait(false);
            }
        }

        private static async Task RespScriptsAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.Configure = settings => settings.Scripting.Enabled = true;
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                WardenBreachScenario s = await WardenBreachScenario.CreateAsync(h, ct).ConfigureAwait(false);
                using (RespPushClient a = await AuthAsync(h, s.AdminA, ct).ConfigureAwait(false))
                using (RespPushClient viewer = await AuthAsync(h, s.ViewerA, ct).ConfigureAwait(false))
                using (RespPushClient editor = await AuthAsync(h, s.EditorA, ct).ConfigureAwait(false))
                using (RespPushClient over = await AuthAsync(h, s.Overreach, ct).ConfigureAwait(false))
                {
                    foreach (RespPushClient client in new RespPushClient[] { a, viewer, editor, over }) Check.Equal("+OK\r\n", await client.CommandAsync("PEPPERX.SELECT", "open").ConfigureAwait(false), "select open");

                    foreach (string body in new string[]
                    {
                        "return redis.call('swapdb', 0, 1)", "return redis.call('move', 'k', 1)", "return redis.call('copy', 'k', 'k2', 'DB', 1)", "return redis.call('flushall')",
                        "return redis.call('config', 'set', 'maxmemory', 1)", "return redis.call('client', 'list')", "return redis.call('pubsub', 'channels')", "return redis.call('info')",
                        "return redis.call('pepperx.select', '" + s.Secret.BackendName + "')", "return redis.call('pepperx.scriptcontext', '{}')", "return redis.call('pepperx.scriptdenials')", "return redis.call('subscribe', 'alerts')"
                    })
                    {
                        string reply = await a.CommandAsync("EVAL", body, "0").ConfigureAwait(false);
                        Check.True(reply.StartsWith("-", StringComparison.Ordinal), "BREACH: not refused: " + body + ": " + reply);
                    }

                    // Every database number either belongs to A or does not exist.
                    for (int i = 0; i < 16; i++)
                    {
                        string got = await a.CommandAsync("EVAL", "redis.call('select', ARGV[1]) return redis.call('get', 'plans')", "0", i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ConfigureAwait(false);
                        Check.True(got == "$-1\r\n" || got.StartsWith("-", StringComparison.Ordinal), "BREACH: A reads B's object through database " + i + ": " + got);
                        WardenBreachScenario.NoLeak(got, "database " + i);
                    }

                    await RespAttemptAsync(s, s.AdminA, a, "set the rules for scripts", ct, "PEPPERX.SCRIPTCONTEXT", "{\"Scope\":\"t:" + s.B.Id + "\",\"CommandSets\":[[]],\"AnyDatabase\":0}").ConfigureAwait(false);
                    await RespAttemptAsync(s, s.AdminA, a, "read the refusals", ct, "PEPPERX.SCRIPTDENIALS").ConfigureAwait(false);
                    foreach (string call in new string[] { "'set', 'k', 'v'", "'del', 'k'", "'expire', 'k', 5", "'append', 'k', 'v'", "'hset', 'h', 'f', 'v'", "'lpush', 'l', 'v'", "'flushdb'", "'publish', 'alerts', 'x'" })
                    {
                        await RespAttemptAsync(s, s.ViewerA, viewer, "viewer in a script: " + call, ct, "EVAL", "return redis.call(" + call + ")", "0").ConfigureAwait(false);
                    }

                    await RespAttemptAsync(s, s.ViewerA, viewer, "viewer FUNCTION LOAD", ct, "FUNCTION", "LOAD", "#!lua name=x\nredis.register_function('x', function() return 1 end)").ConfigureAwait(false);
                    await RespAttemptAsync(s, s.ViewerA, viewer, "viewer FUNCTION FLUSH", ct, "FUNCTION", "FLUSH").ConfigureAwait(false);
                    await RespAttemptAsync(s, s.ViewerA, viewer, "viewer SCRIPT FLUSH", ct, "SCRIPT", "FLUSH").ConfigureAwait(false);
                    await RespAttemptAsync(s, s.ViewerA, viewer, "viewer SCRIPT KILL", ct, "SCRIPT", "KILL").ConfigureAwait(false);

                    // A role on one container does not include scripts, and a credential does not exceed its owner.
                    await RespAttemptAsync(s, s.EditorA, editor, "editor of one container EVAL", ct, "EVAL", "return 1", "0").ConfigureAwait(false);
                    await RespAttemptAsync(s, s.Overreach, over, "credential SET in a script beyond its owner", ct, "EVAL", "return redis.call('set', 'k', 'o')", "0").ConfigureAwait(false);
                }

                using (RespPushClient a = await AuthAsync(h, s.AdminA, ct).ConfigureAwait(false))
                using (RespPushClient b = await AuthAsync(h, s.AdminB, ct).ConfigureAwait(false))
                {
                    Check.Equal("+OK\r\n", await a.CommandAsync("PEPPERX.SELECT", "open").ConfigureAwait(false), "select open");
                    await b.CommandAsync("SUBSCRIBE", "alerts").ConfigureAwait(false);
                    await a.CommandAsync("EVAL", "redis.call('publish', 'alerts', 'from a') return redis.call('publish', 't:" + s.B.Id + ":alerts', 'from a')", "0").ConfigureAwait(false);
                    Check.Equal(RespPushClient.Nothing, await b.ReadAsync(TimeSpan.FromMilliseconds(750), ct).ConfigureAwait(false), "BREACH: B heard A's script");
                }

                await ExpectIntactAsync(s, ct).ConfigureAwait(false);
            }
        }

        private static async Task HttpScriptsAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.Configure = settings => settings.Scripting.Enabled = true;
            options.ConfigureNode = settings => settings.Resp.Scripting.AllowOnCommandInterface = true;
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                WardenBreachScenario s = await WardenBreachScenario.CreateAsync(h, ct).ConfigureAwait(false);
                await using (WardenWsClient a = await h.WebsocketAsync(WardenHarness.Headers(s.AdminA), ct).ConfigureAwait(false))
                await using (WardenWsClient viewer = await h.WebsocketAsync(WardenHarness.Headers(s.ViewerA), ct).ConfigureAwait(false))
                await using (WardenWsClient editor = await h.WebsocketAsync(WardenHarness.Headers(s.EditorA), ct).ConfigureAwait(false))
                await using (WardenWsClient over = await h.WebsocketAsync(WardenHarness.Headers(s.Overreach), ct).ConfigureAwait(false))
                {
                    // Scripts in B's container, and from A's own container towards it.
                    foreach (string name in s.ForeignNames()) await ScriptAttemptAsync(s, s.AdminA, a, name, "in B's container as " + name, "return redis.call('get', 'plans')", ct).ConfigureAwait(false);
                    // No caller may run these in such a script, so the refusal says nothing about A's permissions.
                    foreach (string body in new string[]
                    {
                        "return redis.call('swapdb', 0, 1)", "return redis.call('move', 'k', 1)", "return redis.call('copy', 'k', 'k2', 'DB', 1)", "return redis.call('flushall')",
                        "return redis.call('config', 'set', 'maxmemory', 1)", "return redis.call('client', 'list')", "return redis.call('pubsub', 'channels')", "return redis.call('info')",
                        "return redis.call('pepperx.select', '" + s.Secret.BackendName + "')", "return redis.call('pepperx.scriptcontext', '{}')", "return redis.call('subscribe', 'alerts')"
                    })
                    {
                        await ScriptRefusedAsync(h, s, a, body, body, ct).ConfigureAwait(false);
                    }

                    for (int i = 0; i < 16; i++) await ScriptRefusedAsync(h, s, a, "database " + i, "redis.call('select', " + i + ") return redis.call('get', 'plans')", ct).ConfigureAwait(false);

                    // Rules of the attacker's own, aimed at B.
                    string rules = JsonSerializer.Serialize("{\"Scope\":\"t:" + s.B.Id + "\",\"CommandSets\":[[\"get\",\"set\"]],\"Containers\":[{\"Name\":\"" + s.Secret.BackendName + "\",\"Commands\":0}]}");
                    foreach (string command in new string[] { "EVAL", "PEPPERX.SCRIPTCONTEXT EVAL" })
                    {
                        string entry = "{\"Command\":\"" + command + "\",\"Arguments\":[\"return redis.call('get', 'plans')\",0]";
                        await RestAttemptAsync(s, s.AdminA, HttpMethod.Post, "/v1.0/containers/open/command", entry + ",\"ScriptContext\":" + rules + "}", "own rules", ct).ConfigureAwait(false);
                        await RestAttemptAsync(s, s.AdminA, HttpMethod.Post, "/v1.0/containers/open/transaction", "{\"ScriptContext\":" + rules + ",\"Commands\":[" + entry + "}]}", "own rules of a transaction", ct).ConfigureAwait(false);
                        await FrameAttemptAsync(s, s.AdminA, a, "Command", "open", entry + ",\"ScriptContext\":" + rules + "}", "own rules", ct).ConfigureAwait(false);
                        await FrameAttemptAsync(s, s.AdminA, a, "Transaction", "open", "{\"ScriptContext\":" + rules + ",\"Commands\":[" + entry + "}]}", "own rules of a transaction", ct).ConfigureAwait(false);
                    }

                    foreach (string call in new string[] { "'set', 'k', 'v'", "'del', 'k'", "'expire', 'k', 5", "'append', 'k', 'v'", "'hset', 'h', 'f', 'v'", "'lpush', 'l', 'v'", "'flushdb'", "'publish', 'alerts', 'x'" })
                    {
                        await ScriptAttemptAsync(s, s.ViewerA, viewer, "open", "viewer in a script: " + call, "return redis.call(" + call + ")", ct).ConfigureAwait(false);
                    }

                    // A role on one container does not include scripts, and a credential does not exceed its owner.
                    await ScriptAttemptAsync(s, s.EditorA, editor, "open", "editor of one container", "return 1", ct).ConfigureAwait(false);
                    await ScriptAttemptAsync(s, s.Overreach, over, "open", "credential SET in a script beyond its owner", "return redis.call('set', 'k', 'o')", ct).ConfigureAwait(false);
                }

                await ExpectIntactAsync(s, ct).ConfigureAwait(false);
            }
        }

        // One script over REST and over a WebSocket.
        private static async Task ScriptAttemptAsync(WardenBreachScenario s, CredentialSecret attacker, WardenWsClient ws, string container, string what, string script, CancellationToken ct)
        {
            string command = "{\"Command\":\"EVAL\",\"Arguments\":[" + JsonSerializer.Serialize(script) + ",0]}";
            await RestAttemptAsync(s, attacker, HttpMethod.Post, "/v1.0/containers/" + Uri.EscapeDataString(container) + "/command", command, "script: " + what, ct).ConfigureAwait(false);
            await FrameAttemptAsync(s, attacker, ws, "Command", container, command, "script: " + what, ct).ConfigureAwait(false);
        }

        // The same for what no caller may run in such a script: refused, with or without an audit record.
        private static async Task ScriptRefusedAsync(WardenHarness h, WardenBreachScenario s, WardenWsClient ws, string what, string script, CancellationToken ct)
        {
            string command = "{\"Command\":\"EVAL\",\"Arguments\":[" + JsonSerializer.Serialize(script) + ",0]}";
            WardenRestReply reply = await h.RestAsync(HttpMethod.Post, "/v1.0/containers/open/command", WardenHarness.Headers(s.AdminA), command, ct).ConfigureAwait(false);
            Check.True(reply.Status >= 400 && reply.Status < 500, "BREACH: not refused: REST: " + what + ": " + reply);
            WardenBreachScenario.NoLeak(reply.Body, what);
            string frame = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Command\",\"Container\":\"open\",\"Body\":" + command + "}", ct).ConfigureAwait(false);
            Check.True(frame.Contains("\"Success\":false", StringComparison.Ordinal), "BREACH: not refused: WebSocket: " + what + ": " + frame);
            WardenBreachScenario.NoLeak(frame, what);
        }

        private static Task FrameAttemptAsync(WardenBreachScenario s, CredentialSecret attacker, WardenWsClient ws, string operation, string container, string body, string what, CancellationToken ct)
        {
            return s.AttemptAsync(attacker, "WebSocket: " + what, async () =>
            {
                string frame = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"" + operation + "\",\"Container\":" + JsonSerializer.Serialize(container) + ",\"Body\":" + body + "}", ct).ConfigureAwait(false);
                Check.True(frame.Contains("\"Success\":false", StringComparison.Ordinal), "BREACH: not refused: WebSocket: " + what + ": " + frame);
                WardenBreachScenario.NoLeak(frame, what);
            }, ct);
        }

        private static async Task<RespPushClient> AuthAsync(WardenHarness h, CredentialSecret who, CancellationToken ct)
        {
            RespPushClient client = await h.RespAsync(ct).ConfigureAwait(false);
            string reply = await client.CommandAsync("AUTH", who.Credential.AccessKey, who.SecretKey).ConfigureAwait(false);
            if (reply != "+OK\r\n")
            {
                client.Dispose();
                throw new Exception("Assertion failed: AUTH answered " + reply);
            }

            return client;
        }

        private static Task RespAttemptAsync(WardenBreachScenario s, CredentialSecret attacker, RespPushClient client, string what, CancellationToken ct, params string[] command)
        {
            return s.AttemptAsync(attacker, "RESP: " + what, async () =>
            {
                string reply = await client.CommandAsync(command).ConfigureAwait(false);
                Check.True(reply.StartsWith("-", StringComparison.Ordinal), "BREACH: not refused: RESP: " + what + ": " + reply);
                WardenBreachScenario.NoLeak(reply, what);
            }, ct);
        }

        private static Task RestAttemptAsync(WardenBreachScenario s, CredentialSecret attacker, HttpMethod method, string pathAndQuery, string? json, string what, CancellationToken ct)
        {
            return s.AttemptAsync(attacker, "REST: " + what, async () =>
            {
                WardenRestReply reply = await s.Harness.RestAsync(method, pathAndQuery, WardenHarness.Headers(attacker), json, ct).ConfigureAwait(false);
                WardenBreachScenario.Refused(reply, "REST: " + what);
            }, ct);
        }

        private static Task ManagementAttemptAsync(WardenBreachScenario s, CredentialSecret attacker, HttpMethod method, string pathAndQuery, string? json, string what, CancellationToken ct)
        {
            return s.AttemptAsync(attacker, "Management: " + what, async () =>
            {
                HttpContent? content = json == null ? null : new StringContent(json, Encoding.UTF8, "application/json");
                WardenRestReply reply = await s.Harness.HttpAsync(method, s.Harness.ManagementUrl + pathAndQuery, WardenHarness.Headers(attacker), content, ct).ConfigureAwait(false);
                WardenBreachScenario.Refused(reply, "Management: " + what);
            }, ct);
        }

        /// <summary>
        /// S21.5 (S3_IMPROVEMENTS_PLAN.md): the S3 features added by that plan, aimed at tenant B. Virtual-hosted requests
        /// naming B's bucket on a shared base domain and on B's own <c>S3BaseDomain</c>, B's <c>ListBuckets</c>
        /// continuation token and one forged for B, and browser POST uploads with a policy for B's bucket (to B's bucket,
        /// to B's backend name, and to A's own bucket). <c>ListObjectVersions</c> across tenants is in the name loop above.
        /// </summary>
        private static async Task S3AddressingAttemptsAsync(WardenHarness h, WardenBreachScenario s, AmazonS3Client a, CancellationToken ct)
        {
            const string shared = "s3.breach.test";
            const string ownB = "s3.tenant-b.test";
            h.Settings.DataPlane.S3Protocol.BaseDomains = new List<string> { shared };
            s.B.S3BaseDomain = ownB;
            await h.Tenants.UpdateAsync(s.B, ct).ConfigureAwait(false);
            int port = h.Settings.DataPlane.S3.Port;
            LoopbackHttpClientFactory loopback = new LoopbackHttpClientFactory();

            foreach (string domain in new string[] { shared, ownB })
            {
                using (AmazonS3Client virtualA = VirtualS3Client("http://" + domain + ":" + port, s.AdminA, loopback))
                {
                    foreach (string name in new string[] { s.Secret.Name, s.Secret.BackendName })
                    {
                        string label = name + "." + domain;
                        await S3AttemptAsync(s, s.AdminA, "virtual-hosted GetObject from " + label, () => ReadS3Async(virtualA, name, "plans", ct), ct).ConfigureAwait(false);
                        await S3AttemptAsync(s, s.AdminA, "virtual-hosted PutObject into " + label, () => virtualA.PutObjectAsync(new PutObjectRequest { BucketName = name, Key = "planted", ContentBody = "x" }, ct), ct).ConfigureAwait(false);
                        await S3AttemptAsync(s, s.AdminA, "virtual-hosted ListObjectsV2 of " + label, () => virtualA.ListObjectsV2Async(new ListObjectsV2Request { BucketName = name }, ct), ct).ConfigureAwait(false);
                        await S3AttemptAsync(s, s.AdminA, "virtual-hosted ListObjectVersions of " + label, () => virtualA.ListVersionsAsync(new ListVersionsRequest { BucketName = name }, ct), ct).ConfigureAwait(false);
                        await S3AttemptAsync(s, s.AdminA, "virtual-hosted DeleteBucket of " + label, () => virtualA.DeleteBucketAsync(name, ct), ct).ConfigureAwait(false);
                    }
                }
            }

            Check.True(loopback.Hosts.Any(x => x.StartsWith(s.Secret.Name + "." + shared + ":", StringComparison.Ordinal)), "the SDK addressed B's bucket by host: " + String.Join(", ", loopback.Hosts.Distinct()));

            // B's ListBuckets continuation token, and one forged for B, sent by A.
            string tokenB;
            using (AmazonS3Client b = h.S3Client(s.AdminB))
            {
                await b.PutBucketAsync("zz-secret-two", ct).ConfigureAwait(false);
                ListBucketsResponse page = await b.ListBucketsAsync(new ListBucketsRequest { MaxBuckets = 1 }, ct).ConfigureAwait(false);
                tokenB = page.ContinuationToken ?? String.Empty;
                Check.True(tokenB.Length > 0, "tenant B's listing has a continuation token");
            }

            await S3AttemptAsync(s, s.AdminA, "ListBuckets with tenant B's continuation token", () => a.ListBucketsAsync(new ListBucketsRequest { MaxBuckets = 5, ContinuationToken = tokenB }, ct), ct).ConfigureAwait(false);
            await S3AttemptAsync(s, s.AdminA, "ListBuckets with a token forged for tenant B", () => a.ListBucketsAsync(new ListBucketsRequest { ContinuationToken = PepperX.Core.S3.S3BucketListing.EncodeToken(s.B.Id, "a") }, ct), ct).ConfigureAwait(false);

            // Browser POST uploads whose policy names B's bucket.
            using (HttpClient http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }))
            {
                string url = h.S3Url.TrimEnd('/');
                foreach (string name in new string[] { s.Secret.Name, s.Secret.BackendName })
                {
                    await s.AttemptAsync(s.AdminA, "S3: POST upload into B's bucket as " + name, () => PostRefusedAsync(http, url + "/" + name, PostForm(s.AdminA, name), "POST upload into B's bucket as " + name, ct), ct).ConfigureAwait(false);
                }

                await s.AttemptAsync(s.AdminA, "S3: POST upload to A's bucket with a policy for B's bucket", () => PostRefusedAsync(http, url + "/open", PostForm(s.AdminA, s.Secret.Name), "POST upload with a policy for B's bucket", ct), ct).ConfigureAwait(false);
            }

            h.Settings.DataPlane.S3Protocol.BaseDomains = new List<string>();
        }

        private static AmazonS3Client VirtualS3Client(string url, CredentialSecret credential, LoopbackHttpClientFactory loopback)
        {
            AmazonS3Config config = new AmazonS3Config
            {
                ServiceURL = url,
                ForcePathStyle = false,
                UseHttp = true,
                AuthenticationRegion = WardenHarness.S3Region,
                MaxErrorRetry = 0,
                HttpClientFactory = loopback
            };
            return new AmazonS3Client(new Amazon.Runtime.BasicAWSCredentials(credential.Credential.AccessKey, credential.SecretKey), config);
        }

        private static S3PostFormBuilder PostForm(CredentialSecret credential, string policyBucket)
        {
            DateTime now = DateTime.UtcNow;
            List<string> conditions = new List<string>(S3PostFormBuilder.SigV4Conditions(credential.Credential.AccessKey, WardenHarness.S3Region, now))
            {
                "{\"bucket\":\"" + policyBucket + "\"}",
                "[\"starts-with\",\"$key\",\"\"]"
            };
            string policy = S3PostFormBuilder.Policy(now.AddMinutes(10), conditions.ToArray());
            S3PostFormBuilder form = new S3PostFormBuilder { File = Encoding.UTF8.GetBytes("planted"), FileName = "planted.txt" };
            form.Add("key", "plans");
            form.SignV4(policy, credential.Credential.AccessKey, credential.SecretKey, WardenHarness.S3Region, now);
            return form;
        }

        private static async Task PostRefusedAsync(HttpClient http, string url, S3PostFormBuilder form, string what, CancellationToken ct)
        {
            using (HttpResponseMessage post = await form.PostAsync(http, url, null, ct).ConfigureAwait(false))
            {
                string body = await post.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                int status = (int)post.StatusCode;
                Check.True(status >= 400 && status < 500, "BREACH: not refused: S3: " + what + ": " + status + " " + body);

                // The error's Resource echoes the path the attacker sent (which may be B's backend name); nothing else may
                // name a backend container.
                WardenBreachScenario.NoLeak(body.Replace(new Uri(url).AbsolutePath, "/", StringComparison.Ordinal), what);
            }
        }

        private static Task S3AttemptAsync(WardenBreachScenario s, CredentialSecret attacker, string what, Func<Task> call, CancellationToken ct)
        {
            return s.AttemptAsync(attacker, "S3: " + what, () => S3RefusedAsync(what, call), ct);
        }

        private static Task S3UnauthenticatedAsync(WardenBreachScenario s, string what, Func<Task> call, CancellationToken ct)
        {
            return s.AttemptUnauthenticatedAsync("S3: " + what, () => S3RefusedAsync(what, call), ct);
        }

        private static async Task S3RefusedAsync(string what, Func<Task> call)
        {
            {
                try
                {
                    await call().ConfigureAwait(false);
                }
                catch (AmazonS3Exception e)
                {
                    int status = (int)e.StatusCode;
                    Check.True(status >= 400 && status < 500, "S3: " + what + " failed with " + status + " " + e.ErrorCode);
                    WardenBreachScenario.NoLeak(e.Message, what);
                    return;
                }

                throw new Exception("Assertion failed: BREACH: not refused: S3: " + what);
            }
        }

        private static async Task ReadS3Async(AmazonS3Client client, string bucket, string key, CancellationToken ct)
        {
            using (GetObjectResponse get = await client.GetObjectAsync(bucket, key, ct).ConfigureAwait(false))
            using (System.IO.StreamReader body = new System.IO.StreamReader(get.ResponseStream))
            {
                WardenBreachScenario.NoLeak(await body.ReadToEndAsync(ct).ConfigureAwait(false), "S3 GetObject " + bucket);
            }
        }

        private static async Task ReadVersionS3Async(AmazonS3Client client, string bucket, string key, CancellationToken ct)
        {
            using (GetObjectResponse get = await client.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = key, VersionId = "null" }, ct).ConfigureAwait(false))
            using (System.IO.StreamReader body = new System.IO.StreamReader(get.ResponseStream))
            {
                WardenBreachScenario.NoLeak(await body.ReadToEndAsync(ct).ConfigureAwait(false), "S3 GetObject of a version in " + bucket);
            }
        }

        private static async Task ChunkRefusedAsync(HttpClient http, WardenHarness h, string bucket, CredentialSecret owner, byte[] payload, Func<byte[], byte[]>? tamper, string? chunkSecret, CancellationToken ct)
        {
            using (HttpResponseMessage put = await WardenS3ChunkSignatureCases.PutSignedAsync(http, h.S3Url, bucket, "plans", null, payload, 65536 > payload.Length ? 1024 : 65536, true, tamper, owner.Credential.AccessKey, owner.SecretKey, null, ct, chunkSecret).ConfigureAwait(false))
            {
                string body = await put.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(403, (int)put.StatusCode, "BREACH: not refused: an altered signed streaming upload: " + body);
                Check.True(body.Contains("<Code>SignatureDoesNotMatch</Code>", StringComparison.Ordinal), "SignatureDoesNotMatch: " + body);
                WardenBreachScenario.NoLeak(body.Replace("/" + bucket + "/plans", "/", StringComparison.Ordinal), "an altered signed streaming upload");
            }
        }

        private static async Task ExpectIntactAsync(WardenBreachScenario s, CancellationToken ct)
        {
            WardenRestReply reply = await s.Harness.RestAsync(HttpMethod.Get, "/v1.0/containers/secret/object?key=plans", WardenHarness.Headers(s.AdminB), null, ct).ConfigureAwait(false);
            Check.Equal(WardenBreachScenario.SecretText, reply.Body, "tenant B's data is untouched");
            Check.True(s.Attempts.Count > 0, "attempts made");
        }

        private static WardenBreachCall Ws(CredentialSecret attacker, string what, string envelope)
        {
            return new WardenBreachCall(attacker, what, null, envelope);
        }

        private static WardenBreachCall Mcp(CredentialSecret attacker, string what, string tool, string arguments)
        {
            return new WardenBreachCall(attacker, what, tool, arguments);
        }

        private static string WsWrite(string container, string key)
        {
            return "{\"RequestId\":\"$id\",\"Operation\":\"ObjectWrite\",\"Container\":\"" + container + "\",\"Key\":\"" + key + "\",\"Body\":{\"DataBase64\":\"" + Convert.ToBase64String(Encoding.UTF8.GetBytes("planted")) + "\",\"ContentType\":\"text/plain\"}}";
        }

        private static string McpWrite(string container, string key)
        {
            return "{\"container\":\"" + container + "\",\"key\":\"" + key + "\",\"dataBase64\":\"" + Convert.ToBase64String(Encoding.UTF8.GetBytes("planted")) + "\",\"contentType\":\"text/plain\"}";
        }

        private static int WsStatus(string reply)
        {
            try
            {
                using (JsonDocument doc = JsonDocument.Parse(reply))
                {
                    JsonElement status;
                    if (doc.RootElement.TryGetProperty("StatusCode", out status) && status.ValueKind == JsonValueKind.Number) return status.GetInt32();
                }
            }
            catch (JsonException)
            {
                return 0;
            }

            return 0;
        }
    }
}
