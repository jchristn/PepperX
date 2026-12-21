namespace PepperX.Core.Requests
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// Roll a container back to one of its snapshots.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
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
