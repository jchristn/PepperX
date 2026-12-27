namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;
    using OpenNFS.Server.Delegations;
    using OpenNFS.Server;
    using OpenNFS.Server.State;
    using PepperX.Core.FileState;
    using Touchstone.Core;

    /// <summary>
    /// File protocol locks, opens, and share modes (archive/FILE_PROTOCOLS_PLAN.md FP5.4): conflicts between two controllers on one
    /// database, client and instance lease expiry, grace-period reclaim, share modes, delegation recall, SMB compare-and-swap,
    /// break delivery between controllers, and a controller's death releasing its state after the lease (SMB) or the lease plus
    /// the grace period (NFS).
    /// </summary>
    public static class FsLockSuite
    {
        #region Private-Members

        private const string _SuiteId = "FsLock";
        private const string _InstanceA = "node-a";
        private const string _InstanceB = "node-b";
        private const uint _AccessRead = 1U;
        private const uint _AccessWrite = 2U;
        private const uint _AccessBoth = 3U;
        private const uint _DenyNone = 0U;
        private const uint _DenyRead = 1U;
        private const uint _DenyWrite = 2U;
        private const uint _SmbReadData = 0x1U;
        private const uint _SmbWriteData = 0x2U;
        private const uint _SmbShareRead = 0x1U;
        private const uint _SmbShareNone = 0x0U;
        private static readonly string[] _None = new string[0];
        private static readonly string[] _OnlyB = new string[] { _InstanceB };
        private static readonly string[] _Both = new string[] { _InstanceA, _InstanceB };

        #endregion

        #region Public-Members

        /// <summary>
        /// Cases skipped on the Memory target, with the reason.
        /// </summary>
        public static IReadOnlyDictionary<string, string> MemorySkips { get; } = new Dictionary<string, string>
        {
            { "ReservationColumns", "Memory mode keeps the library's own records; there are no reservation rows" },
            { "NfsGraceCountsNlm", "Memory mode has one controller, and its state ends with it: there is nothing to reclaim" },
            { "NfsClientLapsesBeforeNode", "Memory mode has one controller, and its state ends with it: there is nothing to reclaim" },
            { "ServerWiring", "Two controllers sharing state exist only in Durable mode" }
        };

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
                displayName: "File protocols: locks, opens, and share modes",
                cases: new List<TestCaseDescriptor>
                {
                    Case("NfsLockConflictAcrossNodes", "NFS byte-range locks conflict across two controllers", NfsLockConflictAcrossNodesAsync),
                    Case("NfsLockRaceOneWinner", "Concurrent NFS lock requests from two controllers: one wins", NfsLockRaceOneWinnerAsync),
                    Case("NfsPosixRanges", "NFS lock ranges split, merge, and release like POSIX locks", NfsPosixRangesAsync),
                    Case("NfsShareReservations", "NFS share reservations conflict across two controllers", NfsShareReservationsAsync),
                    Case("NfsDelegationRecall", "A conflicting open on another controller recalls a delegation", NfsDelegationRecallAsync),
                    Case("NfsClientLeaseExpiry", "An expired NFS client stops conflicting and the janitor removes its state", NfsClientLeaseExpiryAsync),
                    Case("NfsInstanceLease", "Instance leases renew, lapse, and refuse renewal once lapsed", NfsInstanceLeaseAsync),
                    Case("NfsGraceReclaim", "A dead controller's NFS state is reclaimed through another controller in the grace period", NfsGraceReclaimAsync),
                    Case("NfsNodeDeathReleases", "A dead controller's NFS state is released after the lease plus the grace period", NfsNodeDeathReleasesAsync),
                    Case("NfsGraceCountsNlm", "Grace starts without the janitor, and an NFSv4.1 client that finishes reclaiming does not end it for an NLM client", NfsGraceCountsNlmAsync),
                    Case("NfsClientLapsesBeforeNode", "The lock of a client whose lease ends shortly before its dead controller's is held for reclaim", NfsClientLapsesBeforeNodeAsync),
                    Case("SmbCompareAndSwap", "SMB file state round-trips between controllers and replaces by version", SmbCompareAndSwapAsync),
                    Case("SmbLockIdentity", "A failed SMB LOCK can take back the lock objects it added", SmbLockIdentityAsync),
                    Case("SmbDetachMark", "A lost SMB connection's open is marked detached; a released one does not come back", SmbDetachMarkAsync),
                    Case("SmbShareModeRace", "Concurrent exclusive SMB opens from two controllers: one wins", SmbShareModeRaceAsync),
                    Case("SmbLeaseRoundTrip", "SMB oplocks, file leases, and directory leases round-trip", SmbLeaseRoundTripAsync),
                    Case("SmbNodeDeathReleases", "A dead controller's SMB state is released when its lease lapses", SmbNodeDeathReleasesAsync),
                    Case("SmbStatistics", "SMB opens, locks, and caching grants are counted", SmbStatisticsAsync),
                    Case("SmbBreakAcrossNodes", "A break request reaches the controller that owns the open", SmbBreakAcrossNodesAsync),
                    Case("SmbWaitForChange", "A waiter on one controller wakes when another changes the file", SmbWaitForChangeAsync),
                    Case("ReservationColumns", "Share reservations are stored with protocol-neutral access and deny bits", ReservationColumnsAsync),
                    Case("ServerWiring", "Two servers on one database share file protocol state and the janitor runs its pass", ServerWiringAsync)
                });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string caseId, string displayName, Func<FsStateNodes, CancellationToken, Task> body)
        {
            if (!PostgresTestFixture.IsAvailable())
            {
                return new TestCaseDescriptor(_SuiteId, caseId, displayName, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            }

            return new TestCaseDescriptor(_SuiteId, caseId, displayName, async ct =>
            {
                if (String.Equals(caseId, "ServerWiring", StringComparison.Ordinal))
                {
                    await body(null!, ct).ConfigureAwait(false);
                    return;
                }

                await using (FsStateNodes nodes = await FsStateNodes.CreateAsync(ct).ConfigureAwait(false))
                {
                    await body(nodes, ct).ConfigureAwait(false);
                }
            });
        }

        private static string NewFile()
        {
            return "fs-test:/" + Guid.NewGuid().ToString("N");
        }

        private static OpenCifsSharedFileKey NewSmbFile()
        {
            return new OpenCifsSharedFileKey("vol-" + Guid.NewGuid().ToString("N").Substring(0, 8), (ulong)Random.Shared.NextInt64(1, Int64.MaxValue));
        }

        private static async Task<string> ClientAsync(IClusterNfsStateStore store, string identity, string instanceId, DateTimeOffset expires, CancellationToken token)
        {
            string key = identity + "@" + instanceId + "#" + Guid.NewGuid().ToString("N").Substring(0, 6);
            await store.UpsertClientAsync(new NfsStateClient(key, identity, instanceId, "nfs4", expires), token).ConfigureAwait(false);
            return key;
        }

        private static NfsStateLock Lock(string file, string clientKey, string instanceId, string owner, ulong offset, ulong length, bool exclusive)
        {
            NfsLockOwner lockOwner = new NfsLockOwner(owner, Encoding.UTF8.GetBytes(owner), 1);
            return new NfsStateLock(file, clientKey, instanceId, lockOwner, new NfsLockRange(offset, length), exclusive);
        }

        private static async Task RegisterNfsAsync(FsStateNodes nodes, CancellationToken token)
        {
            await nodes.A.RegisterNfsInstanceAsync(_InstanceA, token).ConfigureAwait(false);
            await nodes.B.RegisterNfsInstanceAsync(_InstanceB, token).ConfigureAwait(false);
        }

        private static DateTimeOffset In(FsStateNodes nodes, int seconds)
        {
            return nodes.Clock.GetUtcNow().AddSeconds(seconds);
        }

        private static async Task NfsLockConflictAcrossNodesAsync(FsStateNodes nodes, CancellationToken ct)
        {
            await RegisterNfsAsync(nodes, ct);
            string file = NewFile();
            string ca = await ClientAsync(nodes.A.Nfs, "client-a", _InstanceA, In(nodes, 300), ct);
            string cb = await ClientAsync(nodes.B.Nfs, "client-b", _InstanceB, In(nodes, 300), ct);
            DateTimeOffset now = nodes.Clock.GetUtcNow();

            NfsStateLockResult held = await nodes.A.Nfs.TryAcquireLockAsync(Lock(file, ca, _InstanceA, "owner-a", 0, 100, true), NfsStateConflictScope.AllInstances, now, ct);
            Check.True(held.Granted, "A takes an exclusive lock on bytes 0 to 99");

            NfsStateLockResult overlap = await nodes.B.Nfs.TryAcquireLockAsync(Lock(file, cb, _InstanceB, "owner-b", 50, 100, false), NfsStateConflictScope.AllInstances, now, ct);
            Check.False(overlap.Granted, "B's overlapping shared lock is denied");
            Check.NotNull(overlap.Conflict, "the denial names the conflicting lock");
            Check.Equal(ca, overlap.Conflict!.ClientKey, "the conflict is A's client");
            Check.Equal(0UL, overlap.Conflict.FirstByte, "the conflict starts at byte 0");
            Check.Equal(99UL, overlap.Conflict.LastByte, "the conflict ends at byte 99");

            NfsStateLockResult test = await nodes.B.Nfs.TestLockAsync(Lock(file, cb, _InstanceB, "owner-b", 99, 1, false), NfsStateConflictScope.AllInstances, now, ct);
            Check.False(test.Granted, "testing byte 99 from B reports the conflict");

            NfsStateLockResult beside = await nodes.B.Nfs.TryAcquireLockAsync(Lock(file, cb, _InstanceB, "owner-b", 100, 100, true), NfsStateConflictScope.AllInstances, now, ct);
            Check.True(beside.Granted, "B's lock on bytes 100 to 199 does not overlap and is granted");

            NfsStateLockResult other = await nodes.B.Nfs.TryAcquireLockAsync(Lock(NewFile(), cb, _InstanceB, "owner-b", 0, 0, true), NfsStateConflictScope.AllInstances, now, ct);
            Check.True(other.Granted, "a whole-file lock on another file is granted");

            NfsStateLockResult scoped = await nodes.B.Nfs.TestLockAsync(Lock(file, cb, _InstanceB, "owner-b2", 0, 10, true), NfsStateConflictScope.OtherInstances, now, ct);
            Check.False(scoped.Granted, "a lock held through another instance conflicts in the other-instances scope");

            await nodes.A.Nfs.ReleaseLockAsync(Lock(file, ca, _InstanceA, "owner-a", 0, 0, true), ct);
            NfsStateLockResult after = await nodes.B.Nfs.TryAcquireLockAsync(Lock(file, cb, _InstanceB, "owner-b", 50, 50, true), NfsStateConflictScope.AllInstances, now, ct);
            Check.True(after.Granted, "after A unlocks, B's lock is granted");
        }

        private static async Task NfsLockRaceOneWinnerAsync(FsStateNodes nodes, CancellationToken ct)
        {
            await RegisterNfsAsync(nodes, ct);
            string file = NewFile();
            const int contenders = 16;
            List<Task<NfsStateLockResult>> attempts = new List<Task<NfsStateLockResult>>();
            List<string> clients = new List<string>();
            for (int i = 0; i < contenders; i++)
            {
                bool onA = i % 2 == 0;
                IClusterNfsStateStore store = onA ? nodes.A.Nfs : nodes.B.Nfs;
                clients.Add(await ClientAsync(store, "racer-" + i, onA ? _InstanceA : _InstanceB, In(nodes, 300), ct));
            }

            DateTimeOffset now = nodes.Clock.GetUtcNow();
            for (int i = 0; i < contenders; i++)
            {
                bool onA = i % 2 == 0;
                IClusterNfsStateStore store = onA ? nodes.A.Nfs : nodes.B.Nfs;
                NfsStateLock request = Lock(file, clients[i], onA ? _InstanceA : _InstanceB, "racer-" + i, (ulong)i, 64, true);
                attempts.Add(Task.Run(() => store.TryAcquireLockAsync(request, NfsStateConflictScope.AllInstances, now, ct)));
            }

            NfsStateLockResult[] results = await Task.WhenAll(attempts);
            int granted = 0;
            foreach (NfsStateLockResult r in results)
            {
                if (r.Granted) granted++;
            }
            Check.Equal(1, granted, "exactly one of " + contenders + " overlapping exclusive locks is granted");
            FileStateStatistics stats = await nodes.B.Nfs.ReadStatisticsAsync(now, ct);
            Check.Equal(1L, stats.Locks, "one lock range is held");
        }

        private static async Task NfsPosixRangesAsync(FsStateNodes nodes, CancellationToken ct)
        {
            await RegisterNfsAsync(nodes, ct);
            string file = NewFile();
            string ca = await ClientAsync(nodes.A.Nfs, "posix-a", _InstanceA, In(nodes, 300), ct);
            string cb = await ClientAsync(nodes.B.Nfs, "posix-b", _InstanceB, In(nodes, 300), ct);
            DateTimeOffset now = nodes.Clock.GetUtcNow();
            IClusterNfsStateStore a = nodes.A.Nfs;

            Check.True((await a.TryAcquireLockAsync(Lock(file, ca, _InstanceA, "o", 0, 10, true), NfsStateConflictScope.AllInstances, now, ct)).Granted, "lock 0 to 9");
            Check.True((await a.TryAcquireLockAsync(Lock(file, ca, _InstanceA, "o", 10, 10, true), NfsStateConflictScope.AllInstances, now, ct)).Granted, "lock 10 to 19");
            Check.Equal(1L, (await a.ReadStatisticsAsync(now, ct)).Locks, "adjacent ranges of one type merge into one");

            Check.True((await a.TryAcquireLockAsync(Lock(file, ca, _InstanceA, "o", 5, 5, false), NfsStateConflictScope.AllInstances, now, ct)).Granted, "downgrade 5 to 9 to shared");
            Check.Equal(3L, (await a.ReadStatisticsAsync(now, ct)).Locks, "the downgrade splits the range in three");

            Check.True((await nodes.B.Nfs.TestLockAsync(Lock(file, cb, _InstanceB, "p", 5, 5, false), NfsStateConflictScope.AllInstances, now, ct)).Granted, "B may share bytes 5 to 9");
            Check.False((await nodes.B.Nfs.TestLockAsync(Lock(file, cb, _InstanceB, "p", 4, 1, false), NfsStateConflictScope.AllInstances, now, ct)).Granted, "byte 4 is still exclusive");

            await a.ReleaseLockAsync(Lock(file, ca, _InstanceA, "o", 0, 5, true), ct);
            Check.Equal(2L, (await a.ReadStatisticsAsync(now, ct)).Locks, "unlocking 0 to 4 removes that range");
            Check.True((await nodes.B.Nfs.TestLockAsync(Lock(file, cb, _InstanceB, "p", 0, 5, true), NfsStateConflictScope.AllInstances, now, ct)).Granted, "bytes 0 to 4 are free");

            await a.ReleaseLockAsync(Lock(file, ca, _InstanceA, "o", 0, 0, true), ct);
            Check.Equal(0L, (await a.ReadStatisticsAsync(now, ct)).Locks, "unlocking the whole file removes every range");
        }

        private static async Task NfsShareReservationsAsync(FsStateNodes nodes, CancellationToken ct)
        {
            await RegisterNfsAsync(nodes, ct);
            string file = NewFile();
            string ca = await ClientAsync(nodes.A.Nfs, "share-a", _InstanceA, In(nodes, 300), ct);
            string cb = await ClientAsync(nodes.B.Nfs, "share-b", _InstanceB, In(nodes, 300), ct);
            DateTimeOffset now = nodes.Clock.GetUtcNow();

            NfsStateOpen openA = new NfsStateOpen("open-a-" + Guid.NewGuid().ToString("N"), file, ca, "oa", _InstanceA, _AccessRead, _DenyWrite);
            Check.True((await nodes.A.Nfs.TryAddOpenAsync(openA, NfsStateConflictScope.AllInstances, now, ct)).Succeeded, "A opens for read, denying write");

            NfsStateOpen writeB = new NfsStateOpen("open-b-" + Guid.NewGuid().ToString("N"), file, cb, "ob", _InstanceB, _AccessWrite, _DenyNone);
            NfsStateOpenResult denied = await nodes.B.Nfs.TryAddOpenAsync(writeB, NfsStateConflictScope.AllInstances, now, ct);
            Check.False(denied.Succeeded, "B's open for write is refused by A's deny-write");
            Check.Equal(NfsStateConflictKind.ShareReservation, denied.ConflictKind, "the refusal is a share conflict");
            Check.Equal(openA.OpenKey, denied.ConflictingOpen!.OpenKey, "the conflict names A's open");

            NfsStateOpen denyReadB = new NfsStateOpen("open-b-" + Guid.NewGuid().ToString("N"), file, cb, "ob", _InstanceB, _AccessRead, _DenyRead);
            Check.False((await nodes.B.Nfs.TryAddOpenAsync(denyReadB, NfsStateConflictScope.AllInstances, now, ct)).Succeeded, "B may not deny read while A reads");

            NfsStateOpen readB = new NfsStateOpen("open-b-" + Guid.NewGuid().ToString("N"), file, cb, "ob", _InstanceB, _AccessRead, _DenyNone);
            Check.True((await nodes.B.Nfs.TryAddOpenAsync(readB, NfsStateConflictScope.AllInstances, now, ct)).Succeeded, "B's read open with no deny is allowed");
            Check.Equal(2L, (await nodes.A.Nfs.ReadStatisticsAsync(now, ct)).Opens, "two opens are recorded");

            Check.True((await nodes.B.Nfs.CheckOpenAsync(writeB, NfsStateConflictScope.OtherInstances, now, ct)).ConflictKind == NfsStateConflictKind.ShareReservation, "the check without recording also refuses");

            await nodes.A.Nfs.UpdateOpenAsync(openA.OpenKey, _AccessBoth, _DenyNone, ct);
            Check.True((await nodes.B.Nfs.CheckOpenAsync(writeB, NfsStateConflictScope.AllInstances, now, ct)).Succeeded, "after A downgrades to deny none, B's write is allowed");

            await nodes.A.Nfs.UpdateOpenAsync(openA.OpenKey, _AccessRead, _DenyWrite, ct);
            await nodes.A.Nfs.RemoveOpenAsync(openA.OpenKey, ct);
            Check.True((await nodes.B.Nfs.TryAddOpenAsync(writeB, NfsStateConflictScope.AllInstances, now, ct)).Succeeded, "after A closes, B's write open is allowed");
        }

        private static async Task NfsDelegationRecallAsync(FsStateNodes nodes, CancellationToken ct)
        {
            await RegisterNfsAsync(nodes, ct);
            string file = NewFile();
            string ca = await ClientAsync(nodes.A.Nfs, "deleg-a", _InstanceA, In(nodes, 300), ct);
            string cb = await ClientAsync(nodes.B.Nfs, "deleg-b", _InstanceB, In(nodes, 300), ct);
            DateTimeOffset now = nodes.Clock.GetUtcNow();

            NfsStateDelegation read = new NfsStateDelegation("deleg-" + Guid.NewGuid().ToString("N"), file, ca, _InstanceA, NfsDelegationKind.Read);
            Check.True(await nodes.A.Nfs.TryAddDelegationAsync(read, now, ct), "A grants a read delegation");
            Check.Equal(0, (await nodes.A.Nfs.GetRecallRequestsAsync(_InstanceA, ct)).Count, "no recall yet");

            NfsStateDelegation write = new NfsStateDelegation("deleg-" + Guid.NewGuid().ToString("N"), file, cb, _InstanceB, NfsDelegationKind.Write);
            Check.False(await nodes.B.Nfs.TryAddDelegationAsync(write, now, ct), "B may not grant a write delegation over A's read delegation");

            NfsStateOpen readB = new NfsStateOpen("open-b-" + Guid.NewGuid().ToString("N"), file, cb, "ob", _InstanceB, _AccessRead, _DenyNone);
            Check.True((await nodes.B.Nfs.TryAddOpenAsync(readB, NfsStateConflictScope.AllInstances, now, ct)).Succeeded, "a read open on B does not conflict with a read delegation");

            IReadOnlyList<NfsStateDelegation> readIo = await nodes.B.Nfs.RequestDelegationRecallAsync(file, _InstanceB, NfsStateIoKind.Read, now, ct);
            Check.Equal(0, readIo.Count, "a read on B does not recall a read delegation");

            NfsStateOpen writeB = new NfsStateOpen("open-b-" + Guid.NewGuid().ToString("N"), file, cb, "ob2", _InstanceB, _AccessWrite, _DenyNone);
            NfsStateOpenResult conflict = await nodes.B.Nfs.TryAddOpenAsync(writeB, NfsStateConflictScope.AllInstances, now, ct);
            Check.Equal(NfsStateConflictKind.Delegation, conflict.ConflictKind, "a write open on B conflicts with A's delegation");
            IReadOnlyList<NfsStateDelegation> recalls = await nodes.A.Nfs.GetRecallRequestsAsync(_InstanceA, ct);
            Check.Equal(1, recalls.Count, "A sees the recall request");
            Check.Equal(read.DelegationKey, recalls[0].DelegationKey, "for its delegation");

            IReadOnlyList<NfsStateDelegation> writeIo = await nodes.B.Nfs.RequestDelegationRecallAsync(file, _InstanceB, NfsStateIoKind.Write, now, ct);
            Check.Equal(1, writeIo.Count, "a write on B names the delegation to recall");

            await nodes.A.Nfs.RemoveDelegationAsync(read.DelegationKey, ct);
            Check.Equal(0, (await nodes.A.Nfs.GetRecallRequestsAsync(_InstanceA, ct)).Count, "returning the delegation clears the recall");
            Check.True((await nodes.B.Nfs.TryAddOpenAsync(writeB, NfsStateConflictScope.AllInstances, now, ct)).Succeeded, "B's write open is then allowed");
        }

        private static async Task NfsClientLeaseExpiryAsync(FsStateNodes nodes, CancellationToken ct)
        {
            await RegisterNfsAsync(nodes, ct);
            string file = NewFile();
            string ca = await ClientAsync(nodes.A.Nfs, "expiring-a", _InstanceA, In(nodes, 10), ct);
            string cb = await ClientAsync(nodes.B.Nfs, "steady-b", _InstanceB, In(nodes, 300), ct);
            Check.True((await nodes.A.Nfs.TryAcquireLockAsync(Lock(file, ca, _InstanceA, "o", 0, 0, true), NfsStateConflictScope.AllInstances, nodes.Clock.GetUtcNow(), ct)).Granted, "A's client locks the file");
            NfsStateOpen openA = new NfsStateOpen("open-a-" + Guid.NewGuid().ToString("N"), file, ca, "oa", _InstanceA, _AccessRead, _DenyWrite);
            Check.True((await nodes.A.Nfs.TryAddOpenAsync(openA, NfsStateConflictScope.AllInstances, nodes.Clock.GetUtcNow(), ct)).Succeeded, "and opens it denying write");

            Check.False((await nodes.B.Nfs.TestLockAsync(Lock(file, cb, _InstanceB, "p", 0, 1, true), NfsStateConflictScope.AllInstances, nodes.Clock.GetUtcNow(), ct)).Granted, "while A's client is live, B conflicts");

            await nodes.AdvanceAsync(TimeSpan.FromSeconds(15), _Both, _None, ct);
            DateTimeOffset now = nodes.Clock.GetUtcNow();
            Check.True((await nodes.B.Nfs.TestLockAsync(Lock(file, cb, _InstanceB, "p", 0, 1, true), NfsStateConflictScope.AllInstances, now, ct)).Granted, "once A's client lease ends, its lock no longer conflicts");
            NfsStateOpen writeB = new NfsStateOpen("open-b-" + Guid.NewGuid().ToString("N"), file, cb, "ob", _InstanceB, _AccessWrite, _DenyNone);
            Check.True((await nodes.B.Nfs.CheckOpenAsync(writeB, NfsStateConflictScope.AllInstances, now, ct)).Succeeded, "nor does its open");

            FileStateMaintenanceResult pass = await nodes.B.RunMaintenanceAsync(ct);
            Check.Equal(1, pass.NfsClientsExpired, "the janitor removes the expired client");
            Check.Equal(0, pass.NfsInstancesFailed, "no instance failed");
            FileStateStatistics stats = await nodes.B.Nfs.ReadStatisticsAsync(now, ct);
            Check.Equal(1L, stats.Clients, "only B's client remains");
            Check.Equal(0L, stats.Locks, "A's client's lock is gone");
            Check.Equal(0L, stats.Opens, "A's client's open is gone");
        }

        private static async Task NfsInstanceLeaseAsync(FsStateNodes nodes, CancellationToken ct)
        {
            await RegisterNfsAsync(nodes, ct);
            Check.Equal(0, (await nodes.A.Nfs.ListLapsedInstancesAsync(nodes.Clock.GetUtcNow(), ct)).Count, "no instance has lapsed");
            await nodes.AdvanceAsync(TimeSpan.FromSeconds(FsStateNodes.LeaseSeconds * 3), _Both, _None, ct);
            Check.Equal(0, (await nodes.A.Nfs.ListLapsedInstancesAsync(nodes.Clock.GetUtcNow(), ct)).Count, "renewed instances outlive several lease lengths");

            await nodes.AdvanceAsync(TimeSpan.FromSeconds(FsStateNodes.LeaseSeconds - 5), _OnlyB, _None, ct);
            Check.Equal(0, (await nodes.A.Nfs.ListLapsedInstancesAsync(nodes.Clock.GetUtcNow(), ct)).Count, "A has not lapsed before its lease ends");
            await nodes.AdvanceAsync(TimeSpan.FromSeconds(10), _OnlyB, _None, ct);
            IReadOnlyList<string> lapsed = await nodes.B.Nfs.ListLapsedInstancesAsync(nodes.Clock.GetUtcNow(), ct);
            Check.Equal(1, lapsed.Count, "one instance lapsed");
            Check.Equal(_InstanceA, lapsed[0], "and it is A");
            Check.False(await nodes.A.Nfs.RenewInstanceAsync(_InstanceA, ct), "a lapsed instance cannot renew; it must register again");
            Check.True(await nodes.B.Nfs.RenewInstanceAsync(_InstanceB, ct), "a live instance renews");

            FileStateStatistics stats = await nodes.B.Nfs.ReadStatisticsAsync(nodes.Clock.GetUtcNow(), ct);
            Check.Equal(2L, stats.Instances, "both instances are recorded");
            Check.Equal(1L, stats.LapsedInstances, "one of them lapsed");

            await nodes.A.Nfs.UnregisterInstanceAsync(_InstanceA, ct);
            Check.Equal(0, (await nodes.B.Nfs.ListLapsedInstancesAsync(nodes.Clock.GetUtcNow(), ct)).Count, "an unregistered instance is gone");
        }

        private static async Task NfsGraceReclaimAsync(FsStateNodes nodes, CancellationToken ct)
        {
            await RegisterNfsAsync(nodes, ct);
            string file = NewFile();
            const string identity = "reclaimer";
            string ca = await ClientAsync(nodes.A.Nfs, identity, _InstanceA, In(nodes, 600), ct);
            string cb = await ClientAsync(nodes.B.Nfs, "bystander", _InstanceB, In(nodes, 600), ct);
            DateTimeOffset t0 = nodes.Clock.GetUtcNow();
            NfsStateOpen openA = new NfsStateOpen("open-a-" + Guid.NewGuid().ToString("N"), file, ca, "oa", _InstanceA, _AccessBoth, _DenyWrite);
            Check.True((await nodes.A.Nfs.TryAddOpenAsync(openA, NfsStateConflictScope.AllInstances, t0, ct)).Succeeded, "A's client opens the file");
            await nodes.A.Nfs.UpsertLockOwnerAsync(new NfsStateLockOwner(ca, "lo", file, _InstanceA), ct);
            Check.True((await nodes.A.Nfs.TryAcquireLockAsync(Lock(file, ca, _InstanceA, "lo", 0, 100, true), NfsStateConflictScope.AllInstances, t0, ct)).Granted, "and locks bytes 0 to 99");

            // Controller A dies: it stops renewing. B keeps renewing.
            await nodes.AdvanceAsync(TimeSpan.FromSeconds(FsStateNodes.LeaseSeconds + 5), _OnlyB, _None, ct);
            DateTimeOffset dead = nodes.Clock.GetUtcNow();
            Check.False((await nodes.B.Nfs.TestLockAsync(Lock(file, cb, _InstanceB, "p", 0, 1, true), NfsStateConflictScope.AllInstances, dead, ct)).Granted, "before the janitor runs, the dead controller's lock still conflicts");

            FileStateMaintenanceResult pass = await nodes.B.RunMaintenanceAsync(ct);
            Check.Equal(1, pass.NfsInstancesFailed, "the janitor reports A failed");
            NfsGracePeriod? grace = await nodes.B.Nfs.GetGracePeriodAsync(ct);
            Check.NotNull(grace, "a grace period started");
            Check.True(grace!.IsActive(dead), "and it is active");
            Check.Equal(NfsGraceReason.InstanceFailed, grace.Reason, "because an instance failed");
            Check.True(new List<string>(grace.InstanceIds).Contains(_InstanceA), "naming A");
            Check.Equal(dead.AddSeconds(FsStateNodes.GraceSeconds), grace.EndsUtc, "lasting Nfs.GracePeriodSeconds");

            Check.True(await nodes.B.Nfs.HasReclaimableOpenAsync(identity, "oa", file, _AccessBoth, _DenyWrite, ct), "the open may be reclaimed");
            Check.True(await nodes.B.Nfs.HasReclaimableLockAsync(identity, "lo", file, ct), "the lock owner may be reclaimed");
            Check.False(await nodes.B.Nfs.HasReclaimableOpenAsync("someone-else", "oa", file, _AccessBoth, _DenyWrite, ct), "nobody else may reclaim the open");
            Check.True(await nodes.B.Nfs.HasReclaimableConflictAsync(file, "bystander", NfsStateIoKind.Write, 10, 10, dead, ct), "another client's write to the locked bytes is refused in grace");
            Check.True(await nodes.B.Nfs.HasReclaimableConflictAsync(file, "bystander", NfsStateIoKind.Write, 500, 10, dead, ct), "another client's write anywhere is refused by the reclaimable deny-write");
            Check.False(await nodes.B.Nfs.HasReclaimableConflictAsync(file, identity, NfsStateIoKind.Write, 10, 10, dead, ct), "the reclaiming client's own I/O is not refused");
            Check.False(await nodes.B.Nfs.HasReclaimableConflictAsync(file, "bystander", NfsStateIoKind.Read, 500, 10, dead, ct), "another client's read outside the lock is not refused");

            FileStateStatistics during = await nodes.B.Nfs.ReadStatisticsAsync(dead, ct);
            Check.Equal(0L, during.Opens, "the dead controller's open became a reclaim record");
            // The library's Memory store does not expose a reclaim count.
            if (nodes.Durable) Check.True(during.Reclaims >= 3L, "reclaim records hold the open, the lock owner, and the lock range");
            Check.True(during.GraceActive, "statistics report the grace period");

            // The client reconnects through B and reclaims.
            string reclaimed = await ClientAsync(nodes.B.Nfs, identity, _InstanceB, In(nodes, 600), ct);
            NfsStateOpen reopen = new NfsStateOpen("open-r-" + Guid.NewGuid().ToString("N"), file, reclaimed, "oa", _InstanceB, _AccessBoth, _DenyWrite);
            Check.True((await nodes.B.Nfs.TryAddOpenAsync(reopen, NfsStateConflictScope.AllInstances, dead, ct)).Succeeded, "the reclaimed open is recorded on B");
            Check.True((await nodes.B.Nfs.TryAcquireLockAsync(Lock(file, reclaimed, _InstanceB, "lo", 0, 100, true), NfsStateConflictScope.AllInstances, dead, ct)).Granted, "the reclaimed lock is recorded on B");
            Check.Equal(0, await nodes.B.Nfs.CompleteReclaimAsync(identity, ct), "no other client has records left to reclaim");
            Check.False(await nodes.B.Nfs.HasReclaimableConflictAsync(file, "bystander", NfsStateIoKind.Write, 500, 10, dead, ct), "after RECLAIM_COMPLETE the records no longer refuse I/O");
            Check.False((await nodes.A.Nfs.TestLockAsync(Lock(file, cb, _InstanceB, "p", 0, 1, true), NfsStateConflictScope.AllInstances, dead, ct)).Granted, "the reclaimed lock conflicts as before, seen from any controller");

            await nodes.AdvanceAsync(TimeSpan.FromSeconds(FsStateNodes.GraceSeconds + 5), _OnlyB, _None, ct);
            FileStateMaintenanceResult end = await nodes.B.RunMaintenanceAsync(ct);
            Check.True(end.GraceEnded, "the janitor ends the grace period once it is over");
            Check.True(await nodes.B.Nfs.GetGracePeriodAsync(ct) == null, "no grace period remains");
        }

        private static async Task NfsNodeDeathReleasesAsync(FsStateNodes nodes, CancellationToken ct)
        {
            await RegisterNfsAsync(nodes, ct);
            string file = NewFile();
            string ca = await ClientAsync(nodes.A.Nfs, "vanishing", _InstanceA, In(nodes, 600), ct);
            string cb = await ClientAsync(nodes.B.Nfs, "waiting", _InstanceB, In(nodes, 3600), ct);
            Check.True((await nodes.A.Nfs.TryAcquireLockAsync(Lock(file, ca, _InstanceA, "o", 0, 0, true), NfsStateConflictScope.AllInstances, nodes.Clock.GetUtcNow(), ct)).Granted, "A's client locks the whole file");
            NfsStateDelegation deleg = new NfsStateDelegation("deleg-" + Guid.NewGuid().ToString("N"), NewFile(), ca, _InstanceA, NfsDelegationKind.Write);
            Check.True(await nodes.A.Nfs.TryAddDelegationAsync(deleg, nodes.Clock.GetUtcNow(), ct), "and holds a write delegation elsewhere");

            await nodes.AdvanceAsync(TimeSpan.FromSeconds(FsStateNodes.LeaseSeconds - 5), _OnlyB, _None, ct);
            Check.Equal(0, (await nodes.B.RunMaintenanceAsync(ct)).NfsInstancesFailed, "within the lease, nothing failed");
            Check.False((await nodes.B.Nfs.TestLockAsync(Lock(file, cb, _InstanceB, "p", 0, 1, true), NfsStateConflictScope.AllInstances, nodes.Clock.GetUtcNow(), ct)).Granted, "within the lease, A's lock conflicts");

            await nodes.AdvanceAsync(TimeSpan.FromSeconds(10), _OnlyB, _None, ct);
            Check.False((await nodes.B.Nfs.TestLockAsync(Lock(file, cb, _InstanceB, "p", 0, 1, true), NfsStateConflictScope.AllInstances, nodes.Clock.GetUtcNow(), ct)).Granted, "after the lease, before the janitor, A's lock is held");
            if (nodes.Durable) Check.Equal(0, (await nodes.B.Nfs.RemoveExpiredClientsAsync(nodes.Clock.GetUtcNow().AddSeconds(900), ct)).Count, "a dead controller's clients are held for the grace capture, not expired");
            Check.Equal(1, (await nodes.B.RunMaintenanceAsync(ct)).NfsInstancesFailed, "the janitor hands A's state to a grace period");
            DateTimeOffset inGrace = nodes.Clock.GetUtcNow();
            Check.True(await nodes.B.Nfs.HasReclaimableConflictAsync(file, "waiting", NfsStateIoKind.Write, 0, 1, inGrace, ct), "during the grace period the lock is still protected for reclaim");

            await nodes.AdvanceAsync(TimeSpan.FromSeconds(FsStateNodes.GraceSeconds - 5), _OnlyB, _None, ct);
            Check.False((await nodes.B.RunMaintenanceAsync(ct)).GraceEnded, "the grace period is not over yet");
            Check.True(await nodes.B.Nfs.HasReclaimableConflictAsync(file, "waiting", NfsStateIoKind.Write, 0, 1, nodes.Clock.GetUtcNow(), ct), "still protected");

            await nodes.AdvanceAsync(TimeSpan.FromSeconds(10), _OnlyB, _None, ct);
            DateTimeOffset after = nodes.Clock.GetUtcNow();
            Check.True((await nodes.B.RunMaintenanceAsync(ct)).GraceEnded, "after the lease plus the grace period, the janitor ends it");
            Check.False(await nodes.B.Nfs.HasReclaimableConflictAsync(file, "waiting", NfsStateIoKind.Write, 0, 1, after, ct), "nothing protects the lock any more");
            Check.True((await nodes.B.Nfs.TryAcquireLockAsync(Lock(file, cb, _InstanceB, "p", 0, 0, true), NfsStateConflictScope.AllInstances, after, ct)).Granted, "B's client takes the lock");
            NfsStateDelegation mine = new NfsStateDelegation("deleg-" + Guid.NewGuid().ToString("N"), deleg.FileKey, cb, _InstanceB, NfsDelegationKind.Write);
            Check.True(await nodes.B.Nfs.TryAddDelegationAsync(mine, after, ct), "and the delegation A held is free");

            FileStateStatistics stats = await nodes.B.Nfs.ReadStatisticsAsync(after, ct);
            Check.Equal(1L, stats.Instances, "A's instance record is gone");
            Check.Equal(1L, stats.Clients, "A's client is gone");
            Check.Equal(0L, stats.Reclaims, "no reclaim records remain");
        }

        private static async Task NfsGraceCountsNlmAsync(FsStateNodes nodes, CancellationToken ct)
        {
            await RegisterNfsAsync(nodes, ct);
            string file = NewFile();
            const string identity = "v41";
            string ca = await ClientAsync(nodes.A.Nfs, identity, _InstanceA, In(nodes, 600), ct);
            NfsStateOpen open = new NfsStateOpen("open-a-" + Guid.NewGuid().ToString("N"), NewFile(), ca, "oa", _InstanceA, _AccessBoth, _DenyNone);
            Check.True((await nodes.A.Nfs.TryAddOpenAsync(open, NfsStateConflictScope.AllInstances, nodes.Clock.GetUtcNow(), ct)).Succeeded, "an NFSv4.1 client opens a file on A");
            Check.True((await nodes.A.Nfs.TryAcquireLockAsync(Lock(file, "nlm-client", _InstanceA, "nlm", 0, 0, true), NfsStateConflictScope.AllInstances, nodes.Clock.GetUtcNow(), ct)).Granted, "an NLM client, which has no client record, locks another");

            Check.Equal(0, await nodes.B.FailLapsedNfsInstancesAsync(ct), "within the lease nothing lapsed");
            await nodes.AdvanceAsync(TimeSpan.FromSeconds(FsStateNodes.LeaseSeconds + 5), _OnlyB, _None, ct);
            Check.Equal(1, await nodes.B.FailLapsedNfsInstancesAsync(ct), "B notices A's lapse at its own lease renewal");
            Check.NotNull(await nodes.B.Nfs.GetGracePeriodAsync(ct), "and the grace period begins");
            Check.Equal(0, await nodes.B.FailLapsedNfsInstancesAsync(ct), "once");

            // OpenNFS ends the grace period when RECLAIM_COMPLETE leaves nobody with anything to reclaim.
            Check.Equal(1, await nodes.B.Nfs.CompleteReclaimAsync(identity, ct), "the NLM client is still to reclaim after the NFSv4.1 client has finished");
            Check.True(await nodes.B.Nfs.HasReclaimableConflictAsync(file, "bystander", NfsStateIoKind.Write, 0, 1, nodes.Clock.GetUtcNow(), ct), "and its lock is protected");
        }

        private static async Task NfsClientLapsesBeforeNodeAsync(FsStateNodes nodes, CancellationToken ct)
        {
            // The client renewed last a little before the controller did, and the controller died: both leases end, the client's first.
            await RegisterNfsAsync(nodes, ct);
            string file = NewFile();
            string ca = await ClientAsync(nodes.A.Nfs, "early", _InstanceA, In(nodes, FsStateNodes.LeaseSeconds - 10), ct);
            string cb = await ClientAsync(nodes.B.Nfs, "other", _InstanceB, In(nodes, 6000), ct);
            Check.True((await nodes.A.Nfs.TryAcquireLockAsync(Lock(file, ca, _InstanceA, "p", 0, 0, true), NfsStateConflictScope.AllInstances, nodes.Clock.GetUtcNow(), ct)).Granted, "A's client locks the file");

            await nodes.AdvanceAsync(TimeSpan.FromSeconds(FsStateNodes.LeaseSeconds - 5), _OnlyB, _None, ct);
            DateTimeOffset between = nodes.Clock.GetUtcNow();
            Check.False((await nodes.B.Nfs.TryAcquireLockAsync(Lock(file, cb, _InstanceB, "p", 0, 0, true), NfsStateConflictScope.AllInstances, between, ct)).Granted, "between the client's lapse and the controller's, the lock is not given away");
            Check.Equal(0, (await nodes.B.Nfs.RemoveExpiredClientsAsync(between, ct)).Count, "and the client is not removed");

            await nodes.AdvanceAsync(TimeSpan.FromSeconds(10), _OnlyB, _None, ct);
            Check.False((await nodes.B.Nfs.TryAcquireLockAsync(Lock(file, cb, _InstanceB, "p", 0, 0, true), NfsStateConflictScope.AllInstances, nodes.Clock.GetUtcNow(), ct)).Granted, "nor after the controller's lapse, before the grace period");
            Check.Equal(1, await nodes.B.FailLapsedNfsInstancesAsync(ct), "the grace period begins");
            Check.True(await nodes.B.Nfs.HasReclaimableConflictAsync(file, "bystander", NfsStateIoKind.Write, 0, 1, nodes.Clock.GetUtcNow(), ct), "and protects the lock");
        }

        private static OpenCifsSharedOpen SmbOpen(string instanceId, uint access, uint share)
        {
            return new OpenCifsSharedOpen("smb-" + Guid.NewGuid().ToString("N"), instanceId, access, share, false, Smb2OplockLevel.None, Guid.NewGuid(), null, Smb2LeaseState.None, false, false);
        }

        private static async Task RegisterSmbAsync(FsStateNodes nodes, IOpenCifsSharedStateBreakHandler handlerA, IOpenCifsSharedStateBreakHandler handlerB, CancellationToken ct)
        {
            TimeSpan lease = TimeSpan.FromSeconds(FsStateNodes.LeaseSeconds);
            await nodes.A.Smb.RegisterInstanceAsync(_InstanceA, lease, handlerA, ct);
            await nodes.B.Smb.RegisterInstanceAsync(_InstanceB, lease, handlerB, ct);
        }

        private static async Task SmbCompareAndSwapAsync(FsStateNodes nodes, CancellationToken ct)
        {
            await RegisterSmbAsync(nodes, new FsTestBreakHandler(_InstanceA), new FsTestBreakHandler(_InstanceB), ct);
            OpenCifsSharedFileKey key = NewSmbFile();
            OpenCifsSharedFileState empty = await nodes.B.Smb.GetFileStateAsync(key, ct);
            Check.Equal(0L, empty.Version, "an untouched file has version 0");
            Check.True(empty.IsEmpty, "and no state");

            OpenCifsSharedOpen openA = SmbOpen(_InstanceA, _SmbReadData, _SmbShareRead);
            OpenCifsSharedFileState withA = empty.WithOpen(openA).WithLocks(new List<OpenCifsSharedByteRangeLock> { new OpenCifsSharedByteRangeLock(openA.OpenId, 10, 20, true) });
            Check.True(await nodes.A.Smb.TryReplaceFileStateAsync(empty, withA, ct), "A records its open and lock");

            OpenCifsSharedFileState seen = await nodes.B.Smb.GetFileStateAsync(key, ct);
            Check.True(seen.Version > 0L, "the version advanced");
            Check.Equal(1, seen.Opens.Count, "B sees A's open");
            OpenCifsSharedOpen read = seen.Opens[0];
            Check.Equal(openA.OpenId, read.OpenId, "same open ID");
            Check.Equal(_InstanceA, read.InstanceId, "owned by A");
            Check.Equal(_SmbReadData, read.DesiredAccess, "same access");
            Check.Equal(_SmbShareRead, read.ShareAccess, "same share access");
            Check.Equal(openA.ClientGuid, read.ClientGuid, "same client GUID");
            Check.Equal(1, seen.Locks.Count, "B sees A's lock");
            Check.Equal(10UL, seen.Locks[0].Offset, "lock offset");
            Check.Equal(20UL, seen.Locks[0].Length, "lock length");
            Check.True(seen.Locks[0].IsExclusive, "lock is exclusive");

            Check.False(await nodes.B.Smb.TryReplaceFileStateAsync(empty, empty.WithOpen(SmbOpen(_InstanceB, _SmbReadData, _SmbShareRead)), ct), "a replace against a stale version fails");

            OpenCifsSharedFileState both = seen.WithOpen(SmbOpen(_InstanceB, _SmbReadData, _SmbShareRead)).WithDeletePending(true);
            Check.True(await nodes.B.Smb.TryReplaceFileStateAsync(seen, both, ct), "B adds its open against the current version");
            OpenCifsSharedFileState now = await nodes.A.Smb.GetFileStateAsync(key, ct);
            Check.True(now.Version > seen.Version, "each replace gives a greater version");
            Check.Equal(2, now.Opens.Count, "two opens");
            Check.True(now.IsDeletePending, "delete-pending round-trips");
            Check.Equal(openA.OpenId, now.Opens[0].OpenId, "opens keep their order");

            OpenCifsSharedFileState cleared = OpenCifsSharedFileState.CreateEmpty(key, now.Version);
            Check.True(await nodes.A.Smb.TryReplaceFileStateAsync(now, cleared, ct), "removing everything succeeds");
            Check.Equal(0L, (await nodes.B.Smb.GetFileStateAsync(key, ct)).Version, "an emptied file is back to version 0");

            OpenCifsSharedFileState fresh = await nodes.A.Smb.GetFileStateAsync(key, ct);
            await Check.ThrowsAsync<InvalidOperationException>(() => nodes.A.Smb.TryReplaceFileStateAsync(fresh, fresh.WithOpen(SmbOpen("never-registered", _SmbReadData, _SmbShareRead)), ct), "an open of an unregistered instance is refused");
        }

        private static async Task SmbLockIdentityAsync(FsStateNodes nodes, CancellationToken ct)
        {
            // The OpenCIFS server undoes a LOCK of several ranges by removing the objects it added from the state it reads
            // back, and the library's lock has no value equality.
            await RegisterSmbAsync(nodes, new FsTestBreakHandler(_InstanceA), new FsTestBreakHandler(_InstanceB), ct);
            OpenCifsSharedFileKey key = NewSmbFile();
            OpenCifsSharedOpen open = SmbOpen(_InstanceA, _SmbReadData, 7U);
            OpenCifsSharedFileState empty = await nodes.A.Smb.GetFileStateAsync(key, ct);
            Check.True(await nodes.A.Smb.TryReplaceFileStateAsync(empty, empty.WithOpen(open), ct), "A records its open");

            OpenCifsSharedByteRangeLock first = new OpenCifsSharedByteRangeLock(open.OpenId, 0, 10, true);
            OpenCifsSharedByteRangeLock second = new OpenCifsSharedByteRangeLock(open.OpenId, 10, 10, true);
            OpenCifsSharedFileState opened = await nodes.A.Smb.GetFileStateAsync(key, ct);
            Check.True(await nodes.A.Smb.TryReplaceFileStateAsync(opened, opened.WithLocks(new List<OpenCifsSharedByteRangeLock> { first, second }), ct), "A takes two ranges");
            OpenCifsSharedFileState locked = await nodes.A.Smb.GetFileStateAsync(key, ct);
            Check.True(ReferenceEquals(first, locked.Locks[0]) && ReferenceEquals(second, locked.Locks[1]), "A reads back the locks it added");

            OpenCifsSharedFileState atB = await nodes.B.Smb.GetFileStateAsync(key, ct);
            Check.Equal(2, atB.Locks.Count, "B sees both");
            Check.True(await nodes.B.Smb.TryReplaceFileStateAsync(atB, atB.WithOpen(SmbOpen(_InstanceB, _SmbReadData, 7U)), ct), "B opens the file");

            OpenCifsSharedFileState after = await nodes.A.Smb.GetFileStateAsync(key, ct);
            Check.Equal(2, after.Opens.Count, "A sees B's open");
            List<OpenCifsSharedByteRangeLock> left = new List<OpenCifsSharedByteRangeLock>(after.Locks);
            Check.True(left.Remove(first) && left.Remove(second), "A's locks are the same objects after B changed the file");
            Check.True(await nodes.A.Smb.TryReplaceFileStateAsync(after, after.WithLocks(left), ct), "A takes them back");
            Check.Equal(0, (await nodes.B.Smb.GetFileStateAsync(key, ct)).Locks.Count, "B sees no lock");
        }

        private static async Task SmbDetachMarkAsync(FsStateNodes nodes, CancellationToken ct)
        {
            await RegisterSmbAsync(nodes, new FsTestBreakHandler(_InstanceA), new FsTestBreakHandler(_InstanceB), ct);
            OpenCifsSharedFileKey key = NewSmbFile();
            OpenCifsSharedOpen open = SmbOpen(_InstanceA, _SmbReadData, 7U);
            OpenCifsSharedFileState empty = await nodes.A.Smb.GetFileStateAsync(key, ct);
            Check.True(await nodes.A.Smb.TryReplaceFileStateAsync(empty, empty.WithOpen(open), ct), "A records its open");

            OpenCifsSharedFileState opened = await nodes.A.Smb.GetFileStateAsync(key, ct);
            Check.True(await nodes.A.Smb.TryReplaceFileStateAsync(opened, opened.WithOpen(opened.Opens[0].WithDetached(true)), ct), "A detaches it");
            Check.True((await nodes.A.Smb.GetFileStateAsync(key, ct)).Opens[0].IsDetached, "A sees it detached at once");
            bool seen = await TestWait.UntilAsync(async () => (await nodes.B.Smb.GetFileStateAsync(key, ct)).Opens[0].IsDetached, ct, TimeSpan.FromSeconds(10));
            Check.True(seen, "B sees it detached soon after");

            OpenCifsSharedFileState detached = await nodes.A.Smb.GetFileStateAsync(key, ct);
            Check.True(await nodes.A.Smb.TryReplaceFileStateAsync(detached, detached.WithOpen(detached.Opens[0].WithDetached(false)), ct), "A attaches it again");
            seen = await TestWait.UntilAsync(async () => !(await nodes.B.Smb.GetFileStateAsync(key, ct)).Opens[0].IsDetached, ct, TimeSpan.FromSeconds(10));
            Check.True(seen, "B sees it attached soon after");

            // B releases the open; an attach from the state A knew must not bring it back.
            OpenCifsSharedFileState known = await nodes.A.Smb.GetFileStateAsync(key, ct);
            Check.True(await nodes.A.Smb.TryReplaceFileStateAsync(known, known.WithOpen(known.Opens[0].WithDetached(true)), ct), "A detaches it again");
            OpenCifsSharedFileState before = await nodes.A.Smb.GetFileStateAsync(key, ct);
            OpenCifsSharedFileState atB = await nodes.B.Smb.GetFileStateAsync(key, ct);
            Check.True(await nodes.B.Smb.TryReplaceFileStateAsync(atB, atB.WithoutOpen(open.OpenId), ct), "B releases it");
            Check.False(await nodes.A.Smb.TryReplaceFileStateAsync(before, before.WithOpen(before.Opens[0].WithDetached(false)), ct), "an attach against the old state fails");
            Check.True((await nodes.A.Smb.GetFileStateAsync(key, ct)).IsEmpty, "the file has no opens");
        }

        private static async Task SmbShareModeRaceAsync(FsStateNodes nodes, CancellationToken ct)
        {
            await RegisterSmbAsync(nodes, new FsTestBreakHandler(_InstanceA), new FsTestBreakHandler(_InstanceB), ct);
            OpenCifsSharedFileKey key = NewSmbFile();
            const int contenders = 12;
            List<Task<bool>> attempts = new List<Task<bool>>();
            for (int i = 0; i < contenders; i++)
            {
                bool onA = i % 2 == 0;
                IClusterCifsStateStore store = onA ? nodes.A.Smb : nodes.B.Smb;
                string instance = onA ? _InstanceA : _InstanceB;
                attempts.Add(Task.Run(() => OpenExclusiveAsync(store, key, instance, ct)));
            }

            bool[] results = await Task.WhenAll(attempts);
            int opened = 0;
            foreach (bool r in results)
            {
                if (r) opened++;
            }
            Check.Equal(1, opened, "exactly one of " + contenders + " deny-all opens succeeds; the rest see a sharing violation");
            Check.Equal(1, (await nodes.A.Smb.GetFileStateAsync(key, ct)).Opens.Count, "one open is recorded");
        }

        private static async Task<bool> OpenExclusiveAsync(IClusterCifsStateStore store, OpenCifsSharedFileKey key, string instanceId, CancellationToken ct)
        {
            // What the OpenCIFS server does for a create with share access none: read, check, compare-and-swap, retry.
            while (true)
            {
                OpenCifsSharedFileState current = await store.GetFileStateAsync(key, ct).ConfigureAwait(false);
                if (current.Opens.Count > 0) return false;
                if (await store.TryReplaceFileStateAsync(current, current.WithOpen(SmbOpen(instanceId, _SmbWriteData, _SmbShareNone)), ct).ConfigureAwait(false)) return true;
            }
        }

        private static async Task SmbLeaseRoundTripAsync(FsStateNodes nodes, CancellationToken ct)
        {
            await RegisterSmbAsync(nodes, new FsTestBreakHandler(_InstanceA), new FsTestBreakHandler(_InstanceB), ct);
            OpenCifsSharedFileKey file = NewSmbFile();
            OpenCifsSharedFileKey dir = NewSmbFile();
            Guid leaseKey = Guid.NewGuid();
            Smb2LeaseState rwh = Smb2LeaseState.ReadCaching | Smb2LeaseState.WriteCaching | Smb2LeaseState.HandleCaching;
            OpenCifsSharedOpen leased = new OpenCifsSharedOpen("smb-" + Guid.NewGuid().ToString("N"), _InstanceA, _SmbReadData | _SmbWriteData, 7U, false, Smb2OplockLevel.Lease, Guid.NewGuid(), leaseKey, rwh, false, false);
            OpenCifsSharedOpen oplock = new OpenCifsSharedOpen("smb-" + Guid.NewGuid().ToString("N"), _InstanceB, _SmbReadData, 7U, false, Smb2OplockLevel.LevelII, Guid.NewGuid(), null, Smb2LeaseState.None, true, true);
            OpenCifsSharedFileState empty = await nodes.A.Smb.GetFileStateAsync(file, ct);
            Check.True(await nodes.A.Smb.TryReplaceFileStateAsync(empty, empty.WithOpen(leased).WithOpen(oplock), ct), "a leased open and an oplocked open are recorded");

            OpenCifsSharedFileState seen = await nodes.B.Smb.GetFileStateAsync(file, ct);
            OpenCifsSharedOpen? l = seen.FindOpen(leased.OpenId);
            OpenCifsSharedOpen? o = seen.FindOpen(oplock.OpenId);
            Check.NotNull(l, "the leased open is read back");
            Check.NotNull(o, "the oplocked open is read back");
            Check.Equal(Smb2OplockLevel.Lease, l!.OplockLevel, "oplock level lease");
            Check.Equal(leaseKey, l.LeaseKey!.Value, "lease key");
            Check.Equal(rwh, l.LeaseState, "lease state RWH");
            Check.False(l.IsBreaking, "not breaking");
            Check.Equal(Smb2OplockLevel.LevelII, o!.OplockLevel, "oplock level II");
            Check.True(o.IsBreaking, "breaking flag");
            Check.True(o.IsDetached, "detached flag");
            Check.True(o.LeaseKey == null, "no lease key");

            Guid dirLease = Guid.NewGuid();
            OpenCifsSharedOpen dirOpen = new OpenCifsSharedOpen("smb-" + Guid.NewGuid().ToString("N"), _InstanceB, _SmbReadData, 7U, true, Smb2OplockLevel.Lease, Guid.NewGuid(), dirLease, Smb2LeaseState.ReadCaching | Smb2LeaseState.HandleCaching, false, false);
            OpenCifsSharedFileState dirEmpty = await nodes.B.Smb.GetFileStateAsync(dir, ct);
            Check.True(await nodes.B.Smb.TryReplaceFileStateAsync(dirEmpty, dirEmpty.WithOpen(dirOpen), ct), "a directory lease is recorded");
            OpenCifsSharedOpen? d = (await nodes.A.Smb.GetFileStateAsync(dir, ct)).FindOpen(dirOpen.OpenId);
            Check.NotNull(d, "the directory lease is read back");
            Check.True(d!.IsDirectory, "on a directory");
            Check.Equal(Smb2LeaseState.ReadCaching | Smb2LeaseState.HandleCaching, d.LeaseState, "with RH caching");

            if (nodes.Durable)
            {
                object? kind = await DurableTestHelper.ScalarAsync(nodes.DriverA!, "SELECT kind FROM fs_caching_grants WHERE protocol = 'Smb' AND grant_key = @p0;", ct, dirOpen.OpenId);
                Check.Equal("DirectoryLease", kind as string, "the directory lease is stored as a DirectoryLease caching grant");
                object? lk = await DurableTestHelper.ScalarAsync(nodes.DriverA!, "SELECT kind FROM fs_caching_grants WHERE protocol = 'Smb' AND grant_key = @p0;", ct, leased.OpenId);
                Check.Equal("Lease", lk as string, "the file lease is stored as a Lease caching grant");
                object? ok = await DurableTestHelper.ScalarAsync(nodes.DriverA!, "SELECT kind FROM fs_caching_grants WHERE protocol = 'Smb' AND grant_key = @p0;", ct, oplock.OpenId);
                Check.Equal("Oplock", ok as string, "the oplock is stored as an Oplock caching grant");
            }
        }

        private static async Task SmbNodeDeathReleasesAsync(FsStateNodes nodes, CancellationToken ct)
        {
            await RegisterSmbAsync(nodes, new FsTestBreakHandler(_InstanceA), new FsTestBreakHandler(_InstanceB), ct);
            OpenCifsSharedFileKey key = NewSmbFile();
            OpenCifsSharedOpen openA = SmbOpen(_InstanceA, _SmbWriteData, _SmbShareNone);
            OpenCifsSharedOpen openB = SmbOpen(_InstanceB, _SmbReadData, 7U);
            OpenCifsSharedFileState empty = await nodes.A.Smb.GetFileStateAsync(key, ct);
            OpenCifsSharedFileState held = empty.WithOpen(openA).WithOpen(openB).WithLocks(new List<OpenCifsSharedByteRangeLock>
            {
                new OpenCifsSharedByteRangeLock(openA.OpenId, 0, 100, true),
                new OpenCifsSharedByteRangeLock(openB.OpenId, 200, 10, false)
            }).WithDeletePending(true);
            Check.True(await nodes.A.Smb.TryReplaceFileStateAsync(empty, held, ct), "both controllers hold opens and locks");

            await nodes.AdvanceAsync(TimeSpan.FromSeconds(FsStateNodes.LeaseSeconds - 5), _None, _OnlyB, ct);
            Check.Equal(2, (await nodes.B.Smb.GetFileStateAsync(key, ct)).Opens.Count, "within A's lease its open is visible");

            await nodes.AdvanceAsync(TimeSpan.FromSeconds(10), _None, _OnlyB, ct);
            OpenCifsSharedFileState after = await nodes.B.Smb.GetFileStateAsync(key, ct);
            Check.Equal(1, after.Opens.Count, "once A's lease lapses, its open is no longer returned");
            Check.Equal(openB.OpenId, after.Opens[0].OpenId, "B's open remains");
            Check.Equal(1, after.Locks.Count, "A's lock went with its open");
            Check.Equal(openB.OpenId, after.Locks[0].OwnerOpenId, "B's lock remains");
            Check.True(after.IsDeletePending, "delete-pending stays while B's open remains");

            FileStateMaintenanceResult pass = await nodes.B.RunMaintenanceAsync(ct);
            // The library's Memory store expires lapsed instances on every read, so in Memory mode the read above already did.
            if (nodes.Durable) Check.Equal(1, pass.SmbInstancesExpired, "the janitor expires A's SMB instance");
            Check.False(await nodes.A.Smb.RenewInstanceAsync(_InstanceA, ct), "A is fenced: its renewal fails");
            OpenCifsSharedFileState purged = await nodes.B.Smb.GetFileStateAsync(key, ct);
            if (nodes.Durable) Check.True(purged.Version > after.Version, "the release wrote a new version, so waiters wake");
            Check.Equal(1, purged.Opens.Count, "the stored state no longer holds A's open");

            await Check.ThrowsAsync<InvalidOperationException>(() => nodes.A.Smb.TryReplaceFileStateAsync(purged, purged.WithOpen(SmbOpen(_InstanceA, _SmbReadData, 7U)), ct), "a fenced instance cannot add opens until it registers again");
            await nodes.A.Smb.RegisterInstanceAsync(_InstanceA, TimeSpan.FromSeconds(FsStateNodes.LeaseSeconds), new FsTestBreakHandler(_InstanceA), ct);
            Check.True(await nodes.A.Smb.TryReplaceFileStateAsync(purged, purged.WithOpen(SmbOpen(_InstanceA, _SmbReadData, 7U)), ct), "after registering again it can");

            OpenCifsSharedFileState lastOnly = await nodes.B.Smb.GetFileStateAsync(key, ct);
            await nodes.B.Smb.UnregisterInstanceAsync(_InstanceB, ct);
            OpenCifsSharedFileState noB = await nodes.A.Smb.GetFileStateAsync(key, ct);
            Check.Equal(1, noB.Opens.Count, "unregistering B releases B's open");
            Check.True(noB.Version > lastOnly.Version, "with a new version");

            // The last close leaves the mark for the deletion that follows it, and a server that died in between leaves it for ever.
            OpenCifsSharedFileKey left = NewSmbFile();
            OpenCifsSharedFileState none = await nodes.B.Smb.GetFileStateAsync(left, ct);
            Check.True(await nodes.B.Smb.TryReplaceFileStateAsync(none, none.WithDeletePending(true), ct), "marked, with no open");
            await nodes.B.RunMaintenanceAsync(ct);
            Check.True((await nodes.B.Smb.GetFileStateAsync(left, ct)).IsDeletePending, "the mark stays while the deletion may be on its way");
            await nodes.AdvanceAsync(TimeSpan.FromSeconds(61), _None, _OnlyB, ct);
            await nodes.B.RunMaintenanceAsync(ct);
            Check.False((await nodes.B.Smb.GetFileStateAsync(left, ct)).IsDeletePending, "an abandoned mark is removed");
        }

        private static async Task SmbStatisticsAsync(FsStateNodes nodes, CancellationToken ct)
        {
            await RegisterSmbAsync(nodes, new FsTestBreakHandler(_InstanceA), new FsTestBreakHandler(_InstanceB), ct);
            FileStateStatistics before = await nodes.A.Smb.ReadStatisticsAsync(ct);
            OpenCifsSharedFileKey key = NewSmbFile();
            OpenCifsSharedOpen cached = new OpenCifsSharedOpen("open-" + Guid.NewGuid().ToString("N"), _InstanceA, _SmbReadData, 7U, false, Smb2OplockLevel.LevelII, Guid.NewGuid(), null, Smb2LeaseState.ReadCaching, false, false);
            OpenCifsSharedOpen plain = SmbOpen(_InstanceB, _SmbReadData, 7U);
            OpenCifsSharedFileState empty = await nodes.A.Smb.GetFileStateAsync(key, ct);
            Check.True(await nodes.A.Smb.TryReplaceFileStateAsync(empty, empty.WithOpen(cached).WithOpen(plain).WithLocks(new List<OpenCifsSharedByteRangeLock>
            {
                new OpenCifsSharedByteRangeLock(cached.OpenId, 0, 10, true)
            }), ct), "two opens, one of them caching, and a lock");
            FileStateStatistics held = await nodes.A.Smb.ReadStatisticsAsync(ct);
            Check.Equal(2L, held.Opens - before.Opens, "both opens are counted");
            Check.Equal(1L, held.Locks - before.Locks, "the lock is counted");
            Check.Equal(1L, held.CachingGrants - before.CachingGrants, "the oplock is counted");

            OpenCifsSharedFileState current = await nodes.A.Smb.GetFileStateAsync(key, ct);
            Check.True(await nodes.A.Smb.TryReplaceFileStateAsync(current, current.WithoutOpen(cached.OpenId).WithoutOpen(plain.OpenId), ct), "both close");
            FileStateStatistics after = await nodes.A.Smb.ReadStatisticsAsync(ct);
            Check.Equal(before.Opens, after.Opens, "no open is left");
            Check.Equal(before.Locks, after.Locks, "no lock is left");
            Check.Equal(before.CachingGrants, after.CachingGrants, "no oplock is left");
        }

        private static async Task SmbBreakAcrossNodesAsync(FsStateNodes nodes, CancellationToken ct)
        {
            FsTestBreakHandler handlerA = new FsTestBreakHandler(_InstanceA);
            await RegisterSmbAsync(nodes, handlerA, new FsTestBreakHandler(_InstanceB), ct);
            OpenCifsSharedFileKey key = NewSmbFile();
            OpenCifsSharedBreakRequest request = new OpenCifsSharedBreakRequest(key, "open-on-a", _InstanceA, Smb2LeaseState.WriteCaching, _InstanceB);
            OpenCifsSharedBreakResult result = await nodes.B.Smb.SendBreakAsync(request, ct).WaitAsync(TimeSpan.FromSeconds(20), ct);
            Check.Equal(OpenCifsSharedBreakOutcome.Acknowledged, result.Outcome, "A's handler acknowledged the break");
            Check.Equal("open-on-a", result.TargetOpenId, "for the open named");
            Check.Equal(Smb2LeaseState.ReadCaching, result.RemainingCaching, "with the caching A kept");
            Check.Equal(1, handlerA.Received.Count, "A's handler ran once");
            Check.Equal(_InstanceB, handlerA.Received[0].RequesterInstanceId, "and saw who asked");
            Check.Equal(key, handlerA.Received[0].File, "and for which file");

            OpenCifsSharedBreakRequest toNobody = new OpenCifsSharedBreakRequest(key, "open-x", "no-such-instance", Smb2LeaseState.WriteCaching, _InstanceB);
            Check.Equal(OpenCifsSharedBreakOutcome.InstanceUnavailable, (await nodes.B.Smb.SendBreakAsync(toNobody, ct)).Outcome, "a break to an unknown instance reports it unavailable");

            await nodes.AdvanceAsync(TimeSpan.FromSeconds(FsStateNodes.LeaseSeconds + 5), _None, _OnlyB, ct);
            Check.Equal(OpenCifsSharedBreakOutcome.InstanceUnavailable, (await nodes.B.Smb.SendBreakAsync(request, ct)).Outcome, "a break to a lapsed instance reports it unavailable");
            Check.Equal(1, handlerA.Received.Count, "and does not reach it");
        }

        private static async Task SmbWaitForChangeAsync(FsStateNodes nodes, CancellationToken ct)
        {
            await RegisterSmbAsync(nodes, new FsTestBreakHandler(_InstanceA), new FsTestBreakHandler(_InstanceB), ct);
            OpenCifsSharedFileKey key = NewSmbFile();
            OpenCifsSharedFileState empty = await nodes.B.Smb.GetFileStateAsync(key, ct);
            TimeSpan maximum = TimeSpan.FromSeconds(20);

            DateTime started = DateTime.UtcNow;
            Task wait = nodes.B.Smb.WaitForFileStateChangeAsync(key, empty.Version, maximum, ct);
            await Task.Delay(200, ct);
            Check.False(wait.IsCompleted, "the waiter waits while nothing changes");
            Check.True(await nodes.A.Smb.TryReplaceFileStateAsync(empty, empty.WithOpen(SmbOpen(_InstanceA, _SmbReadData, 7U)), ct), "A changes the file");
            await wait.WaitAsync(maximum, ct);
            TimeSpan waited = DateTime.UtcNow - started;
            Check.True(waited < TimeSpan.FromSeconds(10), "the waiter on B woke on A's change, not at its maximum wait (" + (long)waited.TotalMilliseconds + " ms)");

            OpenCifsSharedFileState current = await nodes.B.Smb.GetFileStateAsync(key, ct);
            DateTime again = DateTime.UtcNow;
            await nodes.B.Smb.WaitForFileStateChangeAsync(key, empty.Version, maximum, ct);
            Check.True(DateTime.UtcNow - again < TimeSpan.FromSeconds(5), "a waiter with a stale version returns at once");
            DateTime timed = DateTime.UtcNow;
            await nodes.B.Smb.WaitForFileStateChangeAsync(key, current.Version, TimeSpan.FromMilliseconds(300), ct);
            Check.True(DateTime.UtcNow - timed >= TimeSpan.FromMilliseconds(250), "with no change the waiter returns at its maximum wait");
        }

        private static async Task ReservationColumnsAsync(FsStateNodes nodes, CancellationToken ct)
        {
            await RegisterNfsAsync(nodes, ct);
            await RegisterSmbAsync(nodes, new FsTestBreakHandler(_InstanceA), new FsTestBreakHandler(_InstanceB), ct);
            string file = NewFile();
            string ca = await ClientAsync(nodes.A.Nfs, "cols", _InstanceA, In(nodes, 300), ct);
            NfsStateOpen nfs = new NfsStateOpen("open-c-" + Guid.NewGuid().ToString("N"), file, ca, "oc", _InstanceA, _AccessRead, _DenyWrite);
            Check.True((await nodes.A.Nfs.TryAddOpenAsync(nfs, NfsStateConflictScope.AllInstances, nodes.Clock.GetUtcNow(), ct)).Succeeded, "an NFS open is recorded");
            object? nfsBits = await DurableTestHelper.ScalarAsync(nodes.DriverA!,
                "SELECT s.access_read::int || ',' || s.access_write::int || ',' || s.deny_read::int || ',' || s.deny_write::int || ',' || s.node_id FROM fs_share_reservations s JOIN fs_opens o ON o.id = s.open_id WHERE o.open_key = @p0;", ct, nfs.OpenKey);
            Check.Equal("1,0,0,1,node-a", nfsBits as string, "NFS read access deny write is stored as access read, deny write, owned by node A");

            OpenCifsSharedFileKey key = NewSmbFile();
            OpenCifsSharedOpen smb = SmbOpen(_InstanceB, _SmbWriteData, _SmbShareRead);
            OpenCifsSharedFileState empty = await nodes.B.Smb.GetFileStateAsync(key, ct);
            Check.True(await nodes.B.Smb.TryReplaceFileStateAsync(empty, empty.WithOpen(smb), ct), "an SMB open is recorded");
            object? smbBits = await DurableTestHelper.ScalarAsync(nodes.DriverA!,
                "SELECT s.access_read::int || ',' || s.access_write::int || ',' || s.deny_read::int || ',' || s.deny_write::int || ',' || s.deny_delete::int || ',' || s.node_id FROM fs_share_reservations s JOIN fs_opens o ON o.id = s.open_id WHERE o.open_key = @p0;", ct, smb.OpenId);
            Check.Equal("0,1,0,1,1,node-b", smbBits as string, "SMB write access sharing read is stored as access write, deny write and delete, owned by node B");

            object? objectId = await DurableTestHelper.ScalarAsync(nodes.DriverA!, "SELECT o.container_id || ':' || o.object_id FROM fs_opens o WHERE o.open_key = @p0;", ct, smb.OpenId);
            Check.Equal(key.VolumeId + ":" + (long)key.FileId, objectId as string, "SMB rows are keyed by container and object ID");
        }

        private static async Task ServerWiringAsync(FsStateNodes unused, CancellationToken ct)
        {
            await using (TwoNodeCluster cluster = await TwoNodeCluster.StartAsync(null, ct))
            {
                FileStateService? a = cluster.NodeA.FileState;
                FileStateService? b = cluster.NodeB.FileState;
                Check.NotNull(a, "node A has file protocol state");
                Check.NotNull(b, "node B has file protocol state");
                if (a == null || b == null) return;
                Check.True(a.IsClusterWide && b.IsClusterWide, "in Durable mode the state is cluster-wide");
                Check.Equal(cluster.SettingsA.Cluster.NodeId, a.NodeId, "node A's store writes for node A");

                await a.RegisterNfsInstanceAsync(a.NodeId, ct);
                await b.RegisterNfsInstanceAsync(b.NodeId, ct);
                string file = NewFile();
                DateTimeOffset now = DateTimeOffset.UtcNow;
                string ca = await ClientAsync(a.Nfs, "wired-a", a.NodeId, now.AddMinutes(5), ct);
                string cb = await ClientAsync(b.Nfs, "wired-b", b.NodeId, now.AddMinutes(5), ct);
                Check.True((await a.Nfs.TryAcquireLockAsync(Lock(file, ca, a.NodeId, "o", 0, 0, true), NfsStateConflictScope.AllInstances, now, ct)).Granted, "node A locks a file");
                Check.False((await b.Nfs.TestLockAsync(Lock(file, cb, b.NodeId, "p", 0, 1, true), NfsStateConflictScope.AllInstances, now, ct)).Granted, "node B sees the conflict");

                Check.True(await a.RenewAsync(ct) >= 1, "node A renews its instance lease");
                FileStateMaintenanceResult pass = await b.RunMaintenanceAsync(ct);
                Check.Equal(0, pass.NfsInstancesFailed, "with both nodes up, nobody failed");
                await b.Nfs.UnregisterInstanceAsync(b.NodeId, ct);
                await a.Nfs.UnregisterInstanceAsync(a.NodeId, ct);
            }
        }

        #endregion
    }
}
