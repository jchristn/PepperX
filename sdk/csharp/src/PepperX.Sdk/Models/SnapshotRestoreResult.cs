namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The result of restoring objects from a snapshot.
    /// </summary>
    public class SnapshotRestoreResult
    {
        #region Public-Members

        /// <summary>Snapshot restored from.</summary>
        public string SnapshotId { get; set; } = String.Empty;

        /// <summary>Container restored into.</summary>
        public string TargetContainer { get; set; } = String.Empty;

        /// <summary>Keys restored.</summary>
        public long KeysRestored { get; set; } = 0;

        /// <summary>Bytes restored.</summary>
        public long BytesRestored { get; set; } = 0;

        /// <summary>Named keys the snapshot does not hold.</summary>
        public long NotFound { get; set; } = 0;

        /// <summary>Keys skipped because they exist and Overwrite was false.</summary>
        public long Skipped { get; set; } = 0;

        /// <summary>Keys whose expiry has passed, skipped.</summary>
        public long ExpiredSkipped { get; set; } = 0;

        /// <summary>Keys that could not be restored.</summary>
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
        public SnapshotRestoreResult()
        {
        }

        #endregion
    }
}
