namespace PepperX.Core.Settings
{
    using System;

    /// <summary>
    /// The unified storage model (archive/FILE_PROTOCOLS_PLAN.md, "Unified storage model"): how object content is laid out as inline
    /// bytes, one extent, or a piece list, the manifest records that let a database be rebuilt from storage nodes, and the
    /// POSIX attributes an object gets when the protocol that wrote it carries none. Every field is clamped on assignment and
    /// read live: chunk size applies to containers created afterwards, the inline limit and manifest cadence to the next
    /// commit, and the default attributes to objects written afterwards.
    /// </summary>
    public class FilesSettings
    {
        #region Public-Members

        /// <summary>
        /// Smallest chunk size a container can be created with, in bytes (1 MiB).
        /// </summary>
        public const int MinPieceBytes = 1048576;

        /// <summary>
        /// Largest chunk size a container can be created with, in bytes (64 MiB).
        /// </summary>
        public const int MaxPieceBytes = 67108864;

        /// <summary>
        /// Largest value <see cref="InlineMaxBytes"/> accepts, in bytes (64 KiB).
        /// </summary>
        public const int MaxInlineBytes = 65536;

        /// <summary>
        /// The permission bits a mode can carry (<c>07777</c>: the set-user-ID, set-group-ID, and sticky bits and the nine
        /// permission bits). The file type is not part of the stored mode.
        /// </summary>
        public const int ModeMask = 4095;

        /// <summary>
        /// Largest POSIX user or group ID (4294967294; 4294967295 is reserved as "no ID").
        /// </summary>
        public const long MaxPosixId = 4294967294L;

        /// <summary>
        /// Most manifest records the writer puts in one segment.
        /// </summary>
        public const int ManifestSegmentRecords = 1000;

        /// <summary>
        /// Most containers the manifest writer drains in one pass.
        /// </summary>
        public const int ManifestContainersPerPass = 100;

        /// <summary>
        /// Seconds between manifest writer passes when <c>Storage.StructuredSnapshotDelaySeconds</c> is 0.
        /// </summary>
        public const int ManifestMinimumIntervalSeconds = 1;

        /// <summary>
        /// Smallest value <see cref="WriteBackMaxBytes"/> accepts, in bytes (16 MiB).
        /// </summary>
        public const long MinWriteBackBytes = 16777216L;

        /// <summary>
        /// Largest value <see cref="WriteBackMaxBytes"/> accepts, in bytes (16 GiB).
        /// </summary>
        public const long MaxWriteBackBytes = 17179869184L;

        /// <summary>
        /// Smallest value <see cref="WriteBackMaxAgeMs"/> accepts.
        /// </summary>
        public const int MinWriteBackAgeMs = 100;

        /// <summary>
        /// Largest value <see cref="WriteBackMaxAgeMs"/> accepts.
        /// </summary>
        public const int MaxWriteBackAgeMs = 60000;

        /// <summary>
        /// The write-back flusher looks for dirty data older than <see cref="WriteBackMaxAgeMs"/> this many times per
        /// <see cref="WriteBackMaxAgeMs"/>.
        /// </summary>
        public const int WriteBackChecksPerAge = 4;

        /// <summary>
        /// Largest value <see cref="CompactionMaxBytesPerSecond"/> accepts, in bytes per second (4 GiB).
        /// </summary>
        public const long MaxCompactionBytesPerSecond = 4294967296L;

        /// <summary>
        /// The compactor rewrites a window of the piece size whose pieces average fewer bytes than this (1 MiB), when it has
        /// two or more. Larger pieces read well enough that rewriting them costs more than it saves.
        /// </summary>
        public const int CompactionMinAveragePieceBytes = 1048576;

        /// <summary>
        /// Most bytes one compaction commit rewrites (64 MiB); a larger object is compacted in several commits.
        /// </summary>
        public const int CompactionBatchBytes = 67108864;

        /// <summary>
        /// Length of a write verifier in bytes, as NFS carries it.
        /// </summary>
        public const int WriteVerifierBytes = 8;

        /// <summary>
        /// Most bytes one file read or write moves (archive/FILE_PROTOCOLS_PLAN.md FP2): 64 MiB, above every NFS and SMB transfer size.
        /// </summary>
        public const int MaxRangeIoBytes = 67108864;

        /// <summary>
        /// Milliseconds between checks while a commit waits for a manifest record another controller is writing (F21).
        /// </summary>
        public const int ManifestFlushPollMs = 10;

        /// <summary>
        /// Smallest <see cref="LockLeaseSeconds"/>, in seconds.
        /// </summary>
        public const int MinLockLeaseSeconds = 15;

