namespace PepperX.Core.Models
{
    using System.Collections.Generic;

    /// <summary>
    /// What became of several extents that were reclaimed together.
    /// </summary>
    public sealed class ExtentReclaimBatch
    {
        #region Public-Members

        /// <summary>
        /// The extents whose rows and files are gone.
        /// </summary>
        public List<Extent> Destroyed { get; } = new List<Extent>();

        /// <summary>
        /// Identifiers of those left as they were because they have to be reclaimed one at a time: something references them, or they
        /// share another extent's file. Extents that another session holds are not among them.
        /// </summary>
        public List<string> Declined { get; } = new List<string>();

        /// <summary>
        /// Snapshots of destroyed values, now in state Deleting, to be reclaimed in turn.
        /// </summary>
        public List<Extent> Released { get; } = new List<Extent>();

        /// <summary>
        /// Identifiers of retained extents that perhaps only backups still need. The caller passes them to
        /// <see cref="PepperX.Core.Database.Interfaces.IBackupMethods.MarkForBackupsOnlyAsync"/>.
        /// </summary>
        public List<string> ForBackupsOnly { get; } = new List<string>();

        #endregion
    }
}
