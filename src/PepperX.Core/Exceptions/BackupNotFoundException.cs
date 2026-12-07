namespace PepperX.Core.Exceptions
{
    using PepperX.Core.Enums;

    /// <summary>
    /// Thrown when a referenced backup does not exist (neither its record nor its export). Maps to HTTP 404.
    /// </summary>
    public class BackupNotFoundException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception for a backup identifier.
        /// </summary>
        /// <param name="backupId">Backup identifier that was not found.</param>
        public BackupNotFoundException(string backupId)
            : base(ApiErrorEnum.NotFound, 404, "Backup '" + backupId + "' was not found.")
        {
        }

        #endregion
    }
}
