namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Reflection;
    using System.Runtime.CompilerServices;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Server;
    using OpenNFS.Server.State;
    using PepperX.Core.FileState;
    using PepperX.Core.Models;
    using PepperX.Core.Nfs;
    using PepperX.Warden.Core.Backend;
    using PepperX.Warden.Server.DataPlane;
    using PepperX.Warden.Server.DataPlane.Nfs;
    using Touchstone.Core;

    /// <summary>
    /// The NFSv3 clients a server tells that it lost their locks (archive/FILE_PROTOCOLS_PLAN.md L12): their records and what they are still to
    /// be told, in every store and through every wrapper of one, and that one server alone tells each client.
    /// </summary>
    public static class NfsMonitorSuite
    {
        #region Private-Members

        private const string _SuiteId = "NfsMonitor";
        private const string _A = "node-a-nfs";
        private const string _B = "node-b-nfs";
        private static readonly string[] _Six = new string[]
        {
            nameof(INfsStateStore.UpsertMonitoredClientAsync), nameof(INfsStateStore.GetMonitoredClientsAsync), nameof(INfsStateStore.RemoveMonitoredClientAsync),
            nameof(INfsStateStore.CaptureMonitoredClientsAsync), nameof(INfsStateStore.GetClientNotificationsAsync), nameof(INfsStateStore.CompleteClientNotificationAsync)
        };

        // For state kept by path. Every file here has an identity, so a rename moves nothing.
        private static readonly string[] _ByPath = new string[] { nameof(INfsStateStore.HasStateForSourcePathAsync), nameof(INfsStateStore.MoveSourcePathStateAsync), nameof(INfsStateStore.GetSourcePathMovesAsync) };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite (Durable target; retarget for Memory).
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(_SuiteId, "NFSv3 clients to tell of a failure (L12)", new List<TestCaseDescriptor>
            {
                Case("EveryMember", "No NFS state store of a node or of Warden leaves a member of the library's interface to its default, which does nothing", _ => EveryMemberAsync()),
                Case("Contract", "The six calls keep, find, turn into notifications, and remove records, on both controllers and through the recorder", ContractAsync),
                Case("Grace", "A grace period turns the records of its instances into notifications with it; an instance that is unregistered leaves none", GraceAsync),
                Case("Claim", "A notification is given to one controller, to another when the first stops, and to the first again when it starts over", ClaimAsync),
                Case("Idle", "A client that locked long ago is forgotten when it holds nothing, and kept while it holds a lock", IdleAsync),
                Case("Warden", "The six calls through Warden's store: a Warden sees its own clients, the nodes notify when it restarts, and any Warden, but no node, takes the notification", WardenAsync)
            });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(_SuiteId, id, name, body, skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable");
        }

        private static NfsStateMonitoredClient Client(string instance, string name, string address, int state, DateTimeOffset now, string? server = "10.0.0.1")
        {
            return new NfsStateMonitoredClient(instance, name, address, server, state, now);
        }

        private static string Text(IEnumerable<NfsStateMonitoredClient> clients)
        {
            return String.Join(",", clients.Select(c => c.InstanceId + "/" + c.ClientName + "/" + c.ClientAddress + "/" + c.ServerAddress + "/" + c.ClientState).OrderBy(t => t, StringComparer.Ordinal));
        }

        private static string Names(IEnumerable<NfsStateClientNotification> notifications)
        {
            return String.Join(",", notifications.Select(n => n.Client.ClientName).OrderBy(t => t, StringComparer.Ordinal));
        }

        private static Task EveryMemberAsync()
        {
            int stores = 0;
            foreach (Type type in typeof(NfsStateForwarder).Assembly.GetTypes().Concat(typeof(WardenNfsStateStore).Assembly.GetTypes()))
            {
                if (!typeof(INfsStateStore).IsAssignableFrom(type) || type.IsInterface) continue;
                stores++;
                InterfaceMapping map = type.GetInterfaceMap(typeof(INfsStateStore));
                for (int i = 0; i < map.InterfaceMethods.Length; i++)
                {
                    if (_ByPath.Contains(map.InterfaceMethods[i].Name)) continue;
                    Check.True(map.TargetMethods[i] != null && map.TargetMethods[i].DeclaringType != typeof(INfsStateStore), type.Name + " implements " + map.InterfaceMethods[i].Name);
                }
            }

            Check.True(stores >= 5, "stores and wrappers looked at: " + stores);
            foreach (string name in _Six) Check.Equal(typeof(NfsStateForwarder), typeof(NfsStateRecorder).GetMethod(name)!.DeclaringType!, "the recorder passes " + name + " on");
            return Task.CompletedTask;
        }

        private static async Task ContractAsync(CancellationToken ct)
        {
            await using (FsStateNodes nodes = await FsStateNodes.CreateAsync(ct).ConfigureAwait(false))
            {
                // The recorder uses the file system for OPEN and LOCK alone.
                PepperXNfsFileSystem unused = (PepperXNfsFileSystem)RuntimeHelpers.GetUninitializedObject(typeof(PepperXNfsFileSystem));
                await ContractAsync(nodes.A.Nfs, nodes.B.Nfs, nodes.Clock.GetUtcNow(), ct).ConfigureAwait(false);
                await ContractAsync(new NfsStateRecorder(nodes.A.Nfs, unused), new NfsStateRecorder(nodes.B.Nfs, unused), nodes.Clock.GetUtcNow(), ct).ConfigureAwait(false);
            }
        }

        private static async Task ContractAsync(INfsStateStore a, INfsStateStore b, DateTimeOffset now, CancellationToken ct)
        {
            NfsStateMonitoredClient first = Client(_A, "host-1", "10.0.1.1", 3, now);
            await a.UpsertMonitoredClientAsync(first, ct).ConfigureAwait(false);
            await a.UpsertMonitoredClientAsync(Client(_A, "host-1", "10.0.1.1", 5, now), ct).ConfigureAwait(false);
            await a.UpsertMonitoredClientAsync(Client(_A, "host-1", "10.0.1.2", 3, now), ct).ConfigureAwait(false);
            await a.UpsertMonitoredClientAsync(Client(_A, "host-1", "10.0.1.1", 3, now, null), ct).ConfigureAwait(false);
            await b.UpsertMonitoredClientAsync(Client(_B, "host-1", "10.0.1.1", 3, now), ct).ConfigureAwait(false);
            await b.UpsertMonitoredClientAsync(Client(_B, "Host-1", "fe80::1", 7, now), ct).ConfigureAwait(false);
            Check.Equal("node-a-nfs/host-1/10.0.1.1//3,node-a-nfs/host-1/10.0.1.1/10.0.0.1/5,node-a-nfs/host-1/10.0.1.2/10.0.0.1/3,node-b-nfs/host-1/10.0.1.1/10.0.0.1/3",
                Text(await b.GetMonitoredClientsAsync("host-1", ct).ConfigureAwait(false)), "clients by name, of every instance; the second record of one replaced the first");
            Check.Equal(5, (await a.GetMonitoredClientsAsync(null, ct).ConfigureAwait(false)).Count, "every client");

            await b.RemoveMonitoredClientAsync(Client(_A, "host-1", "10.0.1.2", 99, now), ct).ConfigureAwait(false);
            await b.RemoveMonitoredClientAsync(Client(_A, "nobody", "10.0.1.2", 99, now), ct).ConfigureAwait(false);
            Check.Equal(4, (await a.GetMonitoredClientsAsync(null, ct).ConfigureAwait(false)).Count, "one removed, an unknown one ignored");

            Check.Equal(0, (await b.CaptureMonitoredClientsAsync(new string[] { "node-c-nfs" }, now, ct).ConfigureAwait(false)).Count, "nothing to capture");
            IReadOnlyList<NfsStateClientNotification> captured = await b.CaptureMonitoredClientsAsync(new string[] { _A }, now, ct).ConfigureAwait(false);
            Check.Equal(2, captured.Count, "A's clients");
            int state = captured[0].State;
            Check.True(state > 0 && (state & 1) == 1 && captured[1].State == state, "one odd state number for both: " + state + ", " + captured[1].State);
            Check.Equal(2, (await a.GetMonitoredClientsAsync(null, ct).ConfigureAwait(false)).Count, "their records are gone, B's stay");
            IReadOnlyList<NfsStateClientNotification> pending = await a.GetClientNotificationsAsync(ct).ConfigureAwait(false);
            Check.Equal(2, pending.Count, "both are pending on the other controller");
            Check.True(pending.All(n => n.State == state && n.CapturedUtc == now && n.Client.InstanceId == _A), "as they were captured");

            await a.UpsertMonitoredClientAsync(Client(_A, "host-1", "10.0.1.1", 5, now), ct).ConfigureAwait(false);
            IReadOnlyList<NfsStateClientNotification> newer = await a.CaptureMonitoredClientsAsync(new string[] { _A }, now.AddSeconds(5), ct).ConfigureAwait(false);
            Check.True(newer.Count == 1 && newer[0].State != state && (newer[0].State & 1) == 1, "a new number for the next failure");
            Check.Equal(2, (await b.GetClientNotificationsAsync(ct).ConfigureAwait(false)).Count, "it replaced the one that was pending for the same client");
            await b.CompleteClientNotificationAsync(new NfsStateClientNotification(first, state, now), ct).ConfigureAwait(false);
            Check.Equal(2, (await b.GetClientNotificationsAsync(ct).ConfigureAwait(false)).Count, "completing the older one leaves the newer");
            foreach (NfsStateClientNotification notification in await b.GetClientNotificationsAsync(ct).ConfigureAwait(false)) await b.CompleteClientNotificationAsync(notification, ct).ConfigureAwait(false);
            Check.Equal(0, (await a.GetClientNotificationsAsync(ct).ConfigureAwait(false)).Count, "all are done");
            foreach (NfsStateMonitoredClient left in await a.GetMonitoredClientsAsync(null, ct).ConfigureAwait(false)) await a.RemoveMonitoredClientAsync(left, ct).ConfigureAwait(false);
        }

        private static async Task GraceAsync(CancellationToken ct)
        {
            await using (FsStateNodes nodes = await FsStateNodes.CreateAsync(ct).ConfigureAwait(false))
            {
                await nodes.A.RegisterNfsInstanceAsync(_A, ct).ConfigureAwait(false);
                await nodes.B.RegisterNfsInstanceAsync(_B, ct).ConfigureAwait(false);
                DateTimeOffset now = nodes.Clock.GetUtcNow();
                await nodes.A.Nfs.UpsertMonitoredClientAsync(Client(_A, "host-a", "10.0.1.1", 3, now), ct).ConfigureAwait(false);
                await nodes.B.Nfs.UpsertMonitoredClientAsync(Client(_B, "host-b", "10.0.1.2", 3, now), ct).ConfigureAwait(false);
                await nodes.AdvanceAsync(TimeSpan.FromSeconds(FsStateNodes.LeaseSeconds + 5), new string[] { _B }, new string[0], ct).ConfigureAwait(false);
                Check.Equal(1, await nodes.B.FailLapsedNfsInstancesAsync(ct).ConfigureAwait(false), "A lapsed");
                Check.NotNull(await nodes.B.Nfs.GetGracePeriodAsync(ct).ConfigureAwait(false), "a grace period runs");
                Check.Equal("host-a", Names(await nodes.B.Nfs.GetClientNotificationsAsync(ct).ConfigureAwait(false)), "A's client is to be told, B's is not");
                Check.Equal("host-b", String.Join(",", (await nodes.B.Nfs.GetMonitoredClientsAsync(null, ct).ConfigureAwait(false)).Select(c => c.ClientName)), "B's stays recorded");
                await nodes.B.Nfs.UnregisterInstanceAsync(_B, ct).ConfigureAwait(false);
                Check.Equal(0, (await nodes.B.Nfs.GetMonitoredClientsAsync(null, ct).ConfigureAwait(false)).Count, "nothing of an unregistered instance is left");
                Check.Equal("host-a", Names(await nodes.B.Nfs.GetClientNotificationsAsync(ct).ConfigureAwait(false)), "and nobody is told of it");
            }
        }

        private static async Task ClaimAsync(CancellationToken ct)
        {
            await using (FsStateNodes nodes = await FsStateNodes.CreateAsync(ct).ConfigureAwait(false))
            {
                IClusterNfsStateStore a = nodes.A.Nfs;
                IClusterNfsStateStore b = nodes.B.Nfs;
                TimeSpan lease = TimeSpan.FromSeconds(30);
                DateTimeOffset now = nodes.Clock.GetUtcNow();
                for (int i = 0; i < 20; i++) await a.UpsertMonitoredClientAsync(Client(_A, "host-" + i, "10.0.1." + (i + 1), 3, now), ct).ConfigureAwait(false);
                await a.UpsertMonitoredClientAsync(Client("warden-1", "remote", "10.0.1.99", 3, now), ct).ConfigureAwait(false);
                await a.CaptureMonitoredClientsAsync(new string[] { _A, "warden-1" }, now, ct).ConfigureAwait(false);

                Task<IReadOnlyList<NfsStateClientNotification>>[] race = Enumerable.Range(0, 8)
                    .Select(i => Task.Run(() => (i % 2 == 0 ? a : b).ClaimClientNotificationsAsync("node-" + i, false, false, lease, now, ct))).ToArray();
                IReadOnlyList<NfsStateClientNotification>[] got = await Task.WhenAll(race).ConfigureAwait(false);
                Check.Equal(20, got.Sum(g => g.Count), "every notification is given once");
                Check.Equal(20, got.SelectMany(g => g).Select(n => n.Client.ClientName).Distinct().Count(), "and each to one");
                foreach (NfsStateClientNotification sent in got.SelectMany(g => g)) await b.CompleteClientNotificationAsync(sent, ct).ConfigureAwait(false);

                Check.Equal("remote", Names(await a.ClaimClientNotificationsAsync("warden-2", false, true, lease, now, ct).ConfigureAwait(false)), "a server outside the cluster tells the clients of such servers");
                Check.Equal(0, (await b.ClaimClientNotificationsAsync("warden-3", false, true, lease, now, ct).ConfigureAwait(false)).Count, "one of them");
                Check.Equal(0, (await b.ClaimClientNotificationsAsync("warden-2", true, true, lease, now.AddSeconds(20), ct).ConfigureAwait(false)).Count, "which still sends");
                Check.Equal(0, (await b.ClaimClientNotificationsAsync("warden-3", false, true, lease, now.AddSeconds(40), ct).ConfigureAwait(false)).Count, "and kept its claim by saying so");
                Check.Equal("remote", Names(await b.ClaimClientNotificationsAsync("warden-3", false, true, lease, now.AddSeconds(51), ct).ConfigureAwait(false)), "another takes over when it does not any more");
                Check.Equal("remote", Names(await b.ClaimClientNotificationsAsync("warden-3", false, true, lease, now.AddSeconds(52), ct).ConfigureAwait(false)), "one that started over gets it again");
                await a.UpsertMonitoredClientAsync(Client("warden-1", "remote", "10.0.1.99", 3, now), ct).ConfigureAwait(false);
                await a.CaptureMonitoredClientsAsync(new string[] { "warden-1" }, now.AddSeconds(53), ct).ConfigureAwait(false);
                Check.Equal("remote", Names(await a.ClaimClientNotificationsAsync("warden-2", true, true, lease, now.AddSeconds(53), ct).ConfigureAwait(false)), "a newer one is nobody's yet");
            }
        }

        private static async Task IdleAsync(CancellationToken ct)
        {
            await using (FsStateNodes nodes = await FsStateNodes.CreateAsync(ct).ConfigureAwait(false))
            {
                await nodes.A.RegisterNfsInstanceAsync(_A, ct).ConfigureAwait(false);
                DateTimeOffset now = nodes.Clock.GetUtcNow();
                await nodes.A.Nfs.UpsertMonitoredClientAsync(Client(_A, "locks", "10.0.1.1", 3, now), ct).ConfigureAwait(false);
                await nodes.A.Nfs.UpsertMonitoredClientAsync(Client(_A, "idle", "10.0.1.2", 3, now), ct).ConfigureAwait(false);
                await nodes.A.Nfs.UpsertMonitoredClientAsync(Client(_A, "recent", "10.0.1.3", 3, now.AddHours(20)), ct).ConfigureAwait(false);
                string file = NfsStateFileKeys.Create(new NfsFileHandleIdentity(PepperXNfsFileSystem.IdentityScheme, "container/7"));
                NfsStateLock held = new NfsStateLock(file, _A + "|locks", _A, new NfsLockOwner("locks", Encoding.UTF8.GetBytes("o"), 1), new NfsLockRange(0, 10), true);
                Check.True((await nodes.A.Nfs.TryAcquireLockAsync(held, NfsStateConflictScope.AllInstances, now, ct).ConfigureAwait(false)).Granted, "locked");
                await nodes.A.Nfs.RemoveExpiredClientsAsync(now.AddHours(25), ct).ConfigureAwait(false);
                Check.Equal("locks,recent", String.Join(",", (await nodes.A.Nfs.GetMonitoredClientsAsync(null, ct).ConfigureAwait(false)).Select(c => c.ClientName).OrderBy(n => n, StringComparer.Ordinal)), "who is still recorded");
            }
        }

        private static async Task WardenAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, false, false, false, null, ct).ConfigureAwait(false))
            using (NfsNodeClient node = new NfsNodeClient(NodeEndpointList.Single("127.0.0.1", new Uri(server.BaseUrl).Port), 4, TimeSpan.FromSeconds(10)))
            {
                string id = "warden-" + Guid.NewGuid().ToString("N");
                string secret = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
                await using (FileStateInstanceClient first = await RegisteredAsync(node, id, secret, ct).ConfigureAwait(false))
                await using (FileStateInstanceClient second = await RegisteredAsync(node, "warden-" + Guid.NewGuid().ToString("N"), secret, ct).ConfigureAwait(false))
                {
                    WardenNfsStateStore a = Store(first);
                    WardenNfsStateStore b = Store(second);
                    DateTimeOffset now = DateTimeOffset.UtcNow;
                    await a.UpsertMonitoredClientAsync(Client(WardenNfsStateStore.LibraryInstanceId, "host-1", "10.0.1.1", 3, now), ct).ConfigureAwait(false);
                    await a.UpsertMonitoredClientAsync(Client(WardenNfsStateStore.LibraryInstanceId, "host-2", "10.0.1.2", 3, now, null), ct).ConfigureAwait(false);
                    await b.UpsertMonitoredClientAsync(Client(WardenNfsStateStore.LibraryInstanceId, "host-1", "10.0.1.1", 3, now), ct).ConfigureAwait(false);
                    Check.Equal("warden/host-1/10.0.1.1/10.0.0.1/3", Text(await a.GetMonitoredClientsAsync("host-1", ct).ConfigureAwait(false)), "its own client by name, under the ID the library knows");
                    Check.Equal(2, (await a.GetMonitoredClientsAsync(null, ct).ConfigureAwait(false)).Count, "all of its own");
                    await b.RemoveMonitoredClientAsync(Client(WardenNfsStateStore.LibraryInstanceId, "host-1", "10.0.1.1", 3, now), ct).ConfigureAwait(false);
                    Check.Equal(0, (await b.GetMonitoredClientsAsync(null, ct).ConfigureAwait(false)).Count, "removed");
                    Check.Equal(2, (await a.GetMonitoredClientsAsync(null, ct).ConfigureAwait(false)).Count, "and nothing of the other Warden with it");
                    Check.Throws<NotSupportedException>(() => _ = a.CaptureMonitoredClientsAsync(new string[] { id }, now, ct), "the nodes capture");

                    // A client that holds a lock, so that the restart begins a grace period.
                    IClusterNfsStateStore nodes = server.Server.FileState!.Nfs;
                    string file = NfsStateFileKeys.Create(new NfsFileHandleIdentity(PepperXNfsFileSystem.IdentityScheme, "container/7"));
                    NfsStateLock held = new NfsStateLock(file, id + "|t|host-1", id, new NfsLockOwner("host-1", Encoding.UTF8.GetBytes("o"), 1), new NfsLockRange(0, 10), true);
                    Check.True((await nodes.TryAcquireLockAsync(held, NfsStateConflictScope.AllInstances, now, ct).ConfigureAwait(false)).Granted, "locked");
                    await first.StopAsync(false).ConfigureAwait(false);
                    await using (FileStateInstanceClient again = await RegisteredAsync(node, id, secret, ct).ConfigureAwait(false))
                    {
                        WardenNfsStateStore restarted = Store(again);
                        Check.Equal(0, (await restarted.GetMonitoredClientsAsync(null, ct).ConfigureAwait(false)).Count, "the restarted Warden starts with none");
                        IReadOnlyList<NfsStateClientNotification> pending = await b.GetClientNotificationsAsync(ct).ConfigureAwait(false);
                        Check.Equal("host-1,host-2", Names(pending), "both clients are to be told");
                        Check.True(pending.All(n => n.Client.InstanceId == id && Math.Abs((n.CapturedUtc - DateTimeOffset.UtcNow).TotalSeconds) < 30), "by the Warden's name on the nodes, with the time of the failure");
                        Check.Equal(0, (await nodes.ClaimClientNotificationsAsync("node", false, false, TimeSpan.FromSeconds(30), DateTimeOffset.UtcNow, ct).ConfigureAwait(false)).Count, "not by a node");
                        IReadOnlyList<NfsStateClientNotification> claimed = await b.ClaimNotificationsAsync(false, ct).ConfigureAwait(false);
                        Check.Equal("host-1,host-2", Names(claimed), "the other Warden takes them");
                        Check.Equal(0, (await restarted.ClaimNotificationsAsync(false, ct).ConfigureAwait(false)).Count, "alone");
                        foreach (NfsStateClientNotification sent in claimed) await b.CompleteClientNotificationAsync(sent, ct).ConfigureAwait(false);
                        Check.Equal(0, (await restarted.GetClientNotificationsAsync(ct).ConfigureAwait(false)).Count, "done");
                    }

                    await second.StopAsync(false).ConfigureAwait(false);
                    await Check.ThrowsAsync<System.IO.IOException>(() => b.UpsertMonitoredClientAsync(Client(WardenNfsStateStore.LibraryInstanceId, "late", "10.0.1.3", 3, now), ct), "without the nodes no client is recorded, and none gets a lock").ConfigureAwait(false);
                }
            }
        }

        private static WardenNfsStateStore Store(FileStateInstanceClient instance)
        {
            return new WardenNfsStateStore(instance, _ => null, _ => null, (_, _) => Task.FromResult<WardenNfsPrincipal?>(null), null);
        }

        private static async Task<FileStateInstanceClient> RegisteredAsync(NfsNodeClient node, string id, string secret, CancellationToken ct)
        {
            FileStateInstanceClient instance = new FileStateInstanceClient(node, PepperX.Core.Enums.FileStateProtocolEnum.Nfs, new FixedFileStateHost(id, secret), null);
            instance.Start();
            Check.True(await instance.WaitAsync(TimeSpan.FromSeconds(20), ct).ConfigureAwait(false), "registered");
            return instance;
        }

        #endregion
    }
}
