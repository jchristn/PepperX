namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A request to restore some or all of a snapshot's current objects. Name what to restore with <see cref="Keys"/>,
    /// <see cref="KeysBase64"/>, or <see cref="Prefix"/>, or set <see cref="All"/> to restore every object; the server
    /// refuses (400) a request that does neither. To make the container match the snapshot (deleting keys it does not
    /// hold), roll back instead.
    /// </summary>
    public class SnapshotRestoreRequest
    {
        #region Public-Members

        /// <summary>Keys to restore (at most 1000), or null.</summary>
        public List<string>? Keys { get; set; } = null;

        /// <summary>Keys to restore as base64 bytes, for keys that are not valid UTF-8, or null.</summary>
        public List<string>? KeysBase64 { get; set; } = null;

        /// <summary>Restore keys with this prefix, or null.</summary>
        public string? Prefix { get; set; } = null;

        /// <summary>True to restore every current object of the snapshot. Needed when none of <see cref="Keys"/>,
        /// <see cref="KeysBase64"/>, and <see cref="Prefix"/> is set; a restore that names nothing is refused (400).
        /// Restoring everything overwrites live keys (unless <see cref="Overwrite"/> is false) but, unlike a rollback,
        /// takes no safety snapshot and deletes nothing.</summary>
        public bool All { get; set; } = false;

        /// <summary>Container to restore into (created when missing), or null for the snapshot's own container.</summary>
        public string? TargetContainer { get; set; } = null;

        /// <summary>False to skip keys that exist.</summary>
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
