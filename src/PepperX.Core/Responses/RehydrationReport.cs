namespace PepperX.Core.Responses
{
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// Outcome of a rehydration run.
    /// </summary>
    public class RehydrationReport
    {
        #region Public-Members

        /// <summary>
        /// Mode the run executed in.
        /// </summary>
        public RehydrationModeEnum Mode { get; set; } = RehydrationModeEnum.Verify;

        /// <summary>
        /// Whether the run completed without error.
        /// </summary>
        public bool Success { get; set; } = true;

        /// <summary>
        /// Number of containers discovered in storage.
        /// </summary>
        public long ContainersDiscovered { get; set; } = 0;

        /// <summary>
        /// Number of extents discovered in storage.
        /// </summary>
        public long ExtentsDiscovered { get; set; } = 0;

        /// <summary>
        /// Number of database rows added.
        /// </summary>
        public long RowsAdded { get; set; } = 0;

        /// <summary>
        /// Number of database rows removed.
        /// </summary>
        public long RowsRemoved { get; set; } = 0;

        /// <summary>
        /// Extents found in storage, absent from the database, whose expiry (from the extent header, or from
        /// its expiry sidecar when the expiry was changed after the write) had already passed. Repair and
        /// Rebuild delete them from storage rather than restoring them, so an expired object never comes back;
        /// Verify reports them as drift.
        /// </summary>
        public long ExpiredRemoved { get; set; } = 0;

        /// <summary>
        /// Structured values (Durable mode) restored from version 2 snapshots, included in <see cref="RowsAdded"/>.
        /// </summary>
        public long StructuredRestored { get; set; } = 0;

        /// <summary>
        /// Structured values (Durable mode) whose snapshot is older than their last change, or missing. The
        /// database rows are current; a rebuild from storage alone would restore these as of their snapshot.
        /// </summary>
        public long StaleSnapshots { get; set; } = 0;

        /// <summary>
        /// Human-readable descriptions of drift found (for verify mode) or reconciled. Never null.
        /// </summary>
        public List<string> Drift
        {
            get
            {
                return _Drift;
            }
            set
            {
                _Drift = value ?? new List<string>();
            }
        }

        /// <summary>
        /// Total run duration in milliseconds.
        /// </summary>
        public double DurationMs { get; set; } = 0;

        #endregion

        #region Private-Members

        private List<string> _Drift = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty rehydration report.
        /// </summary>
        public RehydrationReport()
        {
        }

        #endregion
    }
}
