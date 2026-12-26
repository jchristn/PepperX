namespace PepperX.Core.Models
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// An instance of a server outside the cluster.
    /// </summary>
    public class FileStateInstance
    {
        #region Public-Members

        /// <summary>
        /// The instance.
        /// </summary>
        public string InstanceId { get; set; } = String.Empty;

        /// <summary>
        /// The protocol it serves.
        /// </summary>
        public FileStateProtocolEnum Protocol { get; set; } = FileStateProtocolEnum.Nfs;

        /// <summary>
        /// Send it in <c>x-pepperx-state-token</c> with every later request. Only in the answer to a registration; an earlier token stops working then.
        /// </summary>
        public string? Token { get; set; } = null;

        /// <summary>
        /// Renew within this many seconds, or the state is released (SMB) or held for reclaim (NFS).
        /// </summary>
        public int LeaseSeconds { get; set; } = 0;

        /// <summary>
        /// Length of a grace period.
        /// </summary>
        public int GraceSeconds { get; set; } = 0;

        /// <summary>
        /// The instance held NFS state from before, which its clients may now reclaim.
        /// </summary>
        public bool Restarted { get; set; } = false;

        /// <summary>
        /// The active grace period, or null.
        /// </summary>
        public FileStateGrace? Grace { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileStateInstance()
        {
        }

        #endregion
    }
}
