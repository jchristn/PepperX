namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A request to restore some or all of a snapshot's current objects. Every field is optional; with no keys and no
    /// prefix, everything is restored.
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
