namespace PepperX.Core.Telemetry
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;
    using System.Threading;
    using PepperX.Core.Enums;
    using PepperX.Core.FileState;

    /// <summary>
    /// Instruments for the state of file clients: opens, locks, caching grants, and grace periods (archive/FILE_PROTOCOLS_PLAN.md FP14),
    /// on <see cref="PepperXTelemetry.Meter"/>. Each has <c>pepperx.protocol</c>. OpenCIFS decides SMB conflicts and breaks itself:
    /// those are <c>opencifs.server.command.duration</c> by <c>smb.status</c>, and <c>opencifs.server.shared_state.breaks</c>.
    /// <list type="bullet">
    /// <item><c>pepperx.files.conflicts</c> (counter; protocol nfs, or rest for the filesystem API; <c>pepperx.kind</c> lock, share,
    /// delegation): locks and opens refused because another client holds the file</item>
    /// <item><c>pepperx.files.recalls</c> (counter; <c>pepperx.kind</c> delegation, oplock, lease): NFS delegations recalled, and SMB oplocks and leases
    /// broken for a change over another protocol</item>
    /// <item><c>pepperx.files.grace_periods</c> (counter): NFS grace periods this controller began or extended</item>
    /// <item><c>pepperx.files.reclaims</c> (counter; <c>pepperx.status</c> ok, refused): opens and locks NFS 4 clients asked to take back in a grace period</item>
    /// <item><c>pepperx.files.opens</c>, <c>.locks</c>, <c>.caching_grants</c>, <c>.reclaims_pending</c> (gauges): rows of the state store</item>
    /// <item><c>pepperx.files.clients</c> (gauge): NFS 4 clients; like the next, only for nfs</item>
    /// <item><c>pepperx.files.grace_active</c> (gauge): 1 during an NFS grace period</item>
    /// </list>
    /// The gauges are read from the store in the background. In Durable mode the store is shared, so every controller reports the
    /// cluster's totals: take the maximum over controllers, not the sum. Safe from any thread.
    /// </summary>
    public static class FileStateTelemetry
    {
        #region Public-Members

        /// <summary>
        /// Kind label of a byte-range lock conflict.
        /// </summary>
        public const string KindLock = "lock";

        /// <summary>
        /// Kind label of a share-mode conflict.
        /// </summary>
        public const string KindShare = "share";

        /// <summary>
        /// Kind label of a delegation, for conflicts and recalls.
        /// </summary>
        public const string KindDelegation = "delegation";


        #endregion

        #region Private-Members

        private const string _TagProtocol = "pepperx.protocol";
        private const string _TagKind = "pepperx.kind";
        private const string _TagStatus = "pepperx.status";

        private static readonly Counter<long> _Conflicts = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.files.conflicts", null, "Locks and opens refused because another client holds the file.");
        private static readonly Counter<long> _Recalls = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.files.recalls", null, "NFS delegations, and SMB oplocks and leases, taken back for a change over another protocol.");
        private static readonly Counter<long> _GracePeriods = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.files.grace_periods", null, "NFS grace periods begun or extended.");
        private static readonly Counter<long> _Reclaims = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.files.reclaims", null, "Opens and locks NFS clients asked to take back in a grace period.");

        private static readonly Counter<long> _Releases = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.files.releases", null, "Opens and locks an administrator took away from a client.");

        private static FileStateStatistics? _Nfs = null;
        private static FileStateStatistics? _Smb = null;

        #endregion

        #region Constructors-and-Factories

        static FileStateTelemetry()
        {
            Gauge("pepperx.files.opens", "Opens in the file state store.", s => s.Opens);
            Gauge("pepperx.files.locks", "Byte-range locks in the file state store.", s => s.Locks);
            Gauge("pepperx.files.caching_grants", "Delegations, oplocks, and leases in the file state store.", s => s.CachingGrants);
            Gauge("pepperx.files.clients", "NFS 4 clients in the file state store.", s => s.Clients, true);
            Gauge("pepperx.files.reclaims_pending", "Opens and locks held for clients to take back.", s => s.Reclaims, true);
            Gauge("pepperx.files.grace_active", "1 during a grace period.", s => s.GraceActive ? 1 : 0, true);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Record a lock or an open refused because another client holds the file.
        /// </summary>
        /// <param name="protocol">nfs or rest.</param>
        /// <param name="kind">lock, share, or delegation.</param>
        public static void RecordConflict(string protocol, string kind)
        {
            _Conflicts.Add(1, new TagList { { _TagProtocol, protocol }, { _TagKind, kind } });
        }

        /// <summary>
        /// Record a caching grant asked back from its client.
        /// </summary>
        /// <param name="protocol">nfs or smb.</param>
        /// <param name="kind">delegation or oplock.</param>
        public static void RecordRecall(string protocol, string kind)
        {
            _Recalls.Add(1, new TagList { { _TagProtocol, protocol }, { _TagKind, kind } });
        }

        /// <summary>
        /// Record an NFS grace period begun or extended by this controller.
        /// </summary>
        public static void RecordGracePeriod()
        {
            _GracePeriods.Add(1, new KeyValuePair<string, object?>(_TagProtocol, FileOperationTelemetry.Nfs));
        }

        /// <summary>
        /// Record an open or a lock that an administrator took away from a client.
        /// </summary>
        /// <param name="protocol">Protocol.</param>
        /// <param name="kind">Open or lock.</param>
        /// <param name="outcome">Outcome.</param>
        public static void RecordRelease(FileStateProtocolEnum protocol, FileHoldKindEnum kind, FileHoldReleaseOutcomeEnum outcome)
        {
            _Releases.Add(1, new TagList
            {
                { _TagProtocol, protocol == FileStateProtocolEnum.Nfs ? FileOperationTelemetry.Nfs : FileOperationTelemetry.Smb },
                { _TagKind, kind == FileHoldKindEnum.Open ? "open" : KindLock },
                { _TagStatus, outcome.ToString().ToLowerInvariant() }
            });
        }

        /// <summary>
        /// Record an NFS client's request to take an open or a lock back.
        /// </summary>
        /// <param name="accepted">Whether the client held it.</param>
        public static void RecordReclaim(bool accepted)
        {
            _Reclaims.Add(1, new TagList { { _TagProtocol, FileOperationTelemetry.Nfs }, { _TagStatus, accepted ? "ok" : "refused" } });
        }

        /// <summary>
        /// Publish the state store's counts for the gauges.
        /// </summary>
        /// <param name="nfs">NFS state, or null to report none.</param>
        /// <param name="smb">SMB state, or null to report none.</param>
        public static void SetStatistics(FileStateStatistics? nfs, FileStateStatistics? smb)
        {
            Volatile.Write(ref _Nfs, nfs);
            Volatile.Write(ref _Smb, smb);
        }

        #endregion

        #region Private-Methods

        private static void Gauge(string name, string description, Func<FileStateStatistics, long> read, bool nfsOnly = false)
        {
            PepperXTelemetry.Meter.CreateObservableGauge<long>(name, () => Observe(read, nfsOnly), null, description);
        }

        private static List<Measurement<long>> Observe(Func<FileStateStatistics, long> read, bool nfsOnly)
        {
            List<Measurement<long>> values = new List<Measurement<long>>(2);
            FileStateStatistics? nfs = Volatile.Read(ref _Nfs);
            FileStateStatistics? smb = Volatile.Read(ref _Smb);
            if (nfs != null) values.Add(new Measurement<long>(read(nfs), new KeyValuePair<string, object?>(_TagProtocol, FileOperationTelemetry.Nfs)));
            if (smb != null && !nfsOnly) values.Add(new Measurement<long>(read(smb), new KeyValuePair<string, object?>(_TagProtocol, FileOperationTelemetry.Smb)));
            return values;
        }

        #endregion
    }
}
