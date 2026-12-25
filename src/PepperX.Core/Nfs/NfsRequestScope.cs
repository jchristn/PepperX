namespace PepperX.Core.Nfs
{
    /// <summary>
    /// What one NFS request moved, for analytics.
    /// </summary>
    internal sealed class NfsRequestScope
    {
        #region Internal-Members

        /// <summary>
        /// Bytes the client sent.
        /// </summary>
        internal long BytesIn { get; set; } = 0;

        /// <summary>
        /// Bytes returned.
        /// </summary>
        internal long BytesOut { get; set; } = 0;

        /// <summary>
        /// Container name, or null.
        /// </summary>
        internal string? Container { get; set; } = null;

        #endregion
    }
}
