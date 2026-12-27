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
    using OpenCIFS.Client;
    using OpenCIFS.Protocol;
    using OpenNFS.Client;
    using PepperX.Core.FileState;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Services;
    using PepperX.Core.Smb;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server.DataPlane.Nfs;
    using Test.Shared.FileProtocols;
    using Touchstone.Core;

    /// <summary>
    /// Snapshots for file clients through Warden (archive/FILE_PROTOCOLS_PLAN.md FP25): <c>.snapshot</c> over NFS, previous versions over SMB,
    /// and the node routes they read, with the same tenant, container, and role checks as the live tree. The NFS cases need TLS 1.3:
    /// on macOS run tests/files/warden-nfs/run-suite-in-linux.sh WardenSnapshotFiles.
    /// </summary>
    public static class WardenSnapshotFilesSuite
    {
        private const string _SuiteId = "WardenSnapshotFiles";
        private const string _NodeUser = "nodeuser";
        private const string _NodePassword = "a long password of a node";

        /// <summary>
        /// Build the suite (Durable target; retarget for Memory).
        /// </summary>
        /// <returns>The suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Snapshots over NFS and SMB through Warden (FP25)",
                cases: new List<TestCaseDescriptor>
                {
                    Case("Handles", "A snapshot handle keeps its container, folder, snapshot, and node, fits 64 bytes, and refuses changes", _ => HandlesAsync()),
                    Case("Rest", "REST: folders, entries, and bytes of a snapshot; refused without SnapshotContent:Read, and not found for another tenant", RestAsync),
                    Case("Smb", "SMB: a path with a time lists and reads the snapshot, restores a file, and refuses changes", SmbAsync),
                    Case("SmbRoles", "SMB: a role without SnapshotContent:Read is refused a previous version by path, by time (TWrp), and in the list, audited, and one with it reads", SmbRolesAsync),
                    Case("SmbState", "SMB: opens, share modes, and locks on a previous version hold between clients of Warden and of a node, never against the live file, and leave nothing", SmbStateAsync),
                    Case("NfsState", "NFS: opens, share reservations, and locks in a snapshot hold between its clients, never against the live file, and leave nothing", NfsStateAsync, WardenNfsFixture.TlsSkip),
                    Case("Nfs", "NFS: .snapshot lists and reads the snapshots, refuses changes, and is stale once its snapshot is deleted", NfsAsync, WardenNfsFixture.TlsSkip),
                    Case("NfsRoles", "NFS: a role without SnapshotContent:Read, a credential of another container, and another tenant are refused, also with a handle that works for others", NfsRolesAsync, WardenNfsFixture.TlsSkip)
                });
        }

        private static TestCaseDescriptor Case(string id, string name, Func<CancellationToken, Task> body, string? skip = null)
        {
            if (skip == null && !PostgresTestFixture.IsAvailable()) skip = "PostgreSQL test database unavailable";
            return new TestCaseDescriptor(_SuiteId, id, name, body, skipReason: skip);
        }

        private static Task HandlesAsync()
        {
            WardenNfsHandleCodec codec = new WardenNfsHandleCodec(Encoding.ASCII.GetBytes("a test master secret of some length"));
            WardenNfsSnapshotSourceId list = new WardenNfsSnapshotSourceId(UInt64.MaxValue, Int64.MaxValue);
            WardenNfsSnapshotSourceId node = new WardenNfsSnapshotSourceId(WardenNfsSnapshotSourceId.KeyOf("a"), 7, WardenNfsSnapshotSourceId.KeyOf("b"), "0123456789abcdef0123456789abcdef0003");
            foreach (WardenNfsSnapshotSourceId id in new[] { list, node })
            {
                byte[] handle = codec.EncodeSnapshot(id);
                Check.True(handle.Length <= 64, "fits NFSv3 (" + handle.Length + ")");
                Check.Equal(id.ToString(), codec.DecodeSnapshot(handle)!.ToString(), "round trip");
                Check.True(WardenNfsSnapshotSourceId.TryParse(id.ToString(), out WardenNfsSnapshotSourceId parsed) && parsed.ToString() == id.ToString(), "parses");
                Check.False(codec.TryDecode(handle, out _, out _, out _), "is no live handle");
                for (int i = 0; i < handle.Length; i++)
                {
                    byte[] changed = (byte[])handle.Clone();
                    changed[i] ^= 1;
                    Check.True(codec.DecodeSnapshot(changed) == null, "a changed byte " + i);
                }
            }
            Check.True(codec.DecodeSnapshot(codec.EncodeObject("c", 1)) == null, "a live handle is no snapshot handle");
            foreach (string bad in new[] { "s:", "s:1", "s:1:2:3", "s:1:-2", "s:x:2", "s:1:2:3:4", "o:c:1" }) Check.False(WardenNfsSnapshotSourceId.TryParse(bad, out _), bad);
            return Task.CompletedTask;
        }

        private static async Task RestAsync(CancellationToken ct)
        {
            await using (WardenSmbFixture f = await WardenSmbFixture.StartAsync(null, ct, NodeMode()).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                Tenant a = await h.TenantAsync("snap-a", ct).ConfigureAwait(false);
                Tenant b = await h.TenantAsync("snap-b", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(a.Id, "admin@snap-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                CredentialSecret viewer = await h.CredentialAsync(a.Id, "viewer@snap-a.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                CredentialSecret other = await h.CredentialAsync(b.Id, "admin@snap-b.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                await f.ContainerAsync(admin, "open", ct).ConfigureAwait(false);
                await f.PutAsync(admin, "open", "docs/a.txt", "first", ct).ConfigureAwait(false);
                await f.PutAsync(admin, "open", "docs/sub/b.txt", "below", ct).ConfigureAwait(false);
                string snapshot = await SnapshotAsync(f, admin, "one", ct).ConfigureAwait(false);
                await f.PutAsync(admin, "open", "docs/a.txt", "second, longer", ct).ConfigureAwait(false);
                await Task.Delay(SnapshotTreeService.FolderCacheMs + 100, ct).ConfigureAwait(false);

                using (JsonDocument folders = (await GetAsync(f, admin, "/fs/objects/root/snapshots", 200, ct).ConfigureAwait(false)).Json())
                {
                    Check.Equal(1, folders.RootElement.GetArrayLength(), "the root is in one snapshot");
                    Check.Equal(snapshot, folders.RootElement[0].GetProperty("SnapshotId").GetString(), "its ID");
                    Check.Equal(String.Empty, folders.RootElement[0].GetProperty("Path").GetString(), "where it was");
                }

                string node;
                using (JsonDocument entry = (await GetAsync(f, admin, "/snapshots/one/fs/entry?path=docs/a.txt", 200, ct).ConfigureAwait(false)).Json())
                {
                    node = entry.RootElement.GetProperty("NodeId").GetString()!;
                    Check.Equal(5, entry.RootElement.GetProperty("Attributes").GetProperty("SizeBytes").GetInt32(), "the old size");
                    Check.Equal("File", entry.RootElement.GetProperty("Kind").GetString(), "a file");
                }
                Check.Equal("first", (await GetAsync(f, admin, "/snapshots/one/fs/data?node=" + node, 200, ct).ConfigureAwait(false)).Body, "by node");
                WardenRestReply part = await GetAsync(f, admin, "/snapshots/" + snapshot + "/fs/data?path=docs/a.txt&offset=1&count=3", 200, ct).ConfigureAwait(false);
                Check.Equal("irs", part.Body, "a range by path, with the snapshot's ID");
                Check.True(part.Headers.Contains("x-pepperx-eof", StringComparison.OrdinalIgnoreCase), "says whether the file ended");

                string token;
                using (JsonDocument page = (await GetAsync(f, admin, "/snapshots/one/fs/entries?path=docs&maxResults=1", 200, ct).ConfigureAwait(false)).Json())
                {
                    Check.Equal("a.txt", page.RootElement.GetProperty("Objects")[0].GetProperty("Name").GetString(), "the first name");
                    Check.False(page.RootElement.GetProperty("EndOfResults").GetBoolean(), "there are more");
                    token = page.RootElement.GetProperty("ContinuationToken").GetString()!;
                }
                using (JsonDocument page = (await GetAsync(f, admin, "/snapshots/one/fs/entries?path=docs&maxResults=1&continuationToken=" + token, 200, ct).ConfigureAwait(false)).Json())
                {
                    Check.Equal("sub", page.RootElement.GetProperty("Objects")[0].GetProperty("Name").GetString(), "the second name");
                    Check.True(page.RootElement.GetProperty("EndOfResults").GetBoolean(), "and the last");
                }

                await GetAsync(f, admin, "/snapshots/one/fs/entries?path=docs&continuationToken=nonsense", 400, ct).ConfigureAwait(false);
                await GetAsync(f, admin, "/snapshots/one/fs/entry?path=docs&node=" + node, 400, ct).ConfigureAwait(false);
                await GetAsync(f, admin, "/snapshots/one/fs/entry?node=short", 400, ct).ConfigureAwait(false);
                await GetAsync(f, admin, "/snapshots/one/fs/entry?node=" + new string('1', 36), 404, ct).ConfigureAwait(false);
                await GetAsync(f, admin, "/snapshots/one/fs/entry?path=docs/none", 404, ct).ConfigureAwait(false);
                await GetAsync(f, admin, "/snapshots/none/fs/entry?path=docs", 404, ct).ConfigureAwait(false);
                await GetAsync(f, admin, "/snapshots/one/fs/entries?path=docs/a.txt", 409, ct).ConfigureAwait(false);
                await GetAsync(f, admin, "/snapshots/one/fs/data?path=docs", 409, ct).ConfigureAwait(false);
                await GetAsync(f, admin, "/snapshots/one/fs/data?path=docs/a.txt&count=-1", 400, ct).ConfigureAwait(false);
                // Which snapshots have a folder is there to see for a viewer; what is in them is not.
                await GetAsync(f, viewer, "/fs/objects/root/snapshots", 200, ct).ConfigureAwait(false);
                await GetAsync(f, other, "/fs/objects/root/snapshots", 404, ct).ConfigureAwait(false);
                foreach (string path in new[] { "/snapshots/one/fs/entry?path=docs", "/snapshots/one/fs/entries?path=docs", "/snapshots/one/fs/data?path=docs/a.txt" })
                {
                    await GetAsync(f, viewer, path, 403, ct).ConfigureAwait(false);
                    await GetAsync(f, other, path, 404, ct).ConfigureAwait(false);
                }
            }
        }

        private static async Task SmbAsync(CancellationToken ct)
        {
            await using (WardenSmbFixture f = await WardenSmbFixture.StartAsync(null, ct, NodeMode()).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                Tenant a = await h.TenantAsync("snap-a", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(a.Id, "admin@snap-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                await f.ContainerAsync(admin, "open", ct).ConfigureAwait(false);
                await f.SmbAsync(a.Id, true, true, false, SmbEncryptionEnum.Required, ct).ConfigureAwait(false);
                await using (SmbTestClient c = await f.ConnectAsync(admin, "open", ct).ConfigureAwait(false))
                {
                    byte[] big = new byte[(2 * 1024 * 1024) + 5];
                    new Random(25).NextBytes(big);
                    await c.Share.Directories.CreateAsync("docs", ct).ConfigureAwait(false);
                    await c.Share.Files.WriteAllBytesAsync("docs\\big.bin", big, ct).ConfigureAwait(false);
                    await c.Share.Files.WriteAllBytesAsync("docs\\a.txt", Encoding.UTF8.GetBytes("first"), ct).ConfigureAwait(false);
                    string snapshot = await SnapshotAsync(f, admin, "one", ct).ConfigureAwait(false);
                    string at = await TokenAsync(f, admin, "one", ct).ConfigureAwait(false);
                    await c.Share.Files.WriteAllBytesAsync("docs\\a.txt", Encoding.UTF8.GetBytes("second"), ct).ConfigureAwait(false);
                    await c.Share.Files.DeleteAsync("docs\\big.bin", ct).ConfigureAwait(false);
                    await Task.Delay(2 * SnapshotTreeService.FolderCacheMs, ct).ConfigureAwait(false);

                    Check.Equal("first", Encoding.UTF8.GetString(await c.Share.Files.ReadAllBytesAsync(at + "\\docs\\a.txt", ct).ConfigureAwait(false)), "the old content");
                    Check.Equal("first", Encoding.UTF8.GetString(await c.Share.Files.ReadAllBytesAsync("docs\\" + at + "\\a.txt", ct).ConfigureAwait(false)), "with the time after the folder");
                    Check.Equal("a.txt,big.bin", await NamesAsync(c, at + "\\docs", ct).ConfigureAwait(false), "the folder as it was");
                    byte[] back = await c.Share.Files.ReadAllBytesAsync(at + "\\docs\\big.bin", ct).ConfigureAwait(false);
                    Check.True(back.AsSpan().SequenceEqual(big), "a deleted file reads whole");
                    DateTime[] times = await c.Share.PreviousVersions.ListAsync("docs", ct).ConfigureAwait(false);
                    Check.Equal(at, String.Join(",", Array.ConvertAll(times, SmbPreviousVersions.TokenOf)), "the list of versions");
                    Check.Equal("first", Encoding.UTF8.GetString(await c.Share.PreviousVersions.ReadAllBytesAsync("docs\\a.txt", times[0], ct).ConfigureAwait(false)), "the old content by its time");
                    Check.True((await c.Share.PreviousVersions.ReadAllBytesAsync("docs\\big.bin", times[0], ct).ConfigureAwait(false)).AsSpan().SequenceEqual(big), "a deleted file by its time");
                    await WardenSmbFixture.RefusedAsync(() => c.Share.PreviousVersions.ReadAllBytesAsync("docs\\a.txt", times[0].AddYears(-20), ct), NtStatus.ObjectNameNotFound, "a time without a snapshot").ConfigureAwait(false);
                    OpenCifsClientOpenHandle version = await c.Connection.OpenPreviousVersionAsync(c.Tree, "docs\\a.txt", times[0], SmbTestClient.ReadWrite, cancellationToken: ct).ConfigureAwait(false);
                    await WardenSmbFixture.RefusedAsync(() => c.Connection.WriteAsync(version, new byte[1], 0, ct), NtStatus.MediaWriteProtected, "a write to a version").ConfigureAwait(false);
                    await c.Connection.CloseAsync(version, false, ct).ConfigureAwait(false);
                    await c.Share.Files.WriteAllBytesAsync("docs\\big.bin", back, ct).ConfigureAwait(false);
                    Check.Equal((ulong)big.Length, (await c.Share.Metadata.GetAttributesAsync("docs\\big.bin", ct).ConfigureAwait(false)).EndOfFile, "and is restored");

                    await WardenSmbFixture.RefusedAsync(() => c.Share.Files.WriteAllBytesAsync(at + "\\docs\\a.txt", new byte[1], ct), NtStatus.AccessDenied, "overwrite").ConfigureAwait(false);
                    await WardenSmbFixture.RefusedAsync(() => c.Share.Directories.CreateAsync(at + "\\x", ct), NtStatus.AccessDenied, "make a folder").ConfigureAwait(false);
                    await WardenSmbFixture.RefusedAsync(() => c.Share.Files.DeleteAsync(at + "\\docs\\a.txt", ct), NtStatus.AccessDenied, "delete").ConfigureAwait(false);
                    await WardenSmbFixture.RefusedAsync(() => c.Share.Files.RenameAsync("docs\\a.txt", at + "\\docs\\b.txt", false, ct), NtStatus.AccessDenied, "rename in").ConfigureAwait(false);
                    await WardenSmbFixture.RefusedAsync(() => c.Share.Files.ReadAllBytesAsync("@GMT-2001.01.01-00.00.00\\docs\\a.txt", ct), NtStatus.ObjectPathNotFound, "a time without a snapshot").ConfigureAwait(false);

                    OpenCifsClientOpenHandle open = await c.OpenAsync(at + "/docs/a.txt", SmbTestClient.ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
                    await DeleteSnapshotAsync(f, admin, snapshot, ct).ConfigureAwait(false);
                    await Task.Delay((2 * SnapshotTreeService.FolderCacheMs) + 200, ct).ConfigureAwait(false);
                    await WardenSmbFixture.RefusedAsync(() => c.Connection.ReadAsync(open, 5, 0, 0, ct), NtStatus.FileClosed, "an open of a deleted snapshot").ConfigureAwait(false);
                    await c.Connection.CloseAsync(open, false, ct).ConfigureAwait(false);
                    await WardenSmbFixture.RefusedAsync(() => c.Share.Files.ReadAllBytesAsync(at + "\\docs\\a.txt", ct), NtStatus.ObjectPathNotFound, "a deleted snapshot").ConfigureAwait(false);
                }
            }
        }

        private static async Task SmbRolesAsync(CancellationToken ct)
        {
            await using (WardenSmbFixture f = await WardenSmbFixture.StartAsync(null, ct, NodeMode()).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                Tenant a = await h.TenantAsync("snap-a", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(a.Id, "admin@snap-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                CredentialSecret viewer = await h.CredentialAsync(a.Id, "viewer@snap-a.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                CredentialSecret editor = await h.CredentialAsync(a.Id, "editor@snap-a.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false);
                CredentialSecret reader = await ReaderAsync(h, a, ct).ConfigureAwait(false);
                await f.ContainerAsync(admin, "open", ct).ConfigureAwait(false);
                await f.PutAsync(admin, "open", "a.txt", "first", ct).ConfigureAwait(false);
                await f.SmbAsync(a.Id, true, true, false, SmbEncryptionEnum.Required, ct).ConfigureAwait(false);
                await SnapshotAsync(f, admin, "one", ct).ConfigureAwait(false);
                string at = await TokenAsync(f, admin, "one", ct).ConfigureAwait(false);
                Check.True(SmbPreviousVersions.TryFind(at, out _, out _, out DateTime time), "the snapshot's time");
                await f.PutAsync(admin, "open", "a.txt", "second", ct).ConfigureAwait(false);
                await using (SmbTestClient c = await f.ConnectAsync(viewer, "open", ct).ConfigureAwait(false))
                {
                    Check.Equal("second", Encoding.UTF8.GetString(await c.Share.Files.ReadAllBytesAsync("a.txt", ct).ConfigureAwait(false)), "a viewer reads the live file");
                    long before = await h.FailuresAsync(viewer.Credential.Id, ct).ConfigureAwait(false);
                    await WardenSmbFixture.RefusedAsync(() => c.Share.Files.ReadAllBytesAsync(at + "\\a.txt", ct), NtStatus.AccessDenied, "a viewer reads a previous version").ConfigureAwait(false);
                    await h.ExpectAuditedAsync(viewer.Credential.Id, before, "a viewer's previous version", ct).ConfigureAwait(false);
                    before = await h.FailuresAsync(viewer.Credential.Id, ct).ConfigureAwait(false);
                    await WardenSmbFixture.RefusedAsync(() => c.Share.PreviousVersions.ReadAllBytesAsync("a.txt", time, ct), NtStatus.AccessDenied, "a viewer reads it by its time").ConfigureAwait(false);
                    await h.ExpectAuditedAsync(viewer.Credential.Id, before, "a viewer's previous version by its time", ct).ConfigureAwait(false);
                    await WardenSmbFixture.RefusedAsync(() => c.Share.PreviousVersions.ListAsync("a.txt", ct), NtStatus.AccessDenied, "a viewer lists the versions").ConfigureAwait(false);
                }
                await using (SmbTestClient c = await f.ConnectAsync(editor, "open", ct).ConfigureAwait(false))
                {
                    await WardenSmbFixture.RefusedAsync(() => c.Share.PreviousVersions.ReadAllBytesAsync("a.txt", time, ct), NtStatus.AccessDenied, "an editor reads it by its time").ConfigureAwait(false);
                    await WardenSmbFixture.RefusedAsync(() => c.Share.PreviousVersions.ListAsync("a.txt", ct), NtStatus.AccessDenied, "an editor lists the versions").ConfigureAwait(false);
                }
                await using (SmbTestClient c = await f.ConnectAsync(reader, "open", ct).ConfigureAwait(false))
                {
                    Check.Equal("first", Encoding.UTF8.GetString(await c.Share.Files.ReadAllBytesAsync(at + "\\a.txt", ct).ConfigureAwait(false)), "a role with SnapshotContent:Read reads it");
                    Check.Equal(1, (await c.Share.PreviousVersions.ListAsync("a.txt", ct).ConfigureAwait(false)).Length, "lists it");
                    Check.Equal("first", Encoding.UTF8.GetString(await c.Share.PreviousVersions.ReadAllBytesAsync("a.txt", time, ct).ConfigureAwait(false)), "and reads it by its time");
                }
            }
        }

        private static Action<WardenHarnessOptions> NodeMode()
        {
            TestTargetEnum target = TestTarget.Current;
            return o =>
            {
                o.NodeTarget = target;
                o.ConfigureNode = s =>
                {
                    s.Smb.Enabled = true;
                    s.Smb.Hostname = "127.0.0.1";
                    s.Smb.Port = WardenTestPorts.Free();
                };
            };
        }

        private static async Task SmbStateAsync(CancellationToken ct)
        {
            await using (WardenSmbFixture f = await WardenSmbFixture.StartAsync(null, ct, NodeMode()).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                Tenant a = await h.TenantAsync("snap-a", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(a.Id, "admin@snap-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                await f.ContainerAsync(admin, "open", ct).ConfigureAwait(false);
                await f.PutAsync(admin, "open", "k", "0123456789", ct).ConfigureAwait(false);
                await f.SmbAsync(a.Id, true, true, false, SmbEncryptionEnum.Off, ct).ConfigureAwait(false);
                string snapshot = await SnapshotAsync(f, admin, "one", ct).ConfigureAwait(false);
                string old = await TokenAsync(f, admin, "one", ct).ConfigureAwait(false) + "/k";
                PepperX.Server.PepperXServer node = h.Nodes[0].Server;
                string backend = (await h.Server.Database!.Containers.ReadByNameAsync(a.Id, "open", ct).ConfigureAwait(false))!.BackendName;
                await node.SmbAccounts!.CreateAsync(new SmbAccountRequest { Name = _NodeUser, Uid = 1000, Gid = 1000, Password = _NodePassword }, ct).ConfigureAwait(false);
                await node.SmbShares!.CreateAsync(new SmbShareRequest { Name = "nodeshare", ContainerName = backend, ClientNetworks = new List<string> { "127.0.0.0/8" }, Accounts = new List<string> { _NodeUser } }, ct).ConfigureAwait(false);
                await node.Smb!.RefreshAsync(ct).ConfigureAwait(false);
                await Task.Delay(2 * SnapshotTreeService.FolderCacheMs, ct).ConfigureAwait(false);

                await using SmbTestClient w = await f.ConnectAsync(admin, "open", ct).ConfigureAwait(false);
                await using SmbTestClient w2 = await f.ConnectAsync(admin, "open", ct).ConfigureAwait(false);
                await using SmbTestClient n = await SmbTestClient.ConnectAsync(h.Nodes[0].Settings!.Smb.Port, "nodeshare", _NodeUser, _NodePassword, ct).ConfigureAwait(false);
                OpenCifsClientOpenHandle live = await w.OpenAsync("k", SmbTestClient.ReadWrite, SmbTestClient.ShareNone, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
                OpenCifsClientOpenHandle version = await w2.OpenAsync(old, SmbTestClient.ReadOnly, SmbTestClient.ShareNone, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
                Check.Equal("0123", Encoding.UTF8.GetString(await w2.Connection.ReadAsync(version, 4, 0, 0, ct).ConfigureAwait(false)), "a version of a file open without sharing reads");
                await w.Connection.WriteAsync(live, new byte[] { 65 }, 0, ct).ConfigureAwait(false);
                await WardenSmbFixture.RefusedAsync(() => w.OpenAsync(old, SmbTestClient.ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct), NtStatus.SharingViolation, "the same version, open without sharing").ConfigureAwait(false);
                await WardenSmbFixture.RefusedAsync(() => n.OpenAsync(old, SmbTestClient.ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct), NtStatus.SharingViolation, "and for the node's client").ConfigureAwait(false);
                await w2.Connection.CloseAsync(version, false, ct).ConfigureAwait(false);
                Check.True(SmbPreviousVersions.TryFind(old, out _, out _, out DateTime time), "the snapshot's time");
                version = await w2.Connection.OpenPreviousVersionAsync(w2.Tree, "k", time, SmbTestClient.ReadOnly, SmbTestClient.ShareNone, cancellationToken: ct).ConfigureAwait(false);
                await WardenSmbFixture.RefusedAsync(() => n.OpenAsync(old, SmbTestClient.ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct), NtStatus.SharingViolation, "opened by its time, for the node's client by its path").ConfigureAwait(false);
                await w2.Connection.CloseAsync(version, false, ct).ConfigureAwait(false);

                version = await w.OpenAsync(old, SmbTestClient.ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
                OpenCifsClientOpenHandle theirs = await n.OpenAsync(old, SmbTestClient.ReadOnly, SmbTestClient.ShareAll, Smb2CreateDisposition.Open, ct).ConfigureAwait(false);
                await w.Connection.LockAsync(live, Exclusive(0, 5), ct).ConfigureAwait(false);
                await n.Connection.LockAsync(theirs, Exclusive(0, 5), ct).ConfigureAwait(false);
                await WardenSmbFixture.RefusedAsync(() => w.Connection.LockAsync(version, Exclusive(4, 1), ct), NtStatus.LockNotGranted, "a lock on the version against the node's client").ConfigureAwait(false);
                await w.Connection.LockAsync(version, Exclusive(5, 1), ct).ConfigureAwait(false);

                await DeleteSnapshotAsync(f, admin, snapshot, ct).ConfigureAwait(false);
                await Task.Delay((2 * SnapshotTreeService.FolderCacheMs) + 200, ct).ConfigureAwait(false);
                await w.Connection.CloseAsync(version, false, ct).ConfigureAwait(false);
                await n.Connection.CloseAsync(theirs, false, ct).ConfigureAwait(false);
                await w.Connection.CloseAsync(live, false, ct).ConfigureAwait(false);
                Check.Equal(0, h.Server.Smb!.State.Count, "Warden holds nothing");
                FileStateStatistics left = await node.FileState!.Smb.ReadStatisticsAsync(ct).ConfigureAwait(false);
                Check.Equal("0 opens, 0 locks", left.Opens + " opens, " + left.Locks + " locks", "nor do the nodes");
            }
        }

        private static async Task NfsStateAsync(CancellationToken ct)
        {
            await using (WardenNfsFixture f = await WardenNfsFixture.StartAsync(null, ct, NodeMode()).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                Tenant a = await h.TenantAsync("snap-a", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(a.Id, "admin@snap-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                await SendAsync(h, admin, HttpMethod.Put, "", "{\"Name\":\"open\"}", 201, ct).ConfigureAwait(false);
                await f.NfsAsync(a.Id, true, FileAuthModeEnum.Allowed, FileAuthModeEnum.Off, ct).ConfigureAwait(false);
                X509Certificate2 certificate = (await f.RegisterAsync(admin.Credential, "admin", ct).ConfigureAwait(false)).Key;
                await using NfsTestMount m = await f.MountAsync("/open", certificate, ct).ConfigureAwait(false);
                await using NfsTestMount second = await f.MountAsync("/open", certificate, ct).ConfigureAwait(false);
                Ok(await m.MakeDirectoryAsync("docs", ct).ConfigureAwait(false), "mkdir");
                Ok(await m.CreateFileAsync("docs/k", ct).ConfigureAwait(false), "create");
                string snapshot = await SnapshotAsync(h, admin, "one", ct).ConfigureAwait(false);
                await Task.Delay(2 * SnapshotTreeService.FolderCacheMs, ct).ConfigureAwait(false);
                byte[] live = (await m.HandleAsync("docs/k", ct).ConfigureAwait(false)).Handle!;
                byte[] old = (await m.HandleAsync(".snapshot/one/docs/k", ct).ConfigureAwait(false)).Handle!;
                byte[] same = (await m.HandleAsync("docs/.snapshot/one/k", ct).ConfigureAwait(false)).Handle!;
                int port = h.Server.Nfs!.LockManagerPort;
                await using NfsLockClient la = await NfsLockClient.ConnectAsync(WardenNfsFixture.Host, port, WardenNfsFixture.Tls(certificate), ct).ConfigureAwait(false);
                await using NfsLockClient lb = await NfsLockClient.ConnectAsync(WardenNfsFixture.Host, port, WardenNfsFixture.Tls(certificate), ct).ConfigureAwait(false);
                Check.Equal(OpenNfsNlmV4Status.Granted, await la.LockAsync(live, "host-a", 1, 0, 0, true, false, ct).ConfigureAwait(false), "NLM on the live file");
                Check.Equal(OpenNfsNlmV4Status.Granted, await lb.LockAsync(old, "host-b", 1, 0, 5, true, false, ct).ConfigureAwait(false), "the same bytes of its version");
                Check.Equal(OpenNfsNlmV4Status.Denied, await la.LockAsync(same, "host-a", 1, 4, 1, true, false, ct).ConfigureAwait(false), "the version against another client, by another way to it");
                Check.Equal(OpenNfsNlmV4Status.Granted, await la.UnlockAsync(live, "host-a", 1, 0, 0, ct).ConfigureAwait(false), "unlock");
                Check.Equal(OpenNfsNlmV4Status.Granted, await lb.UnlockAsync(old, "host-b", 1, 0, 5, ct).ConfigureAwait(false), "unlock of the version");

                NfsV40TestClient writer = await NfsV40TestClient.StartAsync(m.Client, "four-a", "open/docs", ct).ConfigureAwait(false);
                NfsV40TestClient reader = await NfsV40TestClient.StartAsync(second.Client, "four-b", "open/.snapshot/one/docs", ct).ConfigureAwait(false);
                NfsV40TestClient third = await NfsV40TestClient.StartAsync(m.Client, "four-c", "open/docs/.snapshot/one", ct).ConfigureAwait(false);
                (OpenNfsV40Status Status, OpenNfsV40StateId? State) held = await writer.OpenAsync("k", OpenNfsV40ShareAccess.Both, OpenNfsV40ShareDeny.Both, ct).ConfigureAwait(false);
                Check.Equal(OpenNfsV40Status.Ok, held.Status, "NFSv4 on the live file, denying all");
                (OpenNfsV40Status Status, OpenNfsV40StateId? State) read = await reader.OpenAsync("k", OpenNfsV40ShareAccess.Read, OpenNfsV40ShareDeny.Both, ct).ConfigureAwait(false);
                Check.Equal(OpenNfsV40Status.Ok, read.Status, "its version, denying all");
                Check.Equal(OpenNfsV40Status.ShareDenied, (await third.OpenAsync("k", OpenNfsV40ShareAccess.Read, OpenNfsV40ShareDeny.None, ct).ConfigureAwait(false)).Status, "the version against another client");
                Check.Equal(OpenNfsV40Status.Ok, await writer.CloseAsync(live, held.State!, ct).ConfigureAwait(false), "CLOSE");
                Check.Equal(OpenNfsV40Status.Ok, await reader.CloseAsync(old, read.State!, ct).ConfigureAwait(false), "CLOSE of the version");

                // OpenNFS finds the file before it unlocks, so a lock on a snapshot that went ends with its client, as on a removed file.
                Check.Equal(OpenNfsNlmV4Status.Granted, await lb.LockAsync(old, "host-b", 1, 0, 5, true, false, ct).ConfigureAwait(false), "a lock before the snapshot goes");
                await SendAsync(h, admin, HttpMethod.Delete, "/open/snapshots/" + snapshot, null, 204, ct).ConfigureAwait(false);
                await Task.Delay((2 * SnapshotTreeService.FolderCacheMs) + 200, ct).ConfigureAwait(false);
                Check.Equal(OpenNfsNlmV4Status.StaleFileHandle, await lb.UnlockAsync(old, "host-b", 1, 0, 5, ct).ConfigureAwait(false), "unlock after it went");
                Check.Equal(OpenNfsNlmV4Status.Granted, await lb.LockAsync(live, "host-b", 1, 0, 5, true, false, 99, ct).ConfigureAwait(false), "a lock of the client after a restart, which lets go of what it held");
                Check.Equal(OpenNfsNlmV4Status.Granted, await lb.UnlockAsync(live, "host-b", 1, 0, 5, ct).ConfigureAwait(false), "its unlock");
                Check.Equal(0, h.Server.Nfs!.StateCount, "Warden holds nothing");
                FileStateStatistics left = await h.Nodes[0].Server.FileState!.Nfs.ReadStatisticsAsync(DateTimeOffset.UtcNow, ct).ConfigureAwait(false);
                Check.Equal("0 opens, 0 locks", left.Opens + " opens, " + left.Locks + " locks", "nor do the nodes");
            }
        }

        private static Smb2LockElement[] Exclusive(ulong offset, ulong length)
        {
            return new Smb2LockElement[] { new Smb2LockElement { Offset = offset, Length = length, Flags = Smb2LockFlags.ExclusiveLock | Smb2LockFlags.FailImmediately } };
        }

        private static async Task NfsAsync(CancellationToken ct)
        {
            await using (WardenNfsFixture f = await WardenNfsFixture.StartAsync(null, ct, NodeMode()).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                Tenant a = await h.TenantAsync("snap-a", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(a.Id, "admin@snap-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                await SendAsync(h, admin, HttpMethod.Put, "", "{\"Name\":\"open\"}", 201, ct).ConfigureAwait(false);
                await f.NfsAsync(a.Id, true, FileAuthModeEnum.Allowed, FileAuthModeEnum.Off, ct).ConfigureAwait(false);
                X509Certificate2 certificate = (await f.RegisterAsync(admin.Credential, "admin", ct).ConfigureAwait(false)).Key;
                await using (NfsTestMount m = await f.MountAsync("/open", certificate, ct).ConfigureAwait(false))
                {
                    Ok(await m.MakeDirectoryAsync("docs", ct).ConfigureAwait(false), "mkdir");
                    Ok(await m.CreateFileAsync("docs/a.txt", ct).ConfigureAwait(false), "create");
                    Ok(await m.WriteAsync("docs/a.txt", 0, Encoding.UTF8.GetBytes("first"), OpenNfsWriteStability.FileSync, ct).ConfigureAwait(false), "write");
                    Ok(await m.LinkAsync("docs/a.txt", "docs/b.txt", ct).ConfigureAwait(false), "link");
                    Ok(await m.SymlinkAsync("docs/to-a", "a.txt", ct).ConfigureAwait(false), "symlink");
                    for (int i = 0; i < 300; i++) Ok(await m.CreateFileAsync("docs/n" + i.ToString("D3", System.Globalization.CultureInfo.InvariantCulture), ct).ConfigureAwait(false), "create " + i);
                    string snapshot = await SnapshotAsync(h, admin, "one", ct).ConfigureAwait(false);
                    Ok(await m.WriteAsync("docs/a.txt", 0, Encoding.UTF8.GetBytes("SECOND"), OpenNfsWriteStability.FileSync, ct).ConfigureAwait(false), "write again");
                    Ok(await m.RemoveAsync("docs/b.txt", ct).ConfigureAwait(false), "remove");
                    await Task.Delay(2 * SnapshotTreeService.FolderCacheMs, ct).ConfigureAwait(false);

                    Check.Equal("docs", String.Join(",", (await m.ListAsync(String.Empty, ct).ConfigureAwait(false)).Names!), "not listed");
                    Check.Equal("one", String.Join(",", (await m.ListAsync(".snapshot", ct).ConfigureAwait(false)).Names!), "the snapshots of the root");
                    Check.Equal("one", String.Join(",", (await m.ListAsync("docs/.snapshot", ct).ConfigureAwait(false)).Names!), "and of a folder");
                    Check.Equal(303, (await m.ListAsync(".snapshot/one/docs", ct).ConfigureAwait(false)).Names!.Count, "the folder as it was");
                    Check.Equal("first", await TextAsync(m, ".snapshot/one/docs/a.txt", ct).ConfigureAwait(false), "the old content");
                    Check.Equal("first", await TextAsync(m, "docs/.snapshot/one/a.txt", ct).ConfigureAwait(false), "through the folder's own");
                    NfsTestResult old = await m.GetAttributesAsync(".snapshot/one/docs/a.txt", ct).ConfigureAwait(false);
                    NfsTestResult name = await m.GetAttributesAsync(".snapshot/one/docs/b.txt", ct).ConfigureAwait(false);
                    NfsTestResult live = await m.GetAttributesAsync("docs/a.txt", ct).ConfigureAwait(false);
                    Check.Equal(old.Attributes!.FileId, name.Attributes!.FileId, "hard links are one file");
                    Check.True(old.Attributes.FileId != live.Attributes!.FileId, "another than the live one");
                    NfsTestResult link = await m.GetAttributesAsync(".snapshot/one/docs/to-a", ct).ConfigureAwait(false);
                    Check.Equal("a.txt", (await m.Client.Files.ReadLinkV3Async(link.Handle!, ct).ConfigureAwait(false)).TargetPath, "a symbolic link");
                    Refused(await m.WriteAsync(".snapshot/one/docs/a.txt", 0, new byte[1], OpenNfsWriteStability.FileSync, ct).ConfigureAwait(false), "write");
                    Refused(await m.CreateFileAsync(".snapshot/one/docs/x", ct).ConfigureAwait(false), "create");
                    Refused(await m.RemoveAsync(".snapshot/one/docs/a.txt", ct).ConfigureAwait(false), "remove");
                    Refused(await m.RenameAsync(".snapshot/one/docs/a.txt", "docs/z", ct).ConfigureAwait(false), "rename out");
                    Refused(await m.LinkAsync(".snapshot/one/docs/a.txt", "docs/z", ct).ConfigureAwait(false), "link out");
                    Refused(await m.SetAttributesAsync(".snapshot/one/docs/a.txt", new OpenNfsV3SetAttributes(mode: 511), ct).ConfigureAwait(false), "chmod");

                    await SendAsync(h, admin, HttpMethod.Delete, "/open/snapshots/" + snapshot, null, 204, ct).ConfigureAwait(false);
                    await Task.Delay((2 * SnapshotTreeService.FolderCacheMs) + 200, ct).ConfigureAwait(false);
                    Check.Equal(OpenNfsV3Status.Stale, (await m.Client.Files.GetAttributesV3Async(old.Handle!, ct).ConfigureAwait(false)).Status, "a file of a deleted snapshot");
                    Check.Equal(0, (await m.ListAsync(".snapshot", ct).ConfigureAwait(false)).Names!.Count, "no longer listed");
                }
            }
        }

        private static async Task NfsRolesAsync(CancellationToken ct)
        {
            await using (WardenNfsFixture f = await WardenNfsFixture.StartAsync(null, ct, NodeMode()).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                Tenant a = await h.TenantAsync("snap-a", ct).ConfigureAwait(false);
                Tenant b = await h.TenantAsync("snap-b", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(a.Id, "admin@snap-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                CredentialSecret viewer = await h.CredentialAsync(a.Id, "viewer@snap-a.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                CredentialSecret reader = await ReaderAsync(h, a, ct).ConfigureAwait(false);
                CredentialSecret other = await h.CredentialAsync(b.Id, "admin@snap-b.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                await SendAsync(h, admin, HttpMethod.Put, "", "{\"Name\":\"open\"}", 201, ct).ConfigureAwait(false);
                await SendAsync(h, admin, HttpMethod.Put, "", "{\"Name\":\"side\"}", 201, ct).ConfigureAwait(false);
                await SendAsync(h, other, HttpMethod.Put, "", "{\"Name\":\"theirs\"}", 201, ct).ConfigureAwait(false);
                string sideId = (await h.Server.Namespace!.ResolveAsync(a.Id, "side", ct).ConfigureAwait(false))!.Id;
                CredentialSecret scoped = await h.CredentialAsync(a.Id, "scoped@snap-a.example", BuiltInRoles.ContainerAdmin, sideId, ct).ConfigureAwait(false);
                foreach (string tenant in new[] { a.Id, b.Id }) await f.NfsAsync(tenant, true, FileAuthModeEnum.Allowed, FileAuthModeEnum.Off, ct).ConfigureAwait(false);
                byte[] list;
                byte[] file;
                X509Certificate2 adminCertificate = (await f.RegisterAsync(admin.Credential, "admin", ct).ConfigureAwait(false)).Key;
                await using (NfsTestMount m = await f.MountAsync("/open", adminCertificate, ct).ConfigureAwait(false))
                {
                    Ok(await m.CreateFileAsync("a.txt", ct).ConfigureAwait(false), "create");
                    Ok(await m.WriteAsync("a.txt", 0, Encoding.UTF8.GetBytes("first"), OpenNfsWriteStability.FileSync, ct).ConfigureAwait(false), "write");
                    await SnapshotAsync(h, admin, "one", ct).ConfigureAwait(false);
                    await Task.Delay(2 * SnapshotTreeService.FolderCacheMs, ct).ConfigureAwait(false);
                    list = (await m.HandleAsync(".snapshot", ct).ConfigureAwait(false)).Handle!;
                    file = (await m.HandleAsync(".snapshot/one/a.txt", ct).ConfigureAwait(false)).Handle!;
                }

                X509Certificate2 readerCertificate = (await f.RegisterAsync(reader.Credential, "reader", ct).ConfigureAwait(false)).Key;
                await using (NfsTestMount m = await f.MountAsync("/open", readerCertificate, ct).ConfigureAwait(false))
                {
                    Check.Equal("first", await TextAsync(m, ".snapshot/one/a.txt", ct).ConfigureAwait(false), "a role with SnapshotContent:Read reads");
                    Check.Equal(OpenNfsV3Status.Ok, await StatusAsync(m, file, ct).ConfigureAwait(false), "and may use the handle another was given");
                }

                X509Certificate2 viewerCertificate = (await f.RegisterAsync(viewer.Credential, "viewer", ct).ConfigureAwait(false)).Key;
                await using (NfsTestMount m = await f.MountAsync("/open", viewerCertificate, ct).ConfigureAwait(false))
                {
                    Check.Equal("first", await TextAsync(m, "a.txt", ct).ConfigureAwait(false), "a viewer reads the live file");
                    long before = await h.FailuresAsync(viewer.Credential.Id, ct).ConfigureAwait(false);
                    Check.Equal(OpenNfsV3Status.AccessDenied, (await m.HandleAsync(".snapshot", ct).ConfigureAwait(false)).Status, "but no snapshots");
                    await h.ExpectAuditedAsync(viewer.Credential.Id, before, "a viewer's .snapshot", ct).ConfigureAwait(false);
                    foreach (byte[] handle in new[] { list, file }) Check.Equal(OpenNfsV3Status.AccessDenied, await StatusAsync(m, handle, ct).ConfigureAwait(false), "nor by a handle");
                }

                X509Certificate2 scopedCertificate = (await f.RegisterAsync(scoped.Credential, "scoped", ct).ConfigureAwait(false)).Key;
                await using (NfsTestMount m = await f.MountAsync("/side", scopedCertificate, ct).ConfigureAwait(false))
                {
                    foreach (byte[] handle in new[] { list, file }) Check.True(await StatusAsync(m, handle, ct).ConfigureAwait(false) != OpenNfsV3Status.Ok, "a credential of another container");
                }

                X509Certificate2 otherCertificate = (await f.RegisterAsync(other.Credential, "other", ct).ConfigureAwait(false)).Key;
                await using (NfsTestMount m = await f.MountAsync("/theirs", otherCertificate, ct).ConfigureAwait(false))
                {
                    foreach (byte[] handle in new[] { list, file }) Check.Equal(OpenNfsV3Status.Stale, await StatusAsync(m, handle, ct).ConfigureAwait(false), "another tenant");
                }
            }
        }

        // A credential whose role reads containers, objects, and snapshots, and nothing more.
        private static async Task<CredentialSecret> ReaderAsync(WardenHarness h, Tenant tenant, CancellationToken ct)
        {
            DatabaseDriverBase db = h.Server.Database!;
            UserRole role = await db.Roles.CreateAsync(new UserRole { TenantId = tenant.Id, Name = "SnapshotReader" }, ct).ConfigureAwait(false);
            Permission permission = await db.Permissions.CreateAsync(new Permission { TenantId = tenant.Id, Name = "snapshot-reader", ResourceTypes = new List<ResourceTypeEnum> { ResourceTypeEnum.Container, ResourceTypeEnum.Object, ResourceTypeEnum.Snapshot, ResourceTypeEnum.SnapshotContent }, OperationTypes = new List<OperationTypeEnum> { OperationTypeEnum.Read } }, ct).ConfigureAwait(false);
            await db.RolePermissionMaps.CreateAsync(new RolePermissionMap { TenantId = tenant.Id, RoleId = role.Id, PermissionId = permission.Id }, ct).ConfigureAwait(false);
            return await h.CredentialAsync(tenant.Id, "reader@snap-a.example", "SnapshotReader", null, ct).ConfigureAwait(false);
        }

        private static async Task<WardenRestReply> SendAsync(WardenHarness h, CredentialSecret who, HttpMethod method, string path, string? json, int status, CancellationToken ct)
        {
            WardenRestReply reply = await h.HttpAsync(method, h.RestUrl + "/v1.0/containers" + path, WardenHarness.Headers(who), json == null ? null : new StringContent(json, Encoding.UTF8, "application/json"), ct).ConfigureAwait(false);
            Check.Equal(status, reply.Status, method + " " + path + ": " + reply);
            return reply;
        }

        private static Task<WardenRestReply> GetAsync(WardenSmbFixture f, CredentialSecret who, string path, int status, CancellationToken ct)
        {
            return SendAsync(f.Harness, who, HttpMethod.Get, "/open" + path, null, status, ct);
        }

        private static Task<string> SnapshotAsync(WardenSmbFixture f, CredentialSecret who, string name, CancellationToken ct)
        {
            return SnapshotAsync(f.Harness, who, name, ct);
        }

        private static async Task<string> SnapshotAsync(WardenHarness h, CredentialSecret who, string name, CancellationToken ct)
        {
            WardenRestReply made = await SendAsync(h, who, HttpMethod.Post, "/open/snapshots", "{\"Name\":\"" + name + "\"}", 201, ct).ConfigureAwait(false);
            using (JsonDocument body = made.Json()) return body.RootElement.GetProperty("Id").GetString()!;
        }

        private static async Task<string> TokenAsync(WardenSmbFixture f, CredentialSecret who, string name, CancellationToken ct)
        {
            using (JsonDocument body = (await GetAsync(f, who, "/snapshots/" + name, 200, ct).ConfigureAwait(false)).Json())
                return SmbPreviousVersions.TokenOf(body.RootElement.GetProperty("AsOfUtc").GetDateTime().ToUniversalTime());
        }

        private static async Task DeleteSnapshotAsync(WardenSmbFixture f, CredentialSecret who, string id, CancellationToken ct)
        {
            await SendAsync(f.Harness, who, HttpMethod.Delete, "/open/snapshots/" + id, null, 204, ct).ConfigureAwait(false);
        }

        private static async Task<string> NamesAsync(SmbTestClient c, string path, CancellationToken ct)
        {
            OpenCifsClientDirectoryEntry[] entries = await c.Share.Directories.EnumerateAsync(path, null, ct).ConfigureAwait(false);
            return String.Join(",", entries.Select(e => e.FileName).Where(name => name != "." && name != "..").OrderBy(name => name, StringComparer.Ordinal));
        }

        private static async Task<string> TextAsync(NfsTestMount m, string path, CancellationToken ct)
        {
            NfsTestResult read = await m.ReadAllAsync(path, ct).ConfigureAwait(false);
            Ok(read, "read " + path);
            return Encoding.UTF8.GetString(read.Data!);
        }

        private static async Task<OpenNfsV3Status> StatusAsync(NfsTestMount m, byte[] handle, CancellationToken ct)
        {
            return (await m.Client.Files.GetAttributesV3Async(handle, ct).ConfigureAwait(false)).Status;
        }

        private static void Ok(NfsTestResult result, string what)
        {
            Check.Equal(OpenNfsV3Status.Ok, result.Status, what);
        }

        private static void Refused(NfsTestResult result, string what)
        {
            Check.Equal(OpenNfsV3Status.AccessDenied, result.Status, what);
        }
    }
}
