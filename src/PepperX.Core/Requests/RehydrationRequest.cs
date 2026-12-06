namespace PepperX.Core.Requests
{
    using PepperX.Core.Enums;

    /// <summary>
    /// Request body to run a rehydration reconciling the metadata database with raw extent storage.
    /// </summary>
    public class RehydrationRequest
    {
        #region Public-Members

        /// <summary>
        /// Reconciliation mode. Default <see cref="RehydrationModeEnum.Verify"/> (report only).
        /// </summary>
        public RehydrationModeEnum Mode { get; set; } = RehydrationModeEnum.Verify;

        /// <summary>
        /// Restore this backup instead of reconciling (D37): the backup is registered from its export when the
        /// database has never seen it, then every object is restored into its original container. Null for a
        /// reconciliation. The response is then a backup restore result.
        /// </summary>
        public string? FromBackup { get; set; } = null;

        /// <summary>
        /// With <see cref="FromBackup"/>: delete every object in each restored container first, so it holds exactly
        /// the backup's objects. Default false.
        /// </summary>
        public bool ClearTarget { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a rehydration request.
        /// </summary>
        public RehydrationRequest()
        {
        }

        #endregion
    }
}
