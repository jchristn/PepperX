namespace PepperX.Core.Models
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// An administrator's order to a server instance to let go of what one of its clients holds. The instance carries it out, so that
    /// its own memory lets go as well.
    /// </summary>
    public class FileHoldOrder
    {
        #region Public-Members

        /// <summary>
        /// Order number.
        /// </summary>
        public long OrderId { get; set; } = 0;

        /// <summary>
        /// The instance that serves the client.
        /// </summary>
        public string InstanceId { get; set; } = String.Empty;

        /// <summary>
        /// Protocol.
        /// </summary>
        public FileStateProtocolEnum Protocol { get; set; } = FileStateProtocolEnum.Nfs;

        /// <summary>
        /// <see cref="FileHold.Id"/>.
        /// </summary>
        public string HoldId { get; set; } = String.Empty;

        /// <summary>
        /// Open or Lock.
        /// </summary>
        public FileHoldKindEnum Kind { get; set; } = FileHoldKindEnum.Open;

        /// <summary>
        /// The client as the state routes name it.
        /// </summary>
        public string ClientId { get; set; } = String.Empty;

        /// <summary>
        /// The open as the state routes name it; for an SMB lock the open it was taken through. Null for an NFS lock.
        /// </summary>
        public string? OpenId { get; set; } = null;

        /// <summary>
        /// The owner of an NFS lock; null otherwise.
        /// </summary>
        public FileNfsLockOwner? LockOwner { get; set; } = null;

        /// <summary>
        /// Container name.
        /// </summary>
        public string? Container { get; set; } = null;

        /// <summary>
        /// Object ID; 0 for a file in a snapshot.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// Whether the instance answered, and with what: null while it has not.
        /// </summary>
        public bool? Released { get; set; } = null;

        /// <summary>
        /// Why it was not released.
        /// </summary>
        public string? Message { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileHoldOrder()
        {
        }

        #endregion
    }
}
