namespace PepperX.Core.Jobs
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// The job kinds PepperX defines (FILE_PROTOCOLS_PLAN.md F27). The registry a controller lists is these, with the handlers it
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
