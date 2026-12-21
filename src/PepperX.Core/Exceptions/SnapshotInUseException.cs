namespace PepperX.Core.Exceptions
{
    using PepperX.Core.Enums;

    /// <summary>
    /// A snapshot cannot be deleted because a rollback, a restore, or a clone on some node is reading it (409).
    /// </summary>
    public class SnapshotInUseException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="snapshot">Snapshot name or identifier.</param>
        public SnapshotInUseException(string snapshot)
            : base(ApiErrorEnum.Conflict, 409, "Snapshot '" + snapshot + "' is being rolled back to, restored from, or cloned; delete it when that finishes.")
        {
        }

        #endregion
    }
}
