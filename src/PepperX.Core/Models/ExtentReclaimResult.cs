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
        /// Identifiers of retained extents that perhaps only backups still need. The caller passes them to
        /// <see cref="PepperX.Core.Database.Interfaces.IBackupMethods.MarkForBackupsOnlyAsync"/>.
        /// </summary>
        public List<string> ForBackupsOnly { get; } = new List<string>();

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
