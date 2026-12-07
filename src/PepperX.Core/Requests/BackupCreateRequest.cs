namespace PepperX.Core.Requests
{
    /// <summary>
    /// Request body to take a backup (D37). A backup copies no payloads: it references the extents the objects
    /// are made of at one point in time, and writes a metadata export.
    /// </summary>
    public class BackupCreateRequest
    {
        #region Public-Members

        /// <summary>
        /// Human-readable name, or null to use the backup identifier.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Name of the container to back up, or null for the whole node (every container).
        /// </summary>
        public string? Container { get; set; } = null;

        /// <summary>
        /// Days to keep this backup, or null for <c>Backups.RetentionDays</c>. <c>0</c> keeps it until deleted.
        /// </summary>
        public int? RetentionDays { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a request.
        /// </summary>
        public BackupCreateRequest()
        {
        }

        #endregion
    }
}
