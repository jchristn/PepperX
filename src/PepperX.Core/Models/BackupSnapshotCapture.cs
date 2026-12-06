namespace PepperX.Core.Models
{
    using System;
    using PepperX.Core.Storage;

    /// <summary>
    /// A structured-value snapshot written while a backup was taken: the new snapshot extent's identifier, the live
    /// value it was read from (and at which version), and the written file.
    /// </summary>
    public class BackupSnapshotCapture
    {
        #region Public-Members

        /// <summary>
        /// Identifier of the new snapshot extent (its intent row was recorded before the file was written).
        /// </summary>
        public string SnapshotExtentId { get; set; } = String.Empty;

        /// <summary>
        /// Identifier of the live structured value.
        /// </summary>
        public string LiveExtentId { get; set; } = String.Empty;

        /// <summary>
        /// The live value's version when it was read.
        /// </summary>
        public long Version { get; set; } = 0;

        /// <summary>
        /// The written file.
        /// </summary>
        public ExtentWriteResult? Written { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty capture.
        /// </summary>
        public BackupSnapshotCapture()
        {
        }

        #endregion
    }
}
