namespace PepperX.Sdk.Models
{
    /// <summary>
    /// A request to take a backup. Every field is optional.
    /// </summary>
    public class BackupCreateRequest
    {
        #region Public-Members

        /// <summary>Backup name, or null for a generated one.</summary>
        public string? Name { get; set; } = null;

        /// <summary>Container to back up, or null to back up the whole node.</summary>
        public string? Container { get; set; } = null;

        /// <summary>Days to keep the backup, or null to keep it until deleted.</summary>
        public int? RetentionDays { get; set; } = null;

        /// <summary>Also keep the noncurrent versions and delete markers of versioned containers; by default only
        /// current objects are backed up.</summary>
        public bool IncludeVersions { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a request for a whole-node backup.
        /// </summary>
        public BackupCreateRequest()
        {
        }

        #endregion
    }
}
