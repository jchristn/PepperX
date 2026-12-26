namespace PepperX.Core.FileState
{
    /// <summary>
    /// An NFS open <see cref="MemoryNfsStateStore"/> keeps beside the library's store. Immutable.
    /// </summary>
    internal sealed class MemoryNfsOpen
    {
        #region Internal-Members

        /// <summary>
        /// The object, as <see cref="FileStateSql.SmbMatch"/> names it.
        /// </summary>
        internal string Match { get; }

        /// <summary>
        /// The client.
        /// </summary>
        internal string ClientKey { get; }

        /// <summary>
        /// The server instance.
        /// </summary>
        internal string InstanceId { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="match">The object.</param>
        /// <param name="clientKey">The client.</param>
        /// <param name="instanceId">The server instance.</param>
        internal MemoryNfsOpen(string match, string clientKey, string instanceId)
        {
            Match = match;
            ClientKey = clientKey;
            InstanceId = instanceId;
        }

        #endregion
    }
}
