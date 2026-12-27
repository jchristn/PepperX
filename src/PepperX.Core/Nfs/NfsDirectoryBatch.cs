namespace PepperX.Core.Nfs
{
    using System.Collections.Generic;

    /// <summary>
    /// One batch of a folder's entries read for an NFS READDIR.
    /// </summary>
    internal sealed class NfsDirectoryBatch
    {
        #region Internal-Members

        /// <summary>
        /// Entries in listing order.
        /// </summary>
        internal List<NfsObjectRecord> Entries { get; } = new List<NfsObjectRecord>();

        /// <summary>
        /// True when more entries follow the last one.
        /// </summary>
        internal bool More { get; set; } = false;

        #endregion
    }
}
