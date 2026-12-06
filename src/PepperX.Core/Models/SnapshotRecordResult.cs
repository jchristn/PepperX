namespace PepperX.Core.Models
{
    using System.Collections.Generic;

    /// <summary>
    /// The result of recording a written structured-value snapshot (one extent row per snapshot, D37).
    /// </summary>
    public class SnapshotRecordResult
    {
        #region Public-Members

        /// <summary>
        /// True when the snapshot became the value's current snapshot (the value had not changed since it was
        /// read); false when it was settled as retained (a backup took it) or released.
        /// </summary>
        public bool Current { get; set; } = false;

        /// <summary>
        /// Extents released by this record, already in the Deleting state: the snapshots the new one superseded,
        /// or the new snapshot itself when nothing needs it. The caller reclaims them. Never null.
        /// </summary>
        public List<Extent> Released
        {
            get
            {
                return _Released;
            }
            set
            {
                _Released = value ?? new List<Extent>();
            }
        }

        #endregion

        #region Private-Members

        private List<Extent> _Released = new List<Extent>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty result.
        /// </summary>
        public SnapshotRecordResult()
        {
        }

        #endregion
    }
}
