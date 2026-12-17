namespace PepperX.Core.Models
{
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// The result of reclaiming one extent (D37).
    /// </summary>
    public class ExtentReclaimResult
    {
        #region Public-Members

        /// <summary>
        /// What happened.
        /// </summary>
        public ExtentReclaimOutcomeEnum Outcome { get; set; } = ExtentReclaimOutcomeEnum.Skipped;

        /// <summary>
        /// The row as it was locked, or null when it was gone.
        /// </summary>
        public Extent? Extent { get; set; } = null;

        /// <summary>
        /// Extents this reclaim released, already moved to <see cref="ExtentStateEnum.Deleting"/>: the current
        /// snapshot of a structured value that went away, or a retained extent whose last sharing row was this
        /// one. The caller reclaims them in turn. Never null.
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

        /// <summary>
        /// Retained snapshots of structured values that are gone: only backups need them, and no row shares their files any more.
        /// The caller marks the files, so that a rebuild from storage alone does not bring the values back.
        /// </summary>
        public List<Extent> ForBackupsOnly { get; } = new List<Extent>();

        #endregion

        #region Private-Members

        private List<Extent> _Released = new List<Extent>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty result.
        /// </summary>
        public ExtentReclaimResult()
        {
        }

        #endregion
    }
}
