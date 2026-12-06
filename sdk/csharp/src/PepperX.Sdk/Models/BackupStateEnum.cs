namespace PepperX.Sdk.Models
{
    /// <summary>
    /// The state of a <see cref="Backup"/>.
    /// </summary>
    public enum BackupStateEnum
    {
        /// <summary>The backup is being taken.</summary>
        Creating,

        /// <summary>The backup completed and can be restored.</summary>
        Completed,

        /// <summary>The backup failed; see <see cref="Backup.Error"/>.</summary>
        Failed
    }
}
