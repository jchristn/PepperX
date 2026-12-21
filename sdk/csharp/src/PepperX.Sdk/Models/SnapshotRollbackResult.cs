namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The result of rolling a container back to a snapshot.
    /// </summary>
    public class SnapshotRollbackResult
    {
        #region Public-Members

        /// <summary>Container rolled back.</summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>Snapshot rolled back to.</summary>
        public string SnapshotId { get; set; } = String.Empty;

        /// <summary>Safety snapshot taken first, or null when PreserveCurrent was false.</summary>
        public string? SafetySnapshotId { get; set; } = null;

        /// <summary>Name of the safety snapshot, or null.</summary>
        public string? SafetySnapshotName { get; set; } = null;

        /// <summary>Keys given the snapshot's value.</summary>
        public long KeysRestored { get; set; } = 0;

        /// <summary>Keys the snapshot does not hold, deleted.</summary>
        public long KeysDeleted { get; set; } = 0;

        /// <summary>Keys already equal to the snapshot, left alone.</summary>
        public long KeysUnchanged { get; set; } = 0;

        /// <summary>Keys whose expiry has passed, skipped.</summary>
        public long ExpiredSkipped { get; set; } = 0;

        /// <summary>Keys that could not be rolled back.</summary>
        public long Failed { get; set; } = 0;

        /// <summary>True when every key was handled (<see cref="Failed"/> is 0). A 200 response does not mean every key
        /// succeeded; check <see cref="Succeeded"/> or <see cref="Failed"/>.</summary>
        public bool Succeeded { get; set; } = false;

        /// <summary>Up to 100 warnings.</summary>
        public List<string> Warnings
        {
            get
            {
                return _Warnings;
            }
            set
            {
                _Warnings = value ?? new List<string>();
            }
        }

        /// <summary>True when nothing was changed: the counts are what a rollback at that moment would have done.</summary>
        public bool DryRun { get; set; } = false;

        /// <summary>For a dry run, up to 1000 of the keys a rollback would change; null otherwise.</summary>
        public List<SnapshotRollbackChange>? Changes { get; set; } = null;

        /// <summary>Whether a dry run found more changes than <see cref="Changes"/> holds.</summary>
        public bool ChangesTruncated { get; set; } = false;

        /// <summary>Duration in milliseconds.</summary>
        public double DurationMs { get; set; } = 0;

        #endregion

        #region Private-Members

        private List<string> _Warnings = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SnapshotRollbackResult()
        {
        }

        #endregion
    }
}
