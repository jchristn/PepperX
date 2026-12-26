namespace PepperX.Core.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;

    /// <summary>
    /// One operation on the SMB state of a file (internal). Which members count depends on the operation.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class FileSmbStateRequest
    {
        #region Public-Members

        /// <summary>
        /// The operation.
        /// </summary>
        public FileSmbStateOperationEnum Operation { get; set; } = FileSmbStateOperationEnum.Read;

        /// <summary>
        /// Container of the file.
        /// </summary>
        public string Container { get; set; } = String.Empty;

        /// <summary>
        /// Object ID of the file.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// The file inside a snapshot the operation is on, as <see cref="SnapshotTreeNode.StateNameOf(ulong)"/> names it; then <see cref="ObjectId"/> is 0. Such a file has state of its
        /// own, which never meets that of the live file. Null for a live file.
        /// </summary>
        public string? SnapshotFile { get; set; } = null;

        /// <summary>
        /// Version the decision was made on (<c>Replace</c>), or the one to wait past (<c>Wait</c>).
        /// </summary>
        public long Version { get; set; } = 0;

        /// <summary>
        /// Place of the change among the instance's changes of this file. Higher each time.
        /// </summary>
        public long Sequence { get; set; } = 0;

        /// <summary>
        /// All opens the instance has from now on.
        /// </summary>
        public List<FileSmbOpen>? Opens { get; set; } = null;

        /// <summary>
        /// All locks of those opens.
        /// </summary>
        public List<FileSmbLock>? Locks { get; set; } = null;

        /// <summary>
        /// The file is marked for deletion.
        /// </summary>
        public bool DeletePending { get; set; } = false;

        /// <summary>
        /// Who marked it, for the server that closes it last. At most 1024 characters.
        /// </summary>
        public string? DeleteBy { get; set; } = null;

        /// <summary>
        /// Longest wait, at most 30000.
        /// </summary>
        public int WaitMs { get; set; } = 0;

        /// <summary>
        /// The open whose oplock or lease to break.
        /// </summary>
        public string? TargetOpenId { get; set; } = null;

        /// <summary>
        /// The instance that has it.
        /// </summary>
        public string? TargetInstanceId { get; set; } = null;

        /// <summary>
        /// Caching to give up.
        /// </summary>
        public uint BreakCaching { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileSmbStateRequest()
        {
        }

        #endregion
    }
}
