namespace PepperX.Core.Storage.Manifest
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A segment of manifest records for one container, written as a system extent (kind ObjectManifest). A checkpoint
    /// segment holds the whole manifested state of the container, and every earlier segment is retired after it. Not
    /// thread safe.
    /// </summary>
    public class ManifestSegment
    {
        #region Public-Members

        /// <summary>
        /// Container identifier.
        /// </summary>
        public string ContainerId { get; set; } = String.Empty;

        /// <summary>
        /// Segment number, increasing across the cluster.
        /// </summary>
        public long Segment { get; set; } = 0;

        /// <summary>
        /// Whether the segment is a checkpoint.
        /// </summary>
        public bool Checkpoint { get; set; } = false;

        /// <summary>
        /// When the segment was written.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Records, in queue order. Never null.
        /// </summary>
        public List<ManifestRecord> Records
        {
            get
            {
                return _Records;
            }
            set
            {
                _Records = value ?? new List<ManifestRecord>();
            }
        }

        #endregion

        #region Private-Members

        private List<ManifestRecord> _Records = new List<ManifestRecord>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty segment.
        /// </summary>
        public ManifestSegment()
        {
        }

        #endregion
    }
}
