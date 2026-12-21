namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// What a rollback did.
    /// </summary>
    public class SnapshotRollbackResult
    {
        #region Public-Members

        /// <summary>
        /// The container rolled back.
        /// </summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>
        /// The snapshot rolled back to.
        /// </summary>
        public string SnapshotId { get; set; } = String.Empty;

        /// <summary>
        /// The safety snapshot taken first, or null when <c>PreserveCurrent</c> was false. Roll back to it to undo the rollback.
        /// </summary>
        public string? SafetySnapshotId { get; set; } = null;

        /// <summary>
        /// Name of the safety snapshot, or null.
        /// </summary>
        public string? SafetySnapshotName { get; set; } = null;

        /// <summary>
        /// Keys written back to the snapshot's value.
        /// </summary>
        public long KeysRestored { get; set; } = 0;

        /// <summary>
        /// Keys deleted because the snapshot does not hold them.
        /// </summary>
        public long KeysDeleted { get; set; } = 0;

        /// <summary>
        /// Keys already equal to the snapshot, left as they were.
        /// </summary>
        public long KeysUnchanged { get; set; } = 0;

        /// <summary>
        /// Keys in the snapshot whose expiry has passed, which a rollback does not bring back (absolute expiry times).
        /// </summary>
        public long ExpiredSkipped { get; set; } = 0;

        /// <summary>
        /// Keys that could not be rolled back (see <see cref="Warnings"/>).
        /// </summary>
        public long Failed { get; set; } = 0;

        /// <summary>
        /// True when every key was handled (<see cref="Failed"/> is 0). The response is 200 even when some keys failed, so
        /// check this (or <see cref="Failed"/>) rather than the status code.
        /// </summary>
        public bool Succeeded => Failed == 0;

        /// <summary>
        /// Up to 100 warnings.
        /// </summary>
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

        /// <summary>
        /// True when nothing was changed: the counts are what a rollback at that moment would have done.
        /// </summary>
        public bool DryRun { get; set; } = false;

        /// <summary>
        /// For a dry run, up to 1000 of the keys a rollback would change; null otherwise.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<SnapshotRollbackChange>? Changes { get; set; } = null;

        /// <summary>
        /// Whether a dry run found more changes than <see cref="Changes"/> holds.
        /// </summary>
        public bool ChangesTruncated { get; set; } = false;

        /// <summary>
        /// Duration in milliseconds.
        /// </summary>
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
