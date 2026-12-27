namespace PepperX.Core.Nfs
{
    using System;
    using PepperX.Core.Enums;
    using PepperX.Core.FileState;

    /// <summary>
    /// Opens and locks of NFSv4 clients as the state store has them. A server keeps them in its memory too, so they are released through
    /// it (<see cref="OpenNFS.Server.OpenNfsServer.RevokeOpenAsync"/>); locks of NFSv3 clients (NLM) are in the store alone.
    /// </summary>
    public static class NfsV4Holds
    {
        #region Private-Members

        private const string _V40Client = "nfs4:";
        private const string _V41Client = "nfs41:";
        // The library puts the client's number before the owner in a lock owner's handle.
        private const int _OwnerSkip = 8;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a client's state is in the server's memory too, and not only in the store.
        /// </summary>
        /// <param name="hold">What the client holds.</param>
        /// <returns>True for the opens and locks of NFSv4 clients.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="hold"/> is null.</exception>
        public static bool IsInMemory(FileHoldRecord hold)
        {
            ArgumentNullException.ThrowIfNull(hold);
            if (hold.Protocol != FileStateProtocolEnum.Nfs) return false;
            return hold.Kind == FileHoldKindEnum.Open || IsV4Client(hold.ClientKey);
        }

        /// <summary>
        /// The name the library gives an NFSv4 lock owner inside its client.
        /// </summary>
        /// <param name="ownerHandle">Owner handle of a lock.</param>
        /// <returns>The name.</returns>
        public static string OwnerOf(ReadOnlyMemory<byte> ownerHandle)
        {
            return Convert.ToHexString(ownerHandle.Length > _OwnerSkip ? ownerHandle.Slice(_OwnerSkip).Span : ownerHandle.Span);
        }

        #endregion

        #region Private-Methods

        private static bool IsV4Client(string clientKey)
        {
            string name = clientKey.Substring(clientKey.LastIndexOf('|') + 1);
            return name.StartsWith(_V40Client, StringComparison.Ordinal) || name.StartsWith(_V41Client, StringComparison.Ordinal);
        }

        #endregion
    }
}
