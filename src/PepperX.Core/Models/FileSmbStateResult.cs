namespace PepperX.Core.Models
{
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// Answer to an operation on the SMB state of a file.
    /// </summary>
    public class FileSmbStateResult
    {
        #region Public-Members

        /// <summary>
        /// The outcome.
        /// </summary>
        public FileSmbStateOutcomeEnum Outcome { get; set; } = FileSmbStateOutcomeEnum.Done;

        /// <summary>
        /// Version of the state.
        /// </summary>
        public long Version { get; set; } = 0;

        /// <summary>
        /// All SMB opens of the file, on any server.
        /// </summary>
        public List<FileSmbOpen> Opens { get; set; } = new List<FileSmbOpen>();

        /// <summary>
        /// All locks on the file, NFS locks included.
        /// </summary>
        public List<FileSmbLock> Locks { get; set; } = new List<FileSmbLock>();

        /// <summary>
        /// The file is marked for deletion.
        /// </summary>
        public bool DeletePending { get; set; } = false;

        /// <summary>
        /// Who marked it, when a server outside the cluster did.
        /// </summary>
        public string? DeleteBy { get; set; } = null;

        /// <summary>
        /// Outcome of a break.
        /// </summary>
        public int BreakOutcome { get; set; } = 0;

        /// <summary>
        /// Caching the open keeps after a break.
        /// </summary>
        public uint RemainingCaching { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileSmbStateResult()
        {
        }

        #endregion
    }
}
