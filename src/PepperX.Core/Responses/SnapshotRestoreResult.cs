namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// What a selective restore from a snapshot did.
    /// </summary>
    public class SnapshotRestoreResult
    {
        #region Public-Members

        /// <summary>
        /// The snapshot restored from.
        /// </summary>
        public string SnapshotId { get; set; } = String.Empty;

        /// <summary>
        /// The container restored into.
        /// </summary>
        public string TargetContainer { get; set; } = String.Empty;

        /// <summary>
        /// Keys restored.
        /// </summary>
        public long KeysRestored { get; set; } = 0;

        /// <summary>
        /// Bytes restored.
        /// </summary>
        public long BytesRestored { get; set; } = 0;

        /// <summary>
        /// Named keys the snapshot does not hold.
        /// </summary>
        public long NotFound { get; set; } = 0;

        /// <summary>
        /// Keys left alone because they exist in the target and <c>Overwrite</c> was false.
        /// </summary>
        public long Skipped { get; set; } = 0;

        /// <summary>
        /// Keys whose expiry has passed, which are not restored.
        /// </summary>
        public long ExpiredSkipped { get; set; } = 0;

        /// <summary>
        /// Keys that could not be restored (see <see cref="Warnings"/>).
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
        public SnapshotRestoreResult()
        {
        }

        #endregion
    }
}
