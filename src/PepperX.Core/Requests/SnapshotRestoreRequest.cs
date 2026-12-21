namespace PepperX.Core.Requests
{
    using System.Collections.Generic;

    /// <summary>
    /// Copy selected keys from a snapshot into the live container or another container. Name the keys with
    /// <see cref="Keys"/>, <see cref="KeysBase64"/>, or <see cref="Prefix"/> (at least one).
    /// </summary>
    public class SnapshotRestoreRequest
    {
        #region Public-Members

        /// <summary>
        /// Keys to restore, as UTF-8 text, at most 1000.
        /// </summary>
        public List<string>? Keys { get; set; } = null;

        /// <summary>
        /// Keys to restore, base64-encoded (for keys that are not UTF-8), at most 1000.
        /// </summary>
        public List<string>? KeysBase64 { get; set; } = null;

        /// <summary>
        /// Restore every key that starts with this prefix. An empty string restores every key.
        /// </summary>
        public string? Prefix { get; set; } = null;

        /// <summary>
        /// Restore every object of the snapshot. Default false: a request names <see cref="Keys"/>,
        /// <see cref="KeysBase64"/>, or <see cref="Prefix"/>, or sets this, so that an empty body restores nothing by
        /// accident.
        /// </summary>
        public bool All { get; set; } = false;

        /// <summary>
        /// Container to restore into, created when missing; null restores into the snapshot's own container.
        /// </summary>
        public string? TargetContainer { get; set; } = null;

        /// <summary>
        /// Replace keys that exist in the target. Default true; false leaves them and counts them as skipped.
        /// </summary>
        public bool Overwrite { get; set; } = true;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SnapshotRestoreRequest()
        {
        }

        #endregion
    }
}
