namespace PepperX.Core.Requests
{
    using PepperX.Core.Enums;

    /// <summary>
    /// Request body to restore a backup (D37). Restored objects reference the backup's extents; no payload is copied.
    /// </summary>
    public class BackupRestoreRequest
    {
        #region Public-Members

        /// <summary>
        /// Container to restore into, created when it does not exist. Null restores each object into the container
        /// it came from (recreated with its settings when it was deleted). A whole-node backup that holds more than
        /// one container can be restored into a target only with <see cref="SourceContainer"/> naming one of them.
        /// </summary>
        public string? TargetContainer { get; set; } = null;

        /// <summary>
        /// For a whole-node backup, restore only the objects of this container (by its name at backup time). Null
        /// restores every container.
        /// </summary>
        public string? SourceContainer { get; set; } = null;

        /// <summary>
        /// Delete every object in each target container before restoring, so the container holds exactly the
        /// backup's objects. Default false: objects in the backup replace live objects with the same key and other
        /// objects are left alone.
        /// </summary>
        public bool ClearTarget { get; set; } = false;

        /// <summary>
        /// What happens with the function libraries of a whole-node backup. They are restored only when neither
        /// <see cref="SourceContainer"/> nor <see cref="TargetContainer"/> is set. Default: <c>Append</c>.
        /// </summary>
        public FunctionRestoreModeEnum Functions { get; set; } = FunctionRestoreModeEnum.Append;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a request.
        /// </summary>
        public BackupRestoreRequest()
        {
        }

        #endregion
    }
}
