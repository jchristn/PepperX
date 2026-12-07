namespace PepperX.Core.Enums
{
    /// <summary>
    /// Lifecycle state of a backup (D37).
    /// </summary>
    public enum BackupStateEnum
    {
        /// <summary>
        /// The backup is being taken: references are being recorded and snapshots written. Its progress is
        /// reported as it goes.
        /// </summary>
        Creating,

        /// <summary>
        /// The backup is complete and can be restored.
        /// </summary>
        Completed,

        /// <summary>
        /// The backup failed; its references were released. The record is kept so the failure can be read.
        /// </summary>
        Failed
    }
}
