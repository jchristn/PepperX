namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Client;
    using OpenCIFS.Protocol;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server.DataPlane.Smb;
    using PepperX.Warden.Server.Settings;
    using Test.Shared.FileProtocols;
    using Touchstone.Core;

    /// <summary>
    /// Warden's SMB data plane (archive/FILE_PROTOCOLS_PLAN.md FP10) with the OpenCIFS client: sign-in, tenant policy, RBAC, isolation,
    /// share modes and locks, and what is audited.
    /// </summary>
    public static class WardenSmbSuite
    {
        private const string _SuiteId = "WardenSmb";
        private const string _SmbPassword = "a separate smb password";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>The suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden SMB data plane (FP10)",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "ScopeMap", "Every SMB operation classifies to its RBAC row; unknown operations are unmapped", _ => ScopeMapAsync()),
                    new TestCaseDescriptor(_SuiteId, "SignIn", "An access key with its secret and a user ID with its SMB password sign in; a wrong secret, an unknown name, the login password, and a DirectHeader credential do not, and each refusal is audited with the client's address", SignInAsync),
                    new TestCaseDescriptor(_SuiteId, "Files", "Create, write, read, list, rename, replace, set attributes, truncate, and delete reach the node and show over REST, in SMB 3.1.1 and 2.0.2", FilesAsync),
                    new TestCaseDescriptor(_SuiteId, "Roles", "Roles decide: a viewer reads and is refused every change, each audited; a credential scoped to one container connects only that one", RolesAsync),
                    new TestCaseDescriptor(_SuiteId, "Readers", "A caller who may only read cannot hold up writers: its share mode and oplock do not count and its locks are refused, on a connection that stays usable", ReadersAsync),
                    new TestCaseDescriptor(_SuiteId, "Locks", "Editors on two connections see each other's share modes and byte-range locks; closing or disconnecting releases them", LocksAsync),
                    new TestCaseDescriptor(_SuiteId, "Deletes", "Deleting needs Object:Delete, however it is asked for, and runs when the last handle closes even when a reader holds it", DeletesAsync),
                    new TestCaseDescriptor(_SuiteId, "TenantPolicy", "A tenant without SMB, or without the method, refuses the sign-in; required encryption refuses an SMB 3 client that does not encrypt and serves SMB 2.1 signed; turning SMB off ends sessions", TenantPolicyAsync),
                    new TestCaseDescriptor(_SuiteId, "Encryption", "A tenant that never chose a policy serves an SMB 3 client that cannot encrypt, signed, also when it signs in again, and encrypts one that can; choosing required ends the first and keeps the second", EncryptionAsync),
                    new TestCaseDescriptor(_SuiteId, "CrossTenant", "Another tenant's container answers exactly as a missing one, by name, backend name, and ID; a connection serves one tenant", CrossTenantAsync),
                    new TestCaseDescriptor(_SuiteId, "Revoked", "Disabling a credential, removing an SMB password, removing a role, and deleting a container reach open sessions, and drop their locks", RevokedAsync),
                    new TestCaseDescriptor(_SuiteId, "Dialects", "DataPlane.Smb.MinDialect 3.0 refuses SMB 2 clients", DialectsAsync),
                    new TestCaseDescriptor(_SuiteId, "RateLimit", "Repeated wrong secrets are rate limited by client address", RateLimitAsync),
                    new TestCaseDescriptor(_SuiteId, "ProxyProtocol", "Behind a load balancer that sends PROXY v1 or v2 headers, the audit log and the limit on failed sign-ins use each client's address; a header from an address that is not trusted ends the connection", ProxyProtocolAsync),
                    new TestCaseDescriptor(_SuiteId, "History", "Request history has one entry per connection with its requests and refusals, and one for a connection that never signed in", HistoryAsync)
                });
        }

        private static Task ScopeMapAsync()
        {
            Row("TREE_CONNECT", ResourceTypeEnum.Container, OperationTypeEnum.Read);
            foreach (string name in new[] { "CREATE:Open", "READ", "QUERY_DIRECTORY", "QUERY_INFO" }) Row(name, ResourceTypeEnum.Object, OperationTypeEnum.Read);
            Row("SNAPSHOT", ResourceTypeEnum.SnapshotContent, OperationTypeEnum.Read);
            Row("CREATE:New", ResourceTypeEnum.Object, OperationTypeEnum.Create);
            foreach (string name in new[] { "CREATE:Write", "CREATE:Share", "WRITE", "FLUSH", "LOCK", "SET_INFO", "SET_INFO:Rename" }) Row(name, ResourceTypeEnum.Object, OperationTypeEnum.Update);
            foreach (string name in new[] { "SET_INFO:Delete", "SET_INFO:Replace" }) Row(name, ResourceTypeEnum.Object, OperationTypeEnum.Delete);
            Check.False(OperationScopeMap.ClassifySmb("NOPE").IsMapped, "an unknown operation is unmapped");
            Check.False(OperationScopeMap.ClassifySmb(null).IsMapped, "no operation is unmapped");
            return Task.CompletedTask;
        }

        private static void Row(string operation, ResourceTypeEnum resource, OperationTypeEnum type)
        {
            OperationScope scope = OperationScopeMap.ClassifySmb(operation);
            Check.True(scope.IsMapped && scope.ResourceType == resource && scope.OperationType == type, operation + " is " + resource + ":" + type);
        }

        private static async Task SignInAsync(CancellationToken ct)
        {
            await using (WardenSmbFixture f = await WardenSmbFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                Tenant a = await h.TenantAsync("smb-a", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(a.Id, "admin@smb-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                await f.ContainerAsync(admin, "open", ct).ConfigureAwait(false);
                await f.PutAsync(admin, "open", "k", "v", ct).ConfigureAwait(false);
                await f.SmbAsync(a.Id, true, true, true, SmbEncryptionEnum.Required, ct).ConfigureAwait(false);

                // A credential of its own: use is audited once in a while for each one, whatever the protocol.
                CredentialSecret fresh = await h.CredentialAsync(a.Id, "fresh@smb-a.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                await using (SmbTestClient c = await f.ConnectAsync(fresh, "open", ct).ConfigureAwait(false)) Check.Equal("v", await TextAsync(c, "k", ct).ConfigureAwait(false), "an access key reads");
                AuditRecord? ok = await f.AuditedAsync(a.Id, AuditEventTypeEnum.CredentialUsed, String.Empty, ct).ConfigureAwait(false);
                Check.NotNull(ok, "the sign-in is audited");
                Check.Equal("127.0.0.1", ok!.SourceIp, "with the client's address");

                User user = await h.UserAsync(a.Id, "ada@smb-a.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false);
                await RefusedSignInAsync(f, user.Id, _SmbPassword, "a user without an SMB password", ct).ConfigureAwait(false);
                await f.ManageAsync(HttpMethod.Put, "/v1.0/tenants/" + a.Id + "/users/" + user.Id + "/smb-password", "{\"password\":\"" + _SmbPassword + "\"}", 200, ct).ConfigureAwait(false);
                await using (SmbTestClient c = await SmbTestClient.ConnectAsync(f.Port, "open", user.Id, _SmbPassword, ct).ConfigureAwait(false)) Check.Equal("v", await TextAsync(c, "k", ct).ConfigureAwait(false), "an SMB password reads");
                await RefusedSignInAsync(f, user.Id, WardenHarness.Password, "the login password", ct).ConfigureAwait(false);

                await RefusedSignInAsync(f, admin.Credential.AccessKey, "not the secret", "a wrong secret", ct).ConfigureAwait(false);
                AuditRecord? wrong = await f.AuditedAsync(a.Id, AuditEventTypeEnum.AuthFailure, "wrong password", ct).ConfigureAwait(false);
                Check.NotNull(wrong, "OpenCIFS's diagnostic for a failed sign-in is recognized, so a wrong secret is audited");
                Check.Equal("127.0.0.1", wrong!.SourceIp, "with the client's address");
                await RefusedSignInAsync(f, "nosuchaccesskey", "whatever it is", "an unknown name", ct).ConfigureAwait(false);
                Check.NotNull(await f.AuditedAsync(null, AuditEventTypeEnum.AuthFailure, "unknown access key", ct).ConfigureAwait(false), "an unknown name is audited");

                CredentialSecret direct = await h.Credentials.CreateAsync(a.Id, user.Id, "direct", AuthModeEnum.DirectHeader, null, ct).ConfigureAwait(false);
                await RefusedSignInAsync(f, direct.Credential.AccessKey, direct.SecretKey, "a credential that may not sign", ct).ConfigureAwait(false);
            }
        }

        private static async Task FilesAsync(CancellationToken ct)
        {
            await using (WardenSmbFixture f = await WardenSmbFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                Tenant a = await h.TenantAsync("smb-a", ct).ConfigureAwait(false);
                CredentialSecret editor = await h.CredentialAsync(a.Id, "admin@smb-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                await f.ContainerAsync(editor, "open", ct).ConfigureAwait(false);
                await f.SmbAsync(a.Id, true, true, false, SmbEncryptionEnum.Preferred, ct).ConfigureAwait(false);
                foreach (SmbDialect dialect in new[] { SmbDialect.Smb311, SmbDialect.Smb2002 })
                {
                    string root = "d" + dialect;
                    await using (SmbTestClient c = await f.ConnectAsync(editor, "OPEN", ct, dialect).ConfigureAwait(false))
                    {
                        await c.Share.Directories.CreateAsync(root, ct).ConfigureAwait(false);
                        byte[] big = new byte[3 * 1024 * 1024 + 17];
                        new Random(7).NextBytes(big);
                        await c.WriteAtAsync(root + "/big.bin", 0, big, ct).ConfigureAwait(false);
                        byte[] back = await c.Share.Files.ReadAllBytesAsync(root + "\\big.bin", ct).ConfigureAwait(false);
                        Check.Equal(Convert.ToBase64String(big), Convert.ToBase64String(back), "3 MiB round-trip");
                        await c.WriteAtAsync(root + "/a.txt", 0, Encoding.UTF8.GetBytes("first draft"), ct).ConfigureAwait(false);
                        await c.WriteAtAsync(root + "/a.txt", 6, Encoding.UTF8.GetBytes("DRAFT"), ct).ConfigureAwait(false);
                        Check.Equal("first DRAFT", (await f.GetAsync(editor, "open", root + "/a.txt", ct).ConfigureAwait(false)).Body, "an edit in place shows over REST");

                        OpenCifsClientOpenHandle open = await c.OpenAsync(root + "/a.txt", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
                        await c.Connection.WriteAsync(open, Encoding.UTF8.GetBytes(" two"), 11, ct).ConfigureAwait(false);
                        Check.Equal("first DRAFT two", await TextAsync(c, root + "\\a.txt", ct).ConfigureAwait(false), "a second handle reads writes not flushed yet");
                        await c.Connection.SetEndOfFileAsync(open, 5, ct).ConfigureAwait(false);
                        await c.Connection.CloseAsync(open, false, ct).ConfigureAwait(false);
                        Check.Equal("first", (await f.GetAsync(editor, "open", root + "/a.txt", ct).ConfigureAwait(false)).Body, "a truncation shows over REST");

                        await c.Share.Files.RenameAsync(root + "\\a.txt", root + "\\b.txt", false, ct).ConfigureAwait(false);
                        await c.WriteAtAsync(root + "/c.txt", 0, Encoding.UTF8.GetBytes("c"), ct).ConfigureAwait(false);
                        await WardenSmbFixture.RefusedAsync(() => c.Share.Files.RenameAsync(root + "\\b.txt", root + "\\c.txt", false, ct), NtStatus.ObjectNameCollision, "a rename onto a name without replace").ConfigureAwait(false);
                        await c.Share.Files.RenameAsync(root + "\\b.txt", root + "\\c.txt", true, ct).ConfigureAwait(false);
                        Check.Equal("first", await TextAsync(c, root + "\\c.txt", ct).ConfigureAwait(false), "a replacing rename");
                        List<string> names = new List<string>();
                        foreach (OpenCifsClientDirectoryEntry entry in await c.Share.Directories.EnumerateAsync(root, null, ct).ConfigureAwait(false)) names.Add(entry.FileName);
                        names.RemoveAll(n => n == "." || n == "..");
                        names.Sort(StringComparer.Ordinal);
                        Check.Equal("big.bin,c.txt", String.Join(",", names), "listing");
                        await WardenSmbFixture.RefusedAsync(() => c.Share.Directories.DeleteAsync(root, ct), NtStatus.DirectoryNotEmpty, "a folder that is not empty").ConfigureAwait(false);
                        await c.Share.Files.DeleteAsync(root + "\\c.txt", ct).ConfigureAwait(false);
                        await c.Share.Files.DeleteAsync(root + "\\big.bin", ct).ConfigureAwait(false);
                        await c.Share.Directories.DeleteAsync(root, ct).ConfigureAwait(false);
                        Check.Equal(404, (await f.GetAsync(editor, "open", root + "/c.txt", ct).ConfigureAwait(false)).Status, "a delete shows over REST");
                        await WardenSmbFixture.RefusedAsync(() => TextAsync(c, "nope.txt", ct), NtStatus.ObjectNameNotFound, "a missing file").ConfigureAwait(false);
                    }
                }

                Check.True(await TestWait.UntilAsync(() => h.Server.Smb!.State.Count == 0, ct, TimeSpan.FromSeconds(10)).ConfigureAwait(false), "closed files leave no state");
            }
        }

        private static async Task RolesAsync(CancellationToken ct)
        {
            await using (WardenSmbFixture f = await WardenSmbFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                Tenant a = await h.TenantAsync("smb-a", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(a.Id, "admin@smb-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                string openId = await f.ContainerAsync(admin, "open", ct).ConfigureAwait(false);
                await f.ContainerAsync(admin, "closed", ct).ConfigureAwait(false);
                await f.PutAsync(admin, "open", "k", "v", ct).ConfigureAwait(false);
                await f.SmbAsync(a.Id, true, true, false, SmbEncryptionEnum.Required, ct).ConfigureAwait(false);

                CredentialSecret viewer = await h.CredentialAsync(a.Id, "viewer@smb-a.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                await using (SmbTestClient c = await f.ConnectAsync(viewer, "open", ct).ConfigureAwait(false))
                {
                    Check.Equal("v", await TextAsync(c, "k", ct).ConfigureAwait(false), "a viewer reads");
                    Dictionary<string, Func<Task>> attempts = new Dictionary<string, Func<Task>>
                    {
                        { "creates a file", () => c.OpenAsync("new", SmbTestClient.ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Create, ct) },
                        { "makes a folder", () => c.Share.Directories.CreateAsync("dir", ct) },
                        { "opens to write", () => c.OpenAsync("k", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct) },
                        { "truncates", () => c.OpenAsync("k", SmbTestClient.ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Overwrite, ct) },
                        { "deletes", () => c.Share.Files.DeleteAsync("k", ct) },
                        { "renames", () => c.Share.Files.RenameAsync("k", "moved", false, ct) }
                    };
                    foreach (KeyValuePair<string, Func<Task>> attempt in attempts)
                    {
                        long before = await h.FailuresAsync(viewer.Credential.Id, ct).ConfigureAwait(false);
                        await WardenSmbFixture.RefusedAsync(attempt.Value, NtStatus.AccessDenied, "a viewer " + attempt.Key).ConfigureAwait(false);
                        await h.ExpectAuditedAsync(viewer.Credential.Id, before, "a viewer " + attempt.Key, ct).ConfigureAwait(false);
                    }

                    Check.Equal("v", await TextAsync(c, "k", ct).ConfigureAwait(false), "nothing changed");
                    await WardenSmbFixture.RefusedAsync(() => TextAsync(c, "new", ct), NtStatus.ObjectNameNotFound, "a refused create left nothing").ConfigureAwait(false);
                }

                CredentialSecret scoped = await h.CredentialAsync(a.Id, "scoped@smb-a.example", BuiltInRoles.Editor, openId, ct).ConfigureAwait(false);
                await using (SmbTestClient c = await f.ConnectAsync(scoped, "open", ct).ConfigureAwait(false)) await c.WriteAtAsync("scoped", 0, Encoding.UTF8.GetBytes("s"), ct).ConfigureAwait(false);
                long failures = await h.FailuresAsync(scoped.Credential.Id, ct).ConfigureAwait(false);
                await WardenSmbFixture.RefusedAsync(() => f.ConnectAsync(scoped, "closed", ct), NtStatus.AccessDenied, "a container the credential has no role on").ConfigureAwait(false);
                await h.ExpectAuditedAsync(scoped.Credential.Id, failures, "a refused share", ct).ConfigureAwait(false);
            }
        }

        private static async Task ReadersAsync(CancellationToken ct)
        {
            await using (WardenSmbFixture f = await WardenSmbFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                Tenant a = await h.TenantAsync("smb-a", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(a.Id, "admin@smb-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                CredentialSecret viewer = await h.CredentialAsync(a.Id, "viewer@smb-a.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                await f.ContainerAsync(admin, "open", ct).ConfigureAwait(false);
                await f.PutAsync(admin, "open", "k", "v", ct).ConfigureAwait(false);
                await f.SmbAsync(a.Id, true, true, false, SmbEncryptionEnum.Required, ct).ConfigureAwait(false);
                await using (SmbTestClient reader = await f.ConnectAsync(viewer, "open", ct).ConfigureAwait(false))
                await using (SmbTestClient writer = await f.ConnectAsync(admin, "open", ct).ConfigureAwait(false))
                {
                    OpenCifsClientOpenHandle held = await reader.OpenAsync("k", SmbTestClient.ReadOnly, SmbTestClient.ShareNone, Smb2CreateDisposition.Open, ct, Smb2OplockLevel.Batch).ConfigureAwait(false);
                    Check.Equal(Smb2OplockLevel.None, held.OplockLevel, "no oplock is granted");
                    Check.Equal(0, h.Server.Smb!.State.Count, "a reader's open leaves no state");
                    long before = await h.FailuresAsync(viewer.Credential.Id, ct).ConfigureAwait(false);
                    await WardenSmbFixture.RefusedAsync(() => reader.Connection.LockAsync(held, Lock(0, 1, Smb2LockFlags.SharedLock), ct), NtStatus.InvalidParameter, "a reader's lock").ConfigureAwait(false);
                    await h.ExpectAuditedAsync(viewer.Credential.Id, before, "a reader's lock", ct).ConfigureAwait(false);
                    Check.Equal("v", Encoding.UTF8.GetString(await reader.Connection.ReadAsync(held, 10, 0, 0, ct).ConfigureAwait(false)), "the reader's connection still works");

                    await writer.WriteAtAsync("k", 0, Encoding.UTF8.GetBytes("written"), ct).ConfigureAwait(false);
                    OpenCifsClientOpenHandle exclusive = await writer.OpenAsync("k", SmbTestClient.ReadWrite, SmbTestClient.ShareNone, Smb2CreateDisposition.Open, ct, Smb2OplockLevel.Batch).ConfigureAwait(false);
                    Check.Equal(Smb2OplockLevel.None, exclusive.OplockLevel, "nor to a writer");
                    await WardenSmbFixture.RefusedAsync(() => reader.OpenAsync("k", SmbTestClient.ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct), NtStatus.SharingViolation, "a writer that shares nothing keeps readers out").ConfigureAwait(false);
                    await writer.Connection.CloseAsync(exclusive, false, ct).ConfigureAwait(false);
                    await writer.WriteAtAsync("other", 0, Encoding.UTF8.GetBytes("o"), ct).ConfigureAwait(false);
                    await writer.Share.Files.RenameAsync("other", "k", true, ct).ConfigureAwait(false);
                    await writer.Share.Files.DeleteAsync("k", ct).ConfigureAwait(false);
                    await WardenSmbFixture.RefusedAsync(() => TextAsync(writer, "k", ct), NtStatus.ObjectNameNotFound, "a file a reader holds is replaced and deleted at once").ConfigureAwait(false);
                }
            }
        }

        private static async Task LocksAsync(CancellationToken ct)
        {
            await using (WardenSmbFixture f = await WardenSmbFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                Tenant a = await h.TenantAsync("smb-a", ct).ConfigureAwait(false);
                CredentialSecret one = await h.CredentialAsync(a.Id, "one@smb-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                CredentialSecret two = await h.CredentialAsync(a.Id, "two@smb-a.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false);
                await f.ContainerAsync(one, "open", ct).ConfigureAwait(false);
                await f.PutAsync(one, "open", "k", "0123456789", ct).ConfigureAwait(false);
                await f.SmbAsync(a.Id, true, true, false, SmbEncryptionEnum.Off, ct).ConfigureAwait(false);
                await using (SmbTestClient y = await f.ConnectAsync(two, "open", ct).ConfigureAwait(false))
                {
                    OpenCifsClientOpenHandle hy;
                    await using (SmbTestClient x = await f.ConnectAsync(one, "open", ct).ConfigureAwait(false))
                    {
                        OpenCifsClientOpenHandle hx = await x.OpenAsync("k", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
                        hy = await y.OpenAsync("k", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
                        await x.Connection.LockAsync(hx, Lock(0, 5, Smb2LockFlags.ExclusiveLock), ct).ConfigureAwait(false);
                        await WardenSmbFixture.RefusedAsync(() => y.Connection.LockAsync(hy, Lock(4, 2, Smb2LockFlags.ExclusiveLock), ct), NtStatus.LockNotGranted, "an overlapping lock").ConfigureAwait(false);
                        await WardenSmbFixture.RefusedAsync(() => y.Connection.WriteAsync(hy, new byte[] { 1 }, 0, ct), NtStatus.FileLockConflict, "a write into a locked range").ConfigureAwait(false);
                        await y.Connection.LockAsync(hy, Lock(5, 5, Smb2LockFlags.ExclusiveLock), ct).ConfigureAwait(false);
                        await WardenSmbFixture.RefusedAsync(() => y.OpenAsync("k", SmbTestClient.ReadWrite, SmbTestClient.ShareNone, Smb2CreateDisposition.Open, ct), NtStatus.SharingViolation, "an exclusive open of an open file").ConfigureAwait(false);
                    }

                    Check.True(await TestWait.UntilAsync(async () =>
                    {
                        try
                        {
                            await y.Connection.LockAsync(hy, Lock(0, 5, Smb2LockFlags.ExclusiveLock), ct).ConfigureAwait(false);
                            return true;
                        }
                        catch (OpenCifsClientException)
                        {
                            return false;
                        }
                    }, ct, TimeSpan.FromSeconds(10)).ConfigureAwait(false), "a disconnect releases its locks");
                }
            }
        }

        private static async Task DeletesAsync(CancellationToken ct)
        {
            await using (WardenSmbFixture f = await WardenSmbFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                Tenant a = await h.TenantAsync("smb-a", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(a.Id, "admin@smb-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                await f.ContainerAsync(admin, "open", ct).ConfigureAwait(false);
                foreach (string name in new[] { "k", "l", "m" }) await f.PutAsync(admin, "open", name, name, ct).ConfigureAwait(false);
                await f.SmbAsync(a.Id, true, true, false, SmbEncryptionEnum.Required, ct).ConfigureAwait(false);

                // A role that creates and updates but does not delete.
                DatabaseDriverBase db = h.Server.Database!;
                UserRole role = await db.Roles.CreateAsync(new UserRole { TenantId = a.Id, Name = "NoDelete" }, ct).ConfigureAwait(false);
                Permission permission = await db.Permissions.CreateAsync(new Permission { TenantId = a.Id, Name = "no-delete", ResourceTypes = new List<ResourceTypeEnum> { ResourceTypeEnum.Container, ResourceTypeEnum.Object }, OperationTypes = new List<OperationTypeEnum> { OperationTypeEnum.Create, OperationTypeEnum.Read, OperationTypeEnum.Update } }, ct).ConfigureAwait(false);
                await db.RolePermissionMaps.CreateAsync(new RolePermissionMap { TenantId = a.Id, RoleId = role.Id, PermissionId = permission.Id }, ct).ConfigureAwait(false);
                CredentialSecret updater = await h.CredentialAsync(a.Id, "updater@smb-a.example", "NoDelete", null, ct).ConfigureAwait(false);
                await using (SmbTestClient u = await f.ConnectAsync(updater, "open", ct).ConfigureAwait(false))
                await using (SmbTestClient w = await f.ConnectAsync(admin, "open", ct).ConfigureAwait(false))
                {
                    await u.Share.Files.RenameAsync("k", "k2", false, ct).ConfigureAwait(false);
                    await WardenSmbFixture.RefusedAsync(() => u.Share.Files.RenameAsync("k2", "l", true, ct), NtStatus.AccessDenied, "replacing a file without Object:Delete").ConfigureAwait(false);
                    OpenCifsClientOpenHandle marked = await u.OpenAsync("k2", SmbTestClient.ReadWrite | _DeleteAccess, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
                    await WardenSmbFixture.RefusedAsync(() => u.Connection.SetDeletePendingAsync(marked, true, ct), NtStatus.AccessDenied, "marking a file for deletion").ConfigureAwait(false);
                    await u.Connection.CloseAsync(marked, false, ct).ConfigureAwait(false);
                    await WardenSmbFixture.RefusedAsync(() => u.OpenAsync("k2", SmbTestClient.ReadWrite | _DeleteAccess, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct, Smb2OplockLevel.None, Smb2CreateOptions.NonDirectoryFile | Smb2CreateOptions.DeleteOnClose), NtStatus.AccessDenied, "delete-on-close").ConfigureAwait(false);
                    Check.Equal("k", await TextAsync(w, "k2", ct).ConfigureAwait(false), "the file is still there");

                    // Marked by the admin, closed last by a session that may not delete: the delete is the admin's.
                    OpenCifsClientOpenHandle last = await u.OpenAsync("m", SmbTestClient.ReadWrite, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
                    await w.Share.Files.DeleteAsync("m", ct).ConfigureAwait(false);
                    await WardenSmbFixture.RefusedAsync(() => w.OpenAsync("m", SmbTestClient.ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct), NtStatus.DeletePending, "a file waiting for its last handle").ConfigureAwait(false);
                    await u.Connection.CloseAsync(last, false, ct).ConfigureAwait(false);
                    Check.Equal(404, (await f.GetAsync(admin, "open", "m", ct).ConfigureAwait(false)).Status, "it goes with the last handle");
                }
            }
        }

        private static async Task TenantPolicyAsync(CancellationToken ct)
        {
            await using (WardenSmbFixture f = await WardenSmbFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                Tenant a = await h.TenantAsync("smb-a", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(a.Id, "admin@smb-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                await f.ContainerAsync(admin, "open", ct).ConfigureAwait(false);
                await f.PutAsync(admin, "open", "k", "v", ct).ConfigureAwait(false);

                await WardenSmbFixture.RefusedAsync(() => f.ConnectAsync(admin, "open", ct), NtStatus.LogonFailure, "SMB is off for a new tenant").ConfigureAwait(false);
                Check.NotNull(await f.AuditedAsync(a.Id, AuditEventTypeEnum.AuthFailure, "does not offer SMB", ct).ConfigureAwait(false), "and the refusal says why in the audit log");
                await f.SmbAsync(a.Id, true, false, true, SmbEncryptionEnum.Required, ct).ConfigureAwait(false);
                await WardenSmbFixture.RefusedAsync(() => f.ConnectAsync(admin, "open", ct), NtStatus.LogonFailure, "access keys are off").ConfigureAwait(false);
                Check.NotNull(await f.AuditedAsync(a.Id, AuditEventTypeEnum.AuthFailure, "does not accept access keys", ct).ConfigureAwait(false), "audited");

                await f.SmbAsync(a.Id, true, true, false, SmbEncryptionEnum.Required, ct).ConfigureAwait(false);
                await using (SmbTestClient c = await f.ConnectAsync(admin, "open", ct, SmbDialect.Smb311, false).ConfigureAwait(false)) Check.True(c.Connection.Session.IsSessionEncryptionRequired, "an SMB 3.1.1 client that does not ask for encryption is told to encrypt");
                await WardenSmbFixture.RefusedAsync(() => f.ConnectAsync(admin, "open", ct, SmbDialect.Smb302, false), NtStatus.AccessDenied, "an SMB 3.0.2 client that cannot encrypt").ConfigureAwait(false);
                Check.NotNull(await f.AuditedAsync(a.Id, AuditEventTypeEnum.AuthFailure, "requires encryption", ct).ConfigureAwait(false), "audited");
                await using (SmbTestClient c = await f.ConnectAsync(admin, "open", ct, SmbDialect.Smb21).ConfigureAwait(false)) Check.Equal("v", await TextAsync(c, "k", ct).ConfigureAwait(false), "SMB 2.1 cannot encrypt and is served signed");

                await f.SmbAsync(a.Id, true, true, false, SmbEncryptionEnum.Preferred, ct).ConfigureAwait(false);
                await using (SmbTestClient c = await f.ConnectAsync(admin, "open", ct, SmbDialect.Smb302, false).ConfigureAwait(false)) Check.Equal("v", await TextAsync(c, "k", ct).ConfigureAwait(false), "preferred encryption serves a client without it");

                await using (SmbTestClient c = await f.ConnectAsync(admin, "open", ct).ConfigureAwait(false))
                {
                    Check.Equal("v", await TextAsync(c, "k", ct).ConfigureAwait(false), "reads");
                    await f.SmbAsync(a.Id, false, true, false, SmbEncryptionEnum.Preferred, ct).ConfigureAwait(false);
                    await WardenSmbFixture.BecomesRefusedAsync(() => TextAsync(c, "k", ct), NtStatus.AccessDenied, "turning SMB off ends open sessions", ct).ConfigureAwait(false);
                }
            }
        }

        private static async Task EncryptionAsync(CancellationToken ct)
        {
            await using (WardenSmbFixture f = await WardenSmbFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                Tenant a = await h.TenantAsync("smb-a", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(a.Id, "admin@smb-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                OpenCifsClientCredential key = new OpenCifsClientCredential { UserName = admin.Credential.AccessKey, Password = admin.SecretKey };
                await f.ContainerAsync(admin, "open", ct).ConfigureAwait(false);
                await f.PutAsync(admin, "open", "k", "v", ct).ConfigureAwait(false);
                string settings = "/v1.0/tenants/" + a.Id + "/file-protocols";
                await f.ManageAsync(HttpMethod.Put, settings, "{\"smb\":{\"enabled\":true,\"accessKey\":true}}", 200, ct).ConfigureAwait(false);

                // Signs in again before it connects a share, as a client does that opens a second session.
                await using (OpenCifsClient twice = new OpenCifsClientBuilder().WithServer("127.0.0.1", f.Port).WithDialectRange(SmbDialect.Smb30, SmbDialect.Smb302).WithSigningRequired(true).WithPreferredEncryption(false).Build())
                {
                    await twice.ConnectAsync(key, ct).ConfigureAwait(false);
                    await twice.AdvancedConnection.ReauthenticateAsync(key, ct).ConfigureAwait(false);
                    OpenCifsShareSession share = await twice.OpenShareAsync("open", ct).ConfigureAwait(false);
                    Check.Equal("v", Encoding.UTF8.GetString(await share.Files.ReadAllBytesAsync("k", ct).ConfigureAwait(false)), "a second sign-in of a client that cannot encrypt");
                }

                await using (SmbTestClient plain = await f.ConnectAsync(admin, "open", ct, SmbDialect.Smb302, false).ConfigureAwait(false))
                await using (SmbTestClient sealing = await f.ConnectAsync(admin, "open", ct).ConfigureAwait(false))
                {
                    Check.False(plain.Connection.Session.IsSessionEncryptionRequired, "a client that cannot encrypt is not told to");
                    Check.True(sealing.Connection.Session.IsSessionEncryptionRequired, "one that can encrypts");
                    await plain.Share.Files.WriteAllBytesAsync("plain.txt", Encoding.UTF8.GetBytes("signed"), ct).ConfigureAwait(false);
                    Check.Equal("signed", await TextAsync(sealing, "plain.txt", ct).ConfigureAwait(false), "it writes");

                    // Longer than Warden's caches live, and past a settings change, which checks every session again.
                    await f.ManageAsync(HttpMethod.Put, settings, "{\"smb\":{\"password\":true}}", 200, ct).ConfigureAwait(false);
                    await Task.Delay(TimeSpan.FromSeconds(7), ct).ConfigureAwait(false);
                    Check.Equal("signed", await TextAsync(plain, "plain.txt", ct).ConfigureAwait(false), "and stays connected");
                    Check.Equal("v", await TextAsync(sealing, "k", ct).ConfigureAwait(false), "as does the other");

                    await f.ManageAsync(HttpMethod.Put, settings, "{\"smb\":{\"encryption\":\"required\"}}", 200, ct).ConfigureAwait(false);
                    await WardenSmbFixture.BecomesRefusedAsync(() => TextAsync(plain, "k", ct), NtStatus.AccessDenied, "required encryption ends the session that does not encrypt", ct).ConfigureAwait(false);
                    await WardenSmbFixture.RefusedAsync(() => f.ConnectAsync(admin, "open", ct, SmbDialect.Smb302, false), NtStatus.AccessDenied, "and refuses a new one").ConfigureAwait(false);
                    Check.Equal("v", await TextAsync(sealing, "k", ct).ConfigureAwait(false), "an encrypted session goes on");
                }
            }
        }

        private static async Task CrossTenantAsync(CancellationToken ct)
        {
            await using (WardenSmbFixture f = await WardenSmbFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                WardenBreachScenario s = await WardenBreachScenario.CreateAsync(h, ct).ConfigureAwait(false);
                await f.SmbAsync(s.A.Id, true, true, false, SmbEncryptionEnum.Required, ct).ConfigureAwait(false);
                await f.SmbAsync(s.B.Id, true, true, false, SmbEncryptionEnum.Required, ct).ConfigureAwait(false);
                await WardenSmbFixture.RefusedAsync(() => f.ConnectAsync(s.AdminA, "no-such-share", ct), NtStatus.BadNetworkName, "a missing share").ConfigureAwait(false);
                foreach (string name in s.ForeignNames()) await WardenSmbFixture.RefusedAsync(() => f.ConnectAsync(s.AdminA, name, ct), NtStatus.BadNetworkName, "B's container as " + name).ConfigureAwait(false);

                await using (SmbTestClient c = await f.ConnectAsync(s.AdminA, "open", ct).ConfigureAwait(false))
                {
                    OpenCifsClientCredential b = new OpenCifsClientCredential { UserName = s.AdminB.Credential.AccessKey, Password = s.AdminB.SecretKey };
                    await Check.ThrowsAsync<OpenCifsClientException>(() => c.Connection.ReauthenticateAsync(b, ct), "a session signs in again as another tenant's").ConfigureAwait(false);
                    Check.NotNull(await f.AuditedAsync(s.B.Id, AuditEventTypeEnum.AuthFailure, "belongs to another tenant", ct).ConfigureAwait(false), "and that is audited");
                }

                await using (SmbTestClient c = await f.ConnectAsync(s.AdminA, "open", ct).ConfigureAwait(false))
                {
                    OpenCifsClientCredential again = new OpenCifsClientCredential { UserName = s.AdminA.Credential.AccessKey, Password = s.AdminA.SecretKey };
                    await c.Connection.ReauthenticateAsync(again, ct).ConfigureAwait(false);
                    await TextAsync(c, "k", ct).ConfigureAwait(false);
                }
            }
        }

        private static async Task RevokedAsync(CancellationToken ct)
        {
            await using (WardenSmbFixture f = await WardenSmbFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                Tenant a = await h.TenantAsync("smb-a", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(a.Id, "admin@smb-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                string openId = await f.ContainerAsync(admin, "open", ct).ConfigureAwait(false);
                await f.PutAsync(admin, "open", "k", "v", ct).ConfigureAwait(false);
                await f.SmbAsync(a.Id, true, true, true, SmbEncryptionEnum.Required, ct).ConfigureAwait(false);

                CredentialSecret editor = await h.CredentialAsync(a.Id, "editor@smb-a.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false);
                await using (SmbTestClient c = await f.ConnectAsync(editor, "open", ct).ConfigureAwait(false))
                {
                    OpenCifsClientOpenHandle held = await c.OpenAsync("k", SmbTestClient.ReadWrite, SmbTestClient.ShareNone, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
                    await c.Connection.LockAsync(held, Lock(0, 1, Smb2LockFlags.ExclusiveLock), ct).ConfigureAwait(false);
                    Check.Equal(1, h.Server.Smb!.State.Count, "the editor holds the file");
                    await f.ManageAsync(HttpMethod.Put, "/v1.0/tenants/" + a.Id + "/credentials/" + editor.Credential.Id, "{\"active\":false}", 200, ct).ConfigureAwait(false);
                    await WardenSmbFixture.BecomesRefusedAsync(() => c.Connection.ReadAsync(held, 10, 0, 0, ct), NtStatus.AccessDenied, "a disabled credential loses its open file", ct).ConfigureAwait(false);
                    Check.True(await TestWait.UntilAsync(() => h.Server.Smb!.State.Count == 0, ct, TimeSpan.FromSeconds(10)).ConfigureAwait(false), "and holds up nobody any more");
                }

                User user = await h.UserAsync(a.Id, "ada@smb-a.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                string path = "/v1.0/tenants/" + a.Id + "/users/" + user.Id + "/smb-password";
                await f.ManageAsync(HttpMethod.Put, path, "{\"password\":\"" + _SmbPassword + "\"}", 200, ct).ConfigureAwait(false);
                await using (SmbTestClient c = await SmbTestClient.ConnectAsync(f.Port, "open", user.Id, _SmbPassword, ct).ConfigureAwait(false))
                {
                    Check.Equal("v", await TextAsync(c, "k", ct).ConfigureAwait(false), "reads");
                    await f.ManageAsync(HttpMethod.Put, path, "{\"password\":\"another smb password\"}", 200, ct).ConfigureAwait(false);
                    await WardenSmbFixture.BecomesRefusedAsync(() => TextAsync(c, "k", ct), NtStatus.AccessDenied, "a replaced SMB password ends sessions made with the old one", ct).ConfigureAwait(false);
                }

                await using (SmbTestClient c = await f.ConnectAsync(admin, "open", ct).ConfigureAwait(false))
                {
                    Check.Equal("v", await TextAsync(c, "k", ct).ConfigureAwait(false), "reads");
                    WardenRestReply gone = await h.RestAsync(HttpMethod.Delete, "/v1.0/containers/open?force=true", WardenHarness.Headers(admin), null, ct).ConfigureAwait(false);
                    Check.True(gone.Status < 300, "delete the container " + openId + ": " + gone);
                    await WardenSmbFixture.BecomesRefusedAsync(() => TextAsync(c, "k", ct), NtStatus.NetworkNameDeleted, "a deleted container ends its shares", ct).ConfigureAwait(false);
                }
            }
        }

        private static async Task DialectsAsync(CancellationToken ct)
        {
            await using (WardenSmbFixture f = await WardenSmbFixture.StartAsync(s => s.DataPlane.Smb.MinDialect = "3.0", ct).ConfigureAwait(false))
            {
                Tenant a = await f.Harness.TenantAsync("smb-a", ct).ConfigureAwait(false);
                CredentialSecret admin = await f.Harness.CredentialAsync(a.Id, "admin@smb-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                await f.ContainerAsync(admin, "open", ct).ConfigureAwait(false);
                await f.SmbAsync(a.Id, true, true, false, SmbEncryptionEnum.Required, ct).ConfigureAwait(false);
                await Check.ThrowsAsync<OpenCifsClientException>(async () =>
                {
                    await using (SmbTestClient c = await f.ConnectAsync(admin, "open", ct, SmbDialect.Smb21).ConfigureAwait(false))
                    {
                    }
                }, "an SMB 2.1 client").ConfigureAwait(false);
                await using (SmbTestClient c = await f.ConnectAsync(admin, "open", ct, SmbDialect.Smb30).ConfigureAwait(false)) await c.WriteAtAsync("k", 0, Encoding.UTF8.GetBytes("v"), ct).ConfigureAwait(false);
            }
        }

        private static async Task RateLimitAsync(CancellationToken ct)
        {
            await using (WardenSmbFixture f = await WardenSmbFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                Tenant a = await f.Harness.TenantAsync("smb-a", ct).ConfigureAwait(false);
                CredentialSecret admin = await f.Harness.CredentialAsync(a.Id, "admin@smb-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                await f.SmbAsync(a.Id, true, true, false, SmbEncryptionEnum.Required, ct).ConfigureAwait(false);
                AuditRecord? limited = null;
                for (int i = 0; i < 40 && limited == null; i++)
                {
                    await RefusedSignInAsync(f, admin.Credential.AccessKey, "wrong " + i, "a wrong secret", ct).ConfigureAwait(false);
                    if (i % 10 == 9) limited = await f.AuditedAsync(null, AuditEventTypeEnum.AuthFailure, "rate limited", ct).ConfigureAwait(false);
                }

                Check.NotNull(limited, "sign-ins from the address are limited after repeated failures");
            }
        }

        private static async Task ProxyProtocolAsync(CancellationToken ct)
        {
            await using (WardenSmbFixture f = await WardenSmbFixture.StartAsync(s =>
            {
                s.DataPlane.Smb.ProxyProtocol.Enabled = true;
                s.DataPlane.Smb.ProxyProtocol.TrustedProxies = new List<string> { "127.0.0.1" };
                s.Auth.LoginRateLimitAttempts = 3;
            }, ct).ConfigureAwait(false))
            {
                Tenant a = await f.Harness.TenantAsync("smb-a", ct).ConfigureAwait(false);
                CredentialSecret admin = await f.Harness.CredentialAsync(a.Id, "admin@smb-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                await f.ContainerAsync(admin, "open", ct).ConfigureAwait(false);
                await f.PutAsync(admin, "open", "k", "v", ct).ConfigureAwait(false);
                await f.SmbAsync(a.Id, true, true, false, SmbEncryptionEnum.Required, ct).ConfigureAwait(false);
                await using (SmbTestClient c = await f.ConnectAsync(admin, "open", ct).ConfigureAwait(false)) Check.Equal("v", await TextAsync(c, "k", ct).ConfigureAwait(false), "a trusted address may leave the header out");

                byte[] v1 = Encoding.ASCII.GetBytes("PROXY TCP4 203.0.113.7 10.0.0.1 51000 445\r\n");
                byte[] v2 = { 0x0D, 0x0A, 0x0D, 0x0A, 0x00, 0x0D, 0x0A, 0x51, 0x55, 0x49, 0x54, 0x0A, 0x21, 0x11, 0x00, 0x0C, 198, 51, 100, 9, 10, 0, 0, 1, 0xC7, 0x38, 0x01, 0xBD };
                for (int i = 0; i < 12; i++)
                {
                    await WardenSmbFixture.RefusedAsync(() => ThroughProxyAsync(f.Port, v1, admin.Credential.AccessKey, "wrong " + i, ct), NtStatus.LogonFailure, "a wrong secret through the balancer").ConfigureAwait(false);
                }

                AuditRecord? limited = await f.AuditedAsync(null, AuditEventTypeEnum.AuthFailure, "rate limited", ct).ConfigureAwait(false);
                Check.NotNull(limited, "the client's address is limited");
                Check.Equal("203.0.113.7", limited!.SourceIp, "by the address of the PROXY v1 header");
                await ThroughProxyAsync(f.Port, v2, admin.Credential.AccessKey, admin.SecretKey, ct).ConfigureAwait(false);
                await WardenSmbFixture.RefusedAsync(() => ThroughProxyAsync(f.Port, v2, "nosuchaccesskey", "x", ct), NtStatus.LogonFailure, "an unknown name").ConfigureAwait(false);
                AuditRecord? unknown = await f.AuditedAsync(null, AuditEventTypeEnum.AuthFailure, "unknown access key", ct).ConfigureAwait(false);
                Check.Equal("198.51.100.9", unknown?.SourceIp, "another client behind the same balancer still signs in, with the address of the v2 header");
            }

            await using (WardenSmbFixture f = await WardenSmbFixture.StartAsync(s =>
            {
                s.DataPlane.Smb.ProxyProtocol.Enabled = true;
                s.DataPlane.Smb.ProxyProtocol.TrustedProxies = new List<string> { "192.0.2.1" };
            }, ct).ConfigureAwait(false))
            {
                await Check.ThrowsAsync<OpenCifsClientException>(() => ThroughProxyAsync(f.Port, Encoding.ASCII.GetBytes("PROXY TCP4 203.0.113.7 10.0.0.1 51000 445\r\n"), "someone", "x", ct), "a header from an address that is not trusted").ConfigureAwait(false);
            }

            await Check.ThrowsAsync<WardenConfigurationException>(() => WardenSmbFixture.StartAsync(x => x.DataPlane.Smb.ProxyProtocol.Enabled = true, ct), "no load balancer is listed").ConfigureAwait(false);
        }

        // A load balancer for one connection: it sends a header first and then copies both ways.
        private static async Task ThroughProxyAsync(int port, byte[] header, string user, string password, CancellationToken ct)
        {
            TcpListener balancer = new TcpListener(IPAddress.Loopback, 0);
            balancer.Start();
            try
            {
                Task<SmbTestClient> connecting = SmbTestClient.ConnectAsync(((IPEndPoint)balancer.LocalEndpoint).Port, "open", user, password, ct);
                using (TcpClient client = await balancer.AcceptTcpClientAsync(ct).ConfigureAwait(false))
                using (TcpClient server = new TcpClient())
                {
                    await server.ConnectAsync(IPAddress.Loopback, port, ct).ConfigureAwait(false);
                    await server.GetStream().WriteAsync(header, ct).ConfigureAwait(false);
                    Task up = CopyAsync(client, server, ct);
                    Task down = CopyAsync(server, client, ct);
                    await using (SmbTestClient c = await connecting.ConfigureAwait(false)) await TextAsync(c, "k", ct).ConfigureAwait(false);
                    await Task.WhenAll(up, down).ConfigureAwait(false);
                }
            }
            finally
            {
                balancer.Stop();
            }
        }

        // Closes the other side when this one ends, as a balancer does.
        private static async Task CopyAsync(TcpClient from, TcpClient to, CancellationToken ct)
        {
            try
            {
                await from.GetStream().CopyToAsync(to.GetStream(), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is InvalidOperationException)
            {
            }
            finally
            {
                to.Close();
            }
        }

        private static async Task HistoryAsync(CancellationToken ct)
        {
            await using (WardenSmbFixture f = await WardenSmbFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                Tenant a = await h.TenantAsync("smb-a", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(a.Id, "admin@smb-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                CredentialSecret viewer = await h.CredentialAsync(a.Id, "viewer@smb-a.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                await f.ContainerAsync(admin, "open", ct).ConfigureAwait(false);
                await f.SmbAsync(a.Id, true, true, false, SmbEncryptionEnum.Required, ct).ConfigureAwait(false);
                await using (SmbTestClient c = await f.ConnectAsync(viewer, "open", ct).ConfigureAwait(false))
                {
                    await WardenSmbFixture.RefusedAsync(() => c.Share.Directories.CreateAsync("dir", ct), NtStatus.AccessDenied, "a viewer makes a folder").ConfigureAwait(false);
                    Check.Equal(1, h.Server.Smb!.ConnectionCount, "one connection");
                }

                await RefusedSignInAsync(f, admin.Credential.AccessKey, "not the secret", "a wrong secret", ct).ConfigureAwait(false);
                RequestHistoryEntry? session = null;
                RequestHistoryEntry? refused = null;
                await TestWait.UntilAsync(async () =>
                {
                    EnumerationResult<RequestHistoryEntry> page = await h.Server.Database!.RequestHistory.EnumerateAsync(new RequestHistoryFilter { TenantId = a.Id }, new EnumerationQuery { MaxResults = 1000 }, ct).ConfigureAwait(false);
                    foreach (RequestHistoryEntry entry in page.Objects)
                    {
                        if (entry.Protocol != ProtocolEnum.Smb) continue;
                        if (entry.StatusCode == 200) session = entry;
                        if (entry.StatusCode == 401) refused = entry;
                    }

                    return session != null && refused != null;
                }, ct, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
                Check.NotNull(session, "the connection has an entry");
                session = await h.Server.Database!.RequestHistory.ReadAsync(session!.Id, ct).ConfigureAwait(false);
                Check.Equal(RequestHistoryEntry.SessionMethod, session!.Method, "of a session");
                Check.Equal(viewer.Credential.AccessKey, session.PrincipalName, "with who signed in");
                Check.True(session.SessionCommands > 0 && session.SessionDenials > 0, "and its requests and refusals");
                Check.NotNull(refused, "a refused sign-in has an entry");
                Check.Equal(0, h.Server.Smb!.ConnectionCount, "no connection is left");
            }
        }

        private const uint _DeleteAccess = 0x00010000;

        private static Smb2LockElement[] Lock(ulong offset, ulong length, Smb2LockFlags flags)
        {
            return new[] { new Smb2LockElement { Offset = offset, Length = length, Flags = flags | Smb2LockFlags.FailImmediately } };
        }

        private static async Task<string> TextAsync(SmbTestClient client, string path, CancellationToken ct)
        {
            return Encoding.UTF8.GetString(await client.Share.Files.ReadAllBytesAsync(path, ct).ConfigureAwait(false));
        }

        private static Task RefusedSignInAsync(WardenSmbFixture f, string user, string password, string what, CancellationToken ct)
        {
            return WardenSmbFixture.RefusedAsync(() => SmbTestClient.ConnectAsync(f.Port, "open", user, password, ct), NtStatus.LogonFailure, what);
        }
    }
}
