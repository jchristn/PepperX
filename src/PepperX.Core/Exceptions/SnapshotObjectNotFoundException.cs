namespace PepperX.Core.Exceptions
{
    /// <summary>
    /// A snapshot does not hold the key (or the version), or the object had expired by the time of the read (404
    /// <c>NotFound</c>). The message names the snapshot, so it does not read as the live container.
    /// </summary>
    public class SnapshotObjectNotFoundException : ObjectNotFoundException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="snapshotName">Snapshot name.</param>
        /// <param name="containerName">Container the snapshot was taken of.</param>
        /// <param name="key">Key, as displayed.</param>
        /// <param name="versionId">Version ID, or null for the current object.</param>
        public SnapshotObjectNotFoundException(string snapshotName, string containerName, string key, string? versionId)
            : base(versionId == null
                ? "Snapshot '" + snapshotName + "' of container '" + containerName + "' does not hold key '" + key + "' (or it has expired)."
                : "Snapshot '" + snapshotName + "' of container '" + containerName + "' does not hold version '" + versionId + "' of key '" + key + "'.")
        {
        }

        #endregion
    }
}
