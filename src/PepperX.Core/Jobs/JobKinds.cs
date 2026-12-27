namespace PepperX.Core.Jobs
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// The job kinds PepperX defines (archive/FILE_PROTOCOLS_PLAN.md F27). The registry a controller lists is these, with the handlers it
    /// runs; the data protection kinds keep their own workers and routes.
    /// </summary>
    public static class JobKinds
    {
        #region Public-Members

        /// <summary>
        /// A folder rename's rewrite of the stored keys under the folder (F25).
        /// </summary>
        public const string Rename = "Rename";

        /// <summary>
        /// An object unlinked while open, freed once no live handle holds it (F26).
        /// </summary>
        public const string DeferredDelete = "DeferredDelete";

        /// <summary>
        /// One pass of the expiry sweep: expired objects, hash fields, set members, and time series samples (a schedule's runs).
        /// </summary>
        public const string ExpirySweep = "ExpirySweep";

        /// <summary>
        /// The capture of one backup and its export.
        /// </summary>
        public const string Backup = "Backup";

        /// <summary>
        /// The restore of one backup into containers.
        /// </summary>
        public const string Restore = "Restore";

        /// <summary>
        /// Frees the export and extents of a deleted backup.
        /// </summary>
        public const string BackupDelete = "BackupDelete";

        /// <summary>
        /// The copy of a snapshot into a new container.
        /// </summary>
        public const string Clone = "Clone";

        /// <summary>
        /// Makes a container match one of its snapshots.
        /// </summary>
        public const string SnapshotRollback = "SnapshotRollback";

        /// <summary>
        /// The restore of a snapshot's objects into a container.
        /// </summary>
        public const string SnapshotRestore = "SnapshotRestore";

        /// <summary>
        /// Frees the manifest and extents of a deleted snapshot.
        /// </summary>
        public const string SnapshotDelete = "SnapshotDelete";

        /// <summary>
        /// Deletes a container: its objects, versions, and uploads, then the container itself and its manifest.
        /// </summary>
        public const string ContainerDelete = "ContainerDelete";

        /// <summary>
        /// Deletes files and folders of a container with everything in them (FP28).
        /// </summary>
        public const string FileDelete = "FileDelete";

        /// <summary>
        /// Destroys deleted extents in batches: after FLUSHDB and FLUSHALL, and what a stopped controller left.
        /// </summary>
        public const string TombstoneSweep = "TombstoneSweep";

        /// <summary>
        /// Deletes the shards of destroyed extents from their storage nodes.
        /// </summary>
        public const string ShardDelete = "ShardDelete";

        /// <summary>
        /// Rewrites one file's many small pieces as few large ones; the scheduled run looks for files that still need it.
        /// </summary>
        public const string Compaction = "Compaction";

        /// <summary>
        /// Reads whether every extent is safe, once for the cluster.
        /// </summary>
        public const string StorageHealth = "StorageHealth";

        /// <summary>
        /// Clears what stopped controllers leave: read leases, their own records, and file protocol state.
        /// </summary>
        public const string ClusterCleanup = "ClusterCleanup";

        /// <summary>
        /// Deletes request history past its retention.
        /// </summary>
        public const string HistoryPrune = "HistoryPrune";

        /// <summary>
        /// Deletes multipart uploads that nobody completed, and staged parts without an upload.
        /// </summary>
        public const string MultipartExpiry = "MultipartExpiry";

        /// <summary>
        /// Destroys the content of writes that never committed, and retained content nothing refers to any more.
        /// </summary>
        public const string ExtentCleanup = "ExtentCleanup";

        /// <summary>
        /// Counts extent files without a database row. Deletes nothing.
        /// </summary>
        public const string UnreferencedFiles = "UnreferencedFiles";

        /// <summary>
        /// Deletes backups past their retention.
        /// </summary>
        public const string BackupRetention = "BackupRetention";

        /// <summary>
        /// Takes the snapshot a snapshot schedule asks for and applies the schedule's keep rules.
        /// </summary>
        public const string SnapshotSchedule = "SnapshotSchedule";

        /// <summary>
        /// Starts due snapshot schedules, deletes expired snapshots, and measures what snapshots alone keep.
        /// </summary>
        public const string SnapshotMaintenance = "SnapshotMaintenance";

        /// <summary>
        /// Writes the manifests of snapshots that have none in the current format, once each.
        /// </summary>
        public const string SnapshotManifests = "SnapshotManifests";

        /// <summary>
        /// Deletes the object versions and delete markers that containers' retention settings no longer keep.
        /// </summary>
        public const string VersionRetention = "VersionRetention";

        /// <summary>
        /// Writes queued manifest records to storage.
        /// </summary>
        public const string ManifestPass = "ManifestPass";

        /// <summary>
        /// Writes the storage copies of structured values that a stopped controller did not write.
        /// </summary>
        public const string StructuredSnapshotPickup = "StructuredSnapshotPickup";

        /// <summary>
        /// Deletes analytics data past its retention.
        /// </summary>
        public const string AnalyticsRetention = "AnalyticsRetention";

        /// <summary>
        /// Minutes a completed run of a schedule that had nothing to do stays listed, so that frequent schedules do not fill the job
        /// table. The schedule itself keeps its last run and result.
        /// </summary>
        public const int IdleRunRetentionMinutes = 60;

        /// <summary>
        /// Longest kind name the job table holds.
        /// </summary>
        public const int MaxKindLength = 48;

        /// <summary>
        /// Longest purpose key the job table holds.
        /// </summary>
        public const int MaxPurposeKeyLength = 512;

        /// <summary>
        /// The data protection kinds (storage jobs), as stored.
        /// </summary>
        public static readonly IReadOnlyList<string> StorageKinds = Array.AsReadOnly(Enum.GetNames(typeof(StorageJobKindEnum)));

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a kind is one of the data protection kinds.
        /// </summary>
        /// <param name="kind">Kind.</param>
        /// <returns>True for a storage job kind.</returns>
        public static bool IsStorage(string? kind)
        {
            if (String.IsNullOrEmpty(kind)) return false;
            foreach (string storage in StorageKinds)
            {
                if (String.Equals(storage, kind, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        /// <summary>
        /// The registry entries of the data protection kinds.
        /// </summary>
        /// <returns>Entries.</returns>
        public static List<JobKindInfo> StorageKindInfos()
        {
            List<JobKindInfo> list = new List<JobKindInfo>();
            JobKindInfo repair = Storage(nameof(StorageJobKindEnum.Repair), "Restores the shards an extent lost (a failed volume or node, or a scrub's finding).");
            repair.Cancellable = false;
            list.Add(repair);
            list.Add(Storage(nameof(StorageJobKindEnum.Drain), "Moves every shard off a storage node or volume that is being retired."));
            list.Add(Storage(nameof(StorageJobKindEnum.Reprotect), "Rewrites a container's extents under its new protection policy."));
            list.Add(Storage(nameof(StorageJobKindEnum.Rebalance), "Moves shards to even out storage nodes, as a rebalance plan says."));
            list.Add(Storage(nameof(StorageJobKindEnum.OrphanPurge), "Deletes shards that no extent references."));
            return list;
        }

        #endregion

        #region Private-Methods

        private static JobKindInfo Storage(string kind, string description)
        {
            return new JobKindInfo
            {
                Kind = kind,
                Description = description,
                Unit = "extents",
                Cancellable = true,
                Retryable = true,
                Concurrency = 0,
                Storage = true
            };
        }

        #endregion
    }
}
