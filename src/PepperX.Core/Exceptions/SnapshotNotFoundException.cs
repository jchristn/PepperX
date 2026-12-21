namespace PepperX.Core.Exceptions
{
    using PepperX.Core.Enums;

    /// <summary>
    /// No snapshot of the container has the name or identifier (404 <c>SnapshotNotFound</c>).
    /// </summary>
    public class SnapshotNotFoundException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="snapshot">Snapshot name or identifier.</param>
        public SnapshotNotFoundException(string containerName, string snapshot)
            : base(ApiErrorEnum.SnapshotNotFound, 404, "Container '" + containerName + "' has no snapshot named '" + snapshot + "'. List its snapshots with GET /v1.0/containers/" + containerName + "/snapshots.")
        {
        }

        #endregion
    }
}
