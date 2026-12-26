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
                    new TestCaseDescriptor(_SuiteId, "NodeClients", "They hold between clients of Warden and a node's own SMB and NFS clients, in both directions", NodeClientsAsync, null, durable),
                    new TestCaseDescriptor(_SuiteId, "KilledWarden", "What clients of a killed Warden held is released after its lease and not before; the other Warden stays usable", KilledWardenAsync, null, durable),
                    new TestCaseDescriptor(_SuiteId, "KilledNode", "A killed node loses no lock or share mode of a Warden client, which goes on over the other node", KilledNodeAsync, null, durable),
                    new TestCaseDescriptor(_SuiteId, "NodesDown", "While no node answers, opens, locks, and reads are refused; closing and unlocking work", NodesDownAsync, null, durable),
                    new TestCaseDescriptor(_SuiteId, "LeaseLost", "A Warden whose lease ended closes its SMB connections, registers under a new name, and serves again", LeaseLostAsync, null, durable),
                    new TestCaseDescriptor(_SuiteId, "Notifications", "A client that watches a folder hears of changes made over REST, by another connection, through another Warden, and at a node; clients of another tenant or without the right to read do not", NotificationsAsync, null, durable),
                    new TestCaseDescriptor(_SuiteId, "RecordedOnce", "A lock, a refused lock, and an unlock through Warden are recorded once by Warden and once by the node, and the node's gauges count what Warden's clients hold", RecordedOnceAsync, null, durable),
                    new TestCaseDescriptor(_SuiteId, "SizesDuringFlush", "Asking either Warden for a file while a client's writes are being committed gives the size with the writes, never the one before", SizesDuringFlushAsync)
                });
        }

        private static async Task<WardenSmbStateSetup> SetupAsync(CancellationToken ct, int nodes = 2)
        {
            WardenSmbFixture f = await WardenSmbFixture.StartAsync(null, ct, o =>
            {
                // A Memory node keeps its state itself: both Wardens front the one node.
                bool durable = TestTarget.Current == TestTargetEnum.Durable;
                o.NodeCount = durable ? nodes : 1;
                o.Cluster = durable;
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