        /// <summary>
        /// Largest <see cref="LockLeaseSeconds"/>, in seconds.
        /// </summary>
        public const int MaxLockLeaseSeconds = 600;

        /// <summary>
        /// Smallest <see cref="RecallTimeoutSeconds"/>, in seconds.
        /// </summary>
        public const int MinRecallTimeoutSeconds = 1;

        /// <summary>
        /// Largest <see cref="RecallTimeoutSeconds"/>, in seconds.
        /// </summary>
        public const int MaxRecallTimeoutSeconds = 90;

        /// <summary>
        /// Smallest <see cref="DeferredDeleteIntervalSeconds"/>, in seconds.
        /// </summary>
        public const int MinDeferredDeleteIntervalSeconds = 1;

        /// <summary>
        /// Largest <see cref="DeferredDeleteIntervalSeconds"/>, in seconds.
        /// </summary>
        public const int MaxDeferredDeleteIntervalSeconds = 3600;

        /// <summary>
        /// Smallest <see cref="DeferredDeleteBatchSize"/>.
        /// </summary>
        public const int MinDeferredDeleteBatchSize = 1;

        /// <summary>
        /// Largest <see cref="DeferredDeleteBatchSize"/>.
        /// </summary>
        public const int MaxDeferredDeleteBatchSize = 10000;

        /// <summary>
        /// Smallest value <see cref="RenameBatchKeys"/> accepts.
        /// </summary>
        public const int MinRenameBatchKeys = 10;

        /// <summary>
        /// Largest value <see cref="RenameBatchKeys"/> accepts.
        /// </summary>
        public const int MaxRenameBatchKeys = 100000;

        /// <summary>
        /// Largest value <see cref="RenameWorkers"/> accepts.
        /// </summary>
        public const int MaxRenameWorkers = 16;

        /// <summary>
        /// Default <see cref="MaxSymlinkDepth"/>, as Linux.
        /// </summary>
        public const int DefaultMaxSymlinkDepth = 40;

        /// <summary>
        /// Largest value <see cref="MaxSymlinkDepth"/> accepts.
        /// </summary>
        public const int LargestMaxSymlinkDepth = 255;

        /// <summary>
        /// Smallest value <see cref="MaxLinkCount"/> accepts.
        /// </summary>
        public const long SmallestMaxLinkCount = 2;

        /// <summary>
        /// Largest value <see cref="MaxLinkCount"/> accepts.
        /// </summary>
        public const long LargestMaxLinkCount = 4294967294L;

        /// <summary>
        /// Largest value <see cref="DeferredDeleteWorkers"/> accepts.
        /// </summary>
        public const int MaxDeferredDeleteWorkers = 16;

        /// <summary>
        /// Milliseconds a rename worker waits after a batch found a folder being changed.
        /// </summary>
        public const int RenameBusyBackoffMs = 50;

        /// <summary>
        /// Names a reader walks in each batch when it brings a moving container's stored keys up to date before a range read (a
        /// listing, a version page, KEYS or SCAN, a search refresh, a snapshot).
        /// </summary>
        public const int RenameCatchUpBatchKeys = 5000;

        /// <summary>
        /// The logical piece size of content, in bytes, for containers created after a change: whole-object writes are
        /// described as pieces of this size and partial writes land in chunks of it (F3). 1 MiB to 64 MiB, default 4 MiB.
        /// A container keeps the size it was created with.
        /// </summary>
        public int PieceBytes
        {
            get
            {
                return _PieceBytes;
            }
            set
            {
                _PieceBytes = Math.Clamp(value, MinPieceBytes, MaxPieceBytes);
            }
        }

        /// <summary>
        /// Largest content kept in the object's database row instead of an extent (F17), in bytes. Applies to content
        /// committed through the content path (file protocols); whole-object writes over the object protocols always write
        /// one extent. 0 (never inline) to 65536, default 4096.
        /// </summary>
        public int InlineMaxBytes
        {
            get
            {
                return _InlineMaxBytes;
            }
            set
            {
                _InlineMaxBytes = Math.Clamp(value, 0, MaxInlineBytes);
            }
        }

        /// <summary>
        /// Piece-list changes of one object between full manifest checkpoints. Each change in between writes a delta record
        /// with only the pieces that changed; rehydration replays the newest checkpoint and the deltas after it. 1 (every
        /// record is a checkpoint) to 4096, default 64.
        /// </summary>
        public int ManifestCheckpointEvery
        {
            get
            {
                return _ManifestCheckpointEvery;
            }
            set
            {
                _ManifestCheckpointEvery = Math.Clamp(value, 1, 4096);
            }
        }

