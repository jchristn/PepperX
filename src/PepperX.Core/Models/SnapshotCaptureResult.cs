namespace PepperX.Core.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// What a snapshot capture recorded.
    /// </summary>
    public class SnapshotCaptureResult
    {
        #region Public-Members

        /// <summary>
        /// The instant the snapshot shows.
        /// </summary>
        public DateTime AsOfUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// How long the capture held writers to the container, in milliseconds.
        /// </summary>
        public double StallMs { get; set; } = 0;

        /// <summary>
        /// Attempts it took.
        /// </summary>
        public int Attempts { get; set; } = 0;

        /// <summary>
        /// Current objects captured.
        /// </summary>
        public long ObjectCount { get; set; } = 0;

        /// <summary>
        /// Noncurrent versions and delete markers captured.
        /// </summary>
        public long VersionCount { get; set; } = 0;

        /// <summary>
        /// Logical bytes of the current objects.
        /// </summary>
        public long TotalBytes { get; set; } = 0;

        /// <summary>
        /// Structured-value snapshot files written for the capture.
        /// </summary>
        public long SnapshotsWritten { get; set; } = 0;

        /// <summary>
        /// Extents to reclaim (snapshot files a restarted attempt no longer needs, and snapshots a new one superseded).
        /// </summary>
        public List<Extent> Released { get; set; } = new List<Extent>();

        /// <summary>
        /// Warnings (values that could not be captured).
        /// </summary>
        public List<string> Warnings { get; set; } = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SnapshotCaptureResult()
        {
        }

        #endregion
    }
}
