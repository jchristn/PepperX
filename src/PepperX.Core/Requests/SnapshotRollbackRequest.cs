namespace PepperX.Core.Requests
{
    /// <summary>
    /// Roll a container back to one of its snapshots.
    /// </summary>
    public class SnapshotRollbackRequest
    {
        #region Public-Members

        /// <summary>
        /// Take a safety snapshot of the container first, so the rollback can be undone by rolling back to it. Default true.
        /// </summary>
        public bool PreserveCurrent { get; set; } = true;

        /// <summary>
        /// Name of the safety snapshot, or null for <c>pre-rollback-yyyyMMdd-HHmmss-fff</c> (UTC).
        /// </summary>
        public string? SafetySnapshotName { get; set; } = null;

        /// <summary>
        /// Change nothing and take no safety snapshot; answer what a rollback now would do, with the keys it would change.
        /// Default false.
        /// </summary>
        public bool DryRun { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SnapshotRollbackRequest()
        {
        }

        #endregion
    }
}