        /// <summary>
        /// Permission bits of a file written by a protocol without attributes (S3, REST, RESP, WebSockets, MCP), when its
        /// container sets none. Octal permission bits, 0 to 07777, default 0644 (420).
        /// </summary>
        public int DefaultFileMode
        {
            get
            {
                return _DefaultFileMode;
            }
            set
            {
                _DefaultFileMode = value & ModeMask;
            }
        }

        /// <summary>
        /// Permission bits of a directory created without attributes, when its container sets none. Octal permission bits,
        /// 0 to 07777, default 0755 (493).
        /// </summary>
        public int DefaultDirectoryMode
        {
            get
            {
                return _DefaultDirectoryMode;
            }
            set
            {
                _DefaultDirectoryMode = value & ModeMask;
            }
        }

        /// <summary>
        /// Owner of an object written without attributes, when its container sets none. 0 to 4294967294, default 0.
        /// </summary>
        public long DefaultUid
        {
            get
            {
                return _DefaultUid;
            }
            set
            {
                _DefaultUid = Math.Clamp(value, 0, MaxPosixId);
            }
        }

        /// <summary>
        /// Group of an object written without attributes, when its container sets none. 0 to 4294967294, default 0.
        /// </summary>
        public long DefaultGid
        {
            get
            {
                return _DefaultGid;
            }
            set
            {
                _DefaultGid = Math.Clamp(value, 0, MaxPosixId);
            }
        }

        /// <summary>
        /// How long a controller trusts its last answer to "does every node understand multi-piece content" (FP1.7), in
        /// seconds. Until every live controller reports the capability, inline and multi-piece commits are refused with
        /// 409 <c>ClusterUpgradeRequired</c>; once they all do, the cluster records it and the check is never made again.
        /// 1 to 3600, default 30.
        /// </summary>
        public int FeatureCheckIntervalSeconds
        {
            get
            {
                return _FeatureCheckIntervalSeconds;
            }
            set
            {
                _FeatureCheckIntervalSeconds = Math.Clamp(value, 1, 3600);
            }
        }

        /// <summary>
        /// How many resolved paths each controller keeps in its entry cache (FP3.2), so a read of a deep key resolves in two index
        /// probes. An entry is trusted while its container's namespace generation is unchanged and its object is still current;
        /// renames raise the generation, and object events drop entries early. 0 turns the cache off. 0 to 10,000,000, default
        /// 100,000.
        /// </summary>
        public int EntryCacheEntries
        {
            get
            {
                return _EntryCacheEntries;
            }
            set
            {
                _EntryCacheEntries = Math.Clamp(value, 0, 10000000);
            }
        }

        /// <summary>
        /// Most dirty bytes this controller's write-back buffer holds (archive/FILE_PROTOCOLS_PLAN.md FP2.2). Unstable NFS writes and SMB
        /// writes without write-through wait here until a commit, a close, or <see cref="WriteBackMaxAgeMs"/>; over this limit,
        /// a write first flushes the oldest objects, which slows writers until the buffer drains. 16777216 (16 MiB) to
        /// 17179869184 (16 GiB), default 268435456 (256 MiB).
        /// </summary>
        public long WriteBackMaxBytes
        {
            get
            {
                return _WriteBackMaxBytes;
            }
            set
            {
                _WriteBackMaxBytes = Math.Clamp(value, MinWriteBackBytes, MaxWriteBackBytes);
            }
        }

        /// <summary>
        /// Most time a buffered write waits before it is committed, in milliseconds (FP2.2). It bounds how much acknowledged SMB
        /// data a controller crash can lose (F22). 100 to 60000, default 5000.
        /// </summary>
        public int WriteBackMaxAgeMs
        {
            get
            {
                return _WriteBackMaxAgeMs;
            }
            set
            {
                _WriteBackMaxAgeMs = Math.Clamp(value, MinWriteBackAgeMs, MaxWriteBackAgeMs);
            }
        }

        /// <summary>
        /// Most bytes per second this controller's compactor rewrites (FP2.5): it merges an object's small pieces into new data
        /// extents once nothing has written the object for <see cref="WriteBackMaxAgeMs"/>. 0 turns compaction off. 0 to
        /// 4294967296, default 67108864 (64 MiB/s).
        /// </summary>
        public long CompactionMaxBytesPerSecond
        {
            get
            {
                return _CompactionMaxBytesPerSecond;
            }
            set
            {
                _CompactionMaxBytesPerSecond = Math.Clamp(value, 0L, MaxCompactionBytesPerSecond);
            }
        }

