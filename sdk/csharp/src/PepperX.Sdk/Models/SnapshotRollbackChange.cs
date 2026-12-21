namespace PepperX.Sdk.Models
{
    /// <summary>
    /// A key that a rollback would change (<see cref="SnapshotRollbackResult.Changes"/>).
    /// </summary>
    public class SnapshotRollbackChange
    {
        #region Public-Members

        /// <summary>Object key, or null when it is not valid UTF-8 (see <see cref="KeyBase64"/>).</summary>
        public string? Key { get; set; } = null;

        /// <summary>The key's bytes in base64 when it is not valid UTF-8, or null.</summary>
        public string? KeyBase64 { get; set; } = null;

        /// <summary><c>Restore</c> (the snapshot's value is written over the live one, or a missing key comes back) or
        /// <c>Delete</c> (the snapshot does not hold the key).</summary>
        public string Change { get; set; } = "Restore";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SnapshotRollbackChange()
        {
        }

        #endregion
    }
}
