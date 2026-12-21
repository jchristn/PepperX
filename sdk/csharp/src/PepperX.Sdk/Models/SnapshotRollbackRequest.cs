namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// A request to roll a container back to a snapshot.
    /// </summary>
    public class SnapshotRollbackRequest
    {
        #region Public-Members

        /// <summary>Take a safety snapshot of the container first, so the rollback can be undone.</summary>
        public bool PreserveCurrent { get; set; } = true;

        /// <summary>Name of the safety snapshot, or null for a generated one.</summary>
        public string? SafetySnapshotName { get; set; } = null;

        /// <summary>Change nothing and take no safety snapshot; answer what a rollback now would do, with the keys it would
        /// change.</summary>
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
