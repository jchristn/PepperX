namespace PepperX.Sdk.Models
{
    /// <summary>
    /// A request to restore a backup. Every field is optional.
    /// </summary>
    public class BackupRestoreRequest
    {
        #region Public-Members

        /// <summary>Container to restore into (created when missing), or null to restore into the original
        /// containers.</summary>
        public string? TargetContainer { get; set; } = null;

        /// <summary>For a whole-node backup, restore only this container, or null for all.</summary>
        public string? SourceContainer { get; set; } = null;

        /// <summary>When true, delete the target's existing objects first.</summary>
        public bool ClearTarget { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a request that restores into the original containers.
        /// </summary>
        public BackupRestoreRequest()
        {
        }

        #endregion
    }
}