        /// <summary>
        /// How long the file protocol state a controller holds (NFS and SMB opens, share reservations, byte-range locks, client
        /// records, delegations, oplocks, and leases) outlives the controller's last renewal, in seconds. The controller renews
        /// every third of this. A controller that stops renewing has failed: after this lease its SMB state is released, and its
        /// NFS state is handed to a grace period of <c>Nfs.GracePeriodSeconds</c> in which its clients reclaim it on other
        /// controllers, after which whatever was not reclaimed is released. 15 to 600, default 90. Live.
        /// </summary>
        public int LockLeaseSeconds
        {
            get
            {
                return _LockLeaseSeconds;
            }
            set
            {
                _LockLeaseSeconds = Math.Clamp(value, MinLockLeaseSeconds, MaxLockLeaseSeconds);
            }
        }

        /// <summary>
        /// How long a write, delete, or rename waits for a client that caches the file (an SMB oplock or lease) to give that up, in
        /// seconds, whatever protocol and node the write comes over (FP13). After that the client's right to cache is revoked and the
        /// write goes on. 1 to 90, default 15. Live; opens over SMB that wait for another SMB client use the value from when the
        /// controller's SMB server started.
        /// </summary>
        public int RecallTimeoutSeconds
        {
            get
            {
                return _RecallTimeoutSeconds;
            }
            set
            {
                _RecallTimeoutSeconds = Math.Clamp(value, MinRecallTimeoutSeconds, MaxRecallTimeoutSeconds);
            }
        }

        /// <summary>
        /// Most names one batch of a folder rename job walks (F25, FP3.10): each batch is one transaction that rewrites the stored
        /// keys of that many names and their versions. Larger batches finish a job sooner; a rename of a folder that a batch is
        /// walking waits for that batch to commit. 10 to 100000, default 1000. Live.
        /// </summary>
        public int RenameBatchKeys
        {
            get
            {
                return _RenameBatchKeys;
            }
            set
            {
                _RenameBatchKeys = Math.Clamp(value, MinRenameBatchKeys, MaxRenameBatchKeys);
            }
        }

        /// <summary>
        /// Rename jobs this controller runs at once (F25, FP3.10). 0 runs none here (another controller must run them); jobs of a
        /// controller that stops are taken over by the others when its lease lapses. 0 to 16, default 2. Restart.
        /// </summary>
        public int RenameWorkers
        {
            get
            {
                return _RenameWorkers;
            }
            set
            {
                _RenameWorkers = Math.Clamp(value, 0, MaxRenameWorkers);
            }
        }

        /// <summary>
        /// Deferred-delete jobs (archive/FILE_PROTOCOLS_PLAN.md F26, F27) this controller runs at once: each checks one unlinked object and
        /// frees it once no live handle holds it. 0 to 16, default 1 (0 runs none here; the other controllers do). Restart.
        /// </summary>
        public int DeferredDeleteWorkers
        {
            get
            {
                return _DeferredDeleteWorkers;
            }
            set
            {
                _DeferredDeleteWorkers = Math.Clamp(value, 0, MaxDeferredDeleteWorkers);
            }
        }

        /// <summary>
        /// How often an unlinked object's deferred-delete job looks again whether a live handle still holds it, in seconds
        /// (archive/FILE_PROTOCOLS_PLAN.md F26, F27): a close frees its object at once; the job catches the rest, including handles of
        /// controllers whose lease lapsed. Each controller also renews its own handle lease at least this often (and at least
        /// every third of <see cref="LockLeaseSeconds"/>). 1 to 3600, default 10. Live (next look).
        /// </summary>
        public int DeferredDeleteIntervalSeconds
        {
            get
            {
                return _DeferredDeleteIntervalSeconds;
            }
            set
            {
                _DeferredDeleteIntervalSeconds = Math.Clamp(value, MinDeferredDeleteIntervalSeconds, MaxDeferredDeleteIntervalSeconds);
            }
        }

        /// <summary>
        /// Most unlinked objects one deferred-delete reaper pass frees (F26); a pass that frees this many runs again at once.
        /// 1 to 10000, default 100. Live.
        /// </summary>
        public int DeferredDeleteBatchSize
        {
            get
            {
                return _DeferredDeleteBatchSize;
            }
            set
            {
                _DeferredDeleteBatchSize = Math.Clamp(value, MinDeferredDeleteBatchSize, MaxDeferredDeleteBatchSize);
            }
        }

