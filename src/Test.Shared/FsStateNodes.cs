namespace Test.Shared
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.FileState;
    using PepperX.Core.Settings;

    /// <summary>
    /// Two controllers' file protocol state over one database, on a manual clock (FsLockSuite). In Durable mode each controller
    /// has its own metadata driver over the same fresh database, so the only thing the two share is PostgreSQL; in Memory mode
    /// both use the same process-memory stores.
    /// </summary>
    public sealed class FsStateNodes : IAsyncDisposable
    {
        #region Public-Members

        /// <summary>
        /// The clock both controllers read.
        /// </summary>
        public ManualTimeProvider Clock { get; }

        /// <summary>
        /// Settings both controllers read.
        /// </summary>
        public PepperXSettings Settings { get; }

        /// <summary>
        /// Controller A.
        /// </summary>
        public FileStateService A { get; }

        /// <summary>
        /// Controller B.
        /// </summary>
        public FileStateService B { get; }

        /// <summary>
        /// Controller A's metadata driver, or null in Memory mode.
        /// </summary>
        public IMetadataDatabaseDriver? DriverA { get; }

        /// <summary>
        /// True when the stores are in PostgreSQL.
        /// </summary>
        public bool Durable
        {
            get
            {
                return DriverA != null;
            }
        }

        /// <summary>
        /// Lock lease the harness configures, in seconds.
        /// </summary>
        public const int LeaseSeconds = 30;

        /// <summary>
        /// NFS grace period the harness configures, in seconds.
        /// </summary>
        public const int GraceSeconds = 60;

        #endregion

        #region Private-Members

        private readonly IMetadataDatabaseDriver? _DriverB;
        private readonly string? _DatabaseName;
        private static readonly TimeSpan _Step = TimeSpan.FromSeconds(5);

        #endregion

        #region Constructors-and-Factories

        private FsStateNodes(ManualTimeProvider clock, PepperXSettings settings, FileStateService a, FileStateService b, IMetadataDatabaseDriver? driverA, IMetadataDatabaseDriver? driverB, string? databaseName)
        {
            Clock = clock;
            Settings = settings;
            A = a;
            B = b;
            DriverA = driverA;
            _DriverB = driverB;
            _DatabaseName = databaseName;
        }

        /// <summary>
        /// Create two controllers for the current target.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Harness.</returns>
        public static async Task<FsStateNodes> CreateAsync(CancellationToken token)
        {
            ManualTimeProvider clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            PepperXSettings settings = new PepperXSettings();
            settings.Files.LockLeaseSeconds = LeaseSeconds;
            settings.Nfs.GracePeriodSeconds = GraceSeconds;

            if (TestTarget.Current == TestTargetEnum.Memory)
            {
                MemoryNfsStateStore nfs = new MemoryNfsStateStore("node-a", clock);
                MemoryCifsSharedStateStore smb = new MemoryCifsSharedStateStore("node-a", clock);
                MemoryFileStateOwnerStore owners = new MemoryFileStateOwnerStore(nfs, smb, clock);
                nfs.Join(smb, owners);
                smb.Join(nfs, owners);
                FileStateService memA = new FileStateService(nfs, smb, settings, false, clock, null, owners);
                FileStateService memB = new FileStateService(nfs, smb, settings, false, clock, null, owners);
                return new FsStateNodes(clock, settings, memA, memB, null, null, null);
            }

            string dbName = await PostgresTestFixture.CreateDatabaseAsync(token).ConfigureAwait(false);
            IMetadataDatabaseDriver driverA = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(dbName), null, token).ConfigureAwait(false);
            IMetadataDatabaseDriver driverB = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(dbName), null, token).ConfigureAwait(false);
            FileStateService a = FileStateService.Create(driverA, settings, "node-a", clock, null);
            FileStateService b = FileStateService.Create(driverB, settings, "node-b", clock, null);
            if (a.Smb is PostgresqlCifsSharedStateStore smbA) smbA.PollIntervalMs = 50;
            if (b.Smb is PostgresqlCifsSharedStateStore smbB) smbB.PollIntervalMs = 50;
            return new FsStateNodes(clock, settings, a, b, driverA, driverB, dbName);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Move the clock forward in steps shorter than a renewal interval, renewing the instances named on each step, as their
        /// controllers' renewal timers would. Instances not named stop renewing, as if their controller died.
        /// </summary>
        /// <param name="by">How far.</param>
        /// <param name="nfsLive">NFS instances that keep renewing.</param>
        /// <param name="smbLive">SMB instances that keep renewing.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task AdvanceAsync(TimeSpan by, string[] nfsLive, string[] smbLive, CancellationToken token)
        {
            TimeSpan left = by;
            while (left > TimeSpan.Zero)
            {
                TimeSpan step = left < _Step ? left : _Step;
                Clock.Advance(step);
                left -= step;
                foreach (string id in nfsLive) await A.Nfs.RenewInstanceAsync(id, token).ConfigureAwait(false);
                foreach (string id in smbLive) await A.Smb.RenewInstanceAsync(id, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            await A.DisposeAsync().ConfigureAwait(false);
            await B.DisposeAsync().ConfigureAwait(false);
            if (DriverA != null) await DriverA.DisposeAsync().ConfigureAwait(false);
            if (_DriverB != null) await _DriverB.DisposeAsync().ConfigureAwait(false);
            if (_DatabaseName != null) await PostgresTestFixture.DropDatabaseAsync(_DatabaseName, CancellationToken.None).ConfigureAwait(false);
        }

        #endregion
    }
}
