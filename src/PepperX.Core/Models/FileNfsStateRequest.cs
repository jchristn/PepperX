namespace PepperX.Core.Models
{
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;

    /// <summary>
    /// One operation on the NFS state (internal). Which members count depends on the operation.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class FileNfsStateRequest
    {
        #region Public-Members

        /// <summary>
        /// The operation.
        /// </summary>
        public FileNfsStateOperationEnum Operation { get; set; } = FileNfsStateOperationEnum.ReadGrace;

        /// <summary>
        /// Container of the file.
        /// </summary>
        public string? Container { get; set; } = null;

        /// <summary>
        /// Object ID of the file.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// The file inside a snapshot the operation is on, as <see cref="SnapshotTreeNode.StateNameOf(ulong, string)"/> names it; then <see cref="ObjectId"/> is 0. Such a file has state of its
        /// own, which never meets that of the live file. Null for a live file.
        /// </summary>
        public string? SnapshotFile { get; set; } = null;

        /// <summary>
        /// The client; it starts with the instance ID and "|".
        /// </summary>
        public string? ClientId { get; set; } = null;

        /// <summary>
        /// The client as it is known after a restart, 1 to 2048 characters.
        /// </summary>
        public string? Identity { get; set; } = null;

        /// <summary>
        /// Protocol of the client, for example nfs4.1.
        /// </summary>
        public string? ClientProtocol { get; set; } = null;

        /// <summary>
        /// When the client's lease ends, from now.
        /// </summary>
        public long? ExpiresInMs { get; set; } = null;

        /// <summary>
        /// The open; it starts with the instance ID and "|".
        /// </summary>
        public string? OpenId { get; set; } = null;

        /// <summary>
        /// Owner of the open.
        /// </summary>
        public string? OpenOwner { get; set; } = null;

        /// <summary>
        /// Share access: 1 read, 2 write, 3 both.
        /// </summary>
        public int Access { get; set; } = 0;

        /// <summary>
        /// Share deny: 0 none, 1 read, 2 write, 3 both.
        /// </summary>
        public int Deny { get; set; } = 0;

        /// <summary>
        /// Opens of this instance do not conflict; the caller checked them.
        /// </summary>
        public bool OtherInstancesOnly { get; set; } = false;

        /// <summary>
        /// Owner of a lock.
        /// </summary>
        public FileNfsLockOwner? LockOwner { get; set; } = null;

        /// <summary>
        /// NFSv4 lock owner recorded with the locks, so they can be reclaimed; null for NLM.
        /// </summary>
        public string? ReclaimKey { get; set; } = null;

        /// <summary>
        /// The range asked for (one), or all the owner holds (<c>SetLocks</c>).
        /// </summary>
        public List<FileStateRange>? Ranges { get; set; } = null;

        /// <summary>
        /// The bytes are written, not read (<c>ConflictsWithReclaim</c>).
        /// </summary>
        public bool Write { get; set; } = false;

        /// <summary>
        /// Place of the change among those of the same owner and file, or of the same open. Higher each time.
        /// </summary>
        public long Sequence { get; set; } = 0;

        /// <summary>
        /// The grace period the caller believes in (0: none); null when the change is allowed in any.
        /// </summary>
        public long? GraceGeneration { get; set; } = null;

        /// <summary>
        /// The client of a <see cref="FileNfsStateOperationEnum.SetMonitoredClient"/> or <see cref="FileNfsStateOperationEnum.RemoveMonitoredClient"/>.
        /// </summary>
        public FileNfsMonitoredClient? MonitoredClient { get; set; } = null;

        /// <summary>
        /// The notification of a <see cref="FileNfsStateOperationEnum.CompleteNotification"/>.
        /// </summary>
        public FileNfsClientNotification? Notification { get; set; } = null;

        /// <summary>
        /// For <see cref="FileNfsStateOperationEnum.ClaimNotifications"/>: whether the instance still sends what it claimed, which is then
        /// not given again.
        /// </summary>
        public bool Sending { get; set; } = false;

        /// <summary>
        /// The name to look for in a <see cref="FileNfsStateOperationEnum.ListMonitoredClients"/>, or null for every client.
        /// </summary>
        public string? MonitoredName { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileNfsStateRequest()
        {
        }

        #endregion
    }
}
