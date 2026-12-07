namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// Structured-value snapshot counters reported in statistics (<c>Snapshots</c>). Durable mode writes snapshots of
    /// structured values to extent files after a delay; a Memory node reports <see cref="Applicable"/> false and zeros.
    /// </summary>
    public class SnapshotStatistics
    {
        #region Public-Members

        /// <summary>False in Memory mode, where no snapshots are written.</summary>
        public bool Applicable { get; set; } = true;

        /// <summary>Seconds a changed structured value waits before its snapshot is written.</summary>
        public int DelaySeconds { get; set; } = 0;

        /// <summary>Structured values changed since their last snapshot.</summary>
        public long Dirty { get; set; } = 0;

        /// <summary>Age in seconds of the oldest unsnapshotted change.</summary>
        public double LagSeconds { get; set; } = 0;

        /// <summary>Largest lag observed since start, in seconds.</summary>
        public double MaxLagSeconds { get; set; } = 0;

        /// <summary>Structured values whose snapshot is older than their current version.</summary>
        public long Stale { get; set; } = 0;

        /// <summary>Snapshots written since start.</summary>
        public long Written { get; set; } = 0;

        /// <summary>Snapshot passes skipped because nothing changed.</summary>
        public long Skipped { get; set; } = 0;

        /// <summary>Snapshots abandoned because a newer version arrived while writing.</summary>
        public long Superseded { get; set; } = 0;

        /// <summary>Snapshot writes that failed.</summary>
        public long Failed { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public SnapshotStatistics()
        {
        }

        #endregion
    }
}
