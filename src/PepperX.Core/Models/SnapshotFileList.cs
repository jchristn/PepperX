namespace PepperX.Core.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A page of a folder of a snapshot (archive/FILE_PROTOCOLS_PLAN.md FP25). It does not count the folder: that would read all of it.
    /// </summary>
    public class SnapshotFileList
    {
        #region Public-Members

        /// <summary>
        /// Snapshot identifier.
        /// </summary>
        public string SnapshotId { get; set; } = String.Empty;

        /// <summary>
        /// The folder's identifier within the snapshot.
        /// </summary>
        public string NodeId { get; set; } = String.Empty;

        /// <summary>
        /// The folder's path as it was then; empty for the root folder.
        /// </summary>
        public string Path { get; set; } = String.Empty;

        /// <summary>
        /// Most entries of a page.
        /// </summary>
        public int MaxResults { get; set; } = 100;

        /// <summary>
        /// Token for the next page, or null after the last.
        /// </summary>
        public string? ContinuationToken { get; set; } = null;

        /// <summary>
        /// True when there are no more entries.
        /// </summary>
        public bool EndOfResults { get; set; } = true;

        /// <summary>
        /// The entries.
        /// </summary>
        public List<SnapshotFile> Objects
        {
            get
            {
                return _Objects;
            }
            set
            {
                _Objects = value ?? new List<SnapshotFile>();
            }
        }

        #endregion

        #region Private-Members

        private List<SnapshotFile> _Objects = new List<SnapshotFile>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SnapshotFileList()
        {
        }

        #endregion
    }
}