        /// <summary>
        /// Symbolic links one path may pass through (archive/FILE_PROTOCOLS_PLAN.md FP6.7) before a resolve that follows links gives up,
        /// so a link that points at itself ends. 1 to 255, default 40. Live.
        /// </summary>
        public int MaxSymlinkDepth
        {
            get
            {
                return _MaxSymlinkDepth;
            }
            set
            {
                _MaxSymlinkDepth = Math.Clamp(value, 1, LargestMaxSymlinkDepth);
            }
        }

        /// <summary>
        /// Most names (hard links) a file can have (archive/FILE_PROTOCOLS_PLAN.md FP6.7); one more is refused with <c>TooManyLinks</c>.
        /// 2 to 4294967294, default 65000. Live. Lowering it leaves the names files already have.
        /// </summary>
        public long MaxLinkCount
        {
            get
            {
                return _MaxLinkCount;
            }
            set
            {
                _MaxLinkCount = Math.Clamp(value, SmallestMaxLinkCount, LargestMaxLinkCount);
            }
        }

        /// <summary>
        /// Whether controllers check POSIX mode bits for file protocol requests (F10): NFS clients with AUTH_SYS are checked
        /// against each object's owner, group, and mode, after the export's squash; root (uid 0 after squash) passes every
        /// check. Off, every request that reaches the namespace is allowed, as on a server exported with <c>no_acl</c> and
        /// permissive modes. Default true. Live.
        /// </summary>
        public bool EnforceModeBits { get; set; } = true;

        #endregion

        #region Private-Members

        private long _CompactionMaxBytesPerSecond = 67108864L;
        private long _WriteBackMaxBytes = 268435456L;
        private int _WriteBackMaxAgeMs = 5000;
        private int _PieceBytes = 4194304;
        private int _InlineMaxBytes = 4096;
        private int _ManifestCheckpointEvery = 64;
        private int _DefaultFileMode = 420;
        private int _DefaultDirectoryMode = 493;
        private long _DefaultUid = 0;
        private long _DefaultGid = 0;
        private int _EntryCacheEntries = 100000;
        private int _FeatureCheckIntervalSeconds = 30;
        private int _LockLeaseSeconds = 90;
        private int _RecallTimeoutSeconds = 15;
        private int _RenameBatchKeys = 1000;
        private int _DeferredDeleteIntervalSeconds = 10;
        private int _DeferredDeleteBatchSize = 100;
        private int _RenameWorkers = 2;
        private int _DeferredDeleteWorkers = 1;
        private int _MaxSymlinkDepth = DefaultMaxSymlinkDepth;
        private long _MaxLinkCount = 65000;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with defaults.
        /// </summary>
        public FilesSettings()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Validate the section. Every field is clamped on assignment, so there is nothing that cannot work.
        /// </summary>
        /// <param name="error">One-line reason naming the field, when the result is false.</param>
        /// <returns>True when valid.</returns>
        public bool Validate(out string? error)
        {
            error = null;
            return true;
        }

        /// <summary>
        /// Copy the section.
        /// </summary>
        /// <returns>A copy.</returns>
        public FilesSettings Clone()
        {
            return new FilesSettings
            {
                PieceBytes = _PieceBytes,
                InlineMaxBytes = _InlineMaxBytes,
                ManifestCheckpointEvery = _ManifestCheckpointEvery,
                DefaultFileMode = _DefaultFileMode,
                DefaultDirectoryMode = _DefaultDirectoryMode,
                DefaultUid = _DefaultUid,
                DefaultGid = _DefaultGid,
                FeatureCheckIntervalSeconds = _FeatureCheckIntervalSeconds,
                WriteBackMaxBytes = _WriteBackMaxBytes,
                WriteBackMaxAgeMs = _WriteBackMaxAgeMs,
                CompactionMaxBytesPerSecond = _CompactionMaxBytesPerSecond,
                LockLeaseSeconds = _LockLeaseSeconds,
                RecallTimeoutSeconds = _RecallTimeoutSeconds,
                RenameBatchKeys = _RenameBatchKeys,
                RenameWorkers = _RenameWorkers,
                DeferredDeleteIntervalSeconds = _DeferredDeleteIntervalSeconds,
                DeferredDeleteBatchSize = _DeferredDeleteBatchSize,
                DeferredDeleteWorkers = _DeferredDeleteWorkers,
                EntryCacheEntries = _EntryCacheEntries,
                MaxSymlinkDepth = _MaxSymlinkDepth,
                MaxLinkCount = _MaxLinkCount,
                EnforceModeBits = EnforceModeBits
            };
        }

        #endregion
    }
}
