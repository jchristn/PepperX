namespace PepperX.Core.Models
{
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// Answer to an operation on the NFS state.
    /// </summary>
    public class FileNfsStateResult
    {
        #region Public-Members

        /// <summary>
        /// The outcome.
        /// </summary>
        public FileNfsStateOutcomeEnum Outcome { get; set; } = FileNfsStateOutcomeEnum.Done;

        /// <summary>
        /// Answer to a question, or whether a change had an effect.
        /// </summary>
        public bool Value { get; set; } = false;

        /// <summary>
        /// Clients that may still reclaim (<c>CompleteReclaim</c>).
        /// </summary>
        public int Remaining { get; set; } = 0;

        /// <summary>
        /// Who holds a conflicting lock.
        /// </summary>
        public FileNfsLockOwner? Holder { get; set; } = null;

        /// <summary>
        /// The conflicting range.
        /// </summary>
        public FileStateRange? Held { get; set; } = null;

        /// <summary>
        /// A delegation is in the way, and was asked back.
        /// </summary>
        public bool Delegated { get; set; } = false;

        /// <summary>
        /// The active grace period (<c>ReadGrace</c>, and outcome <c>Grace</c>).
        /// </summary>
        public FileStateGrace? Grace { get; set; } = null;

        /// <summary>
        /// The clients asked for, or null.
        /// </summary>
        public List<FileNfsMonitoredClient>? MonitoredClients { get; set; } = null;

        /// <summary>
        /// The notifications asked for, or null.
        /// </summary>
        public List<FileNfsClientNotification>? Notifications { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileNfsStateResult()
        {
        }

        #endregion
    }
}
