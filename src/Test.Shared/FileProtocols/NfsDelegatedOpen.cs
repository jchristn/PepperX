namespace Test.Shared.FileProtocols
{
    using System;
    using OpenNFS.Protocol.V41.Generated;

    /// <summary>
    /// An open of <see cref="NfsDelegationClient"/>.
    /// </summary>
    public sealed class NfsDelegatedOpen
    {
        /// <summary>
        /// The server's answer.
        /// </summary>
        public nfsstat4 Status { get; set; } = nfsstat4.NFS4_OK;

        /// <summary>
        /// State of the open.
        /// </summary>
        public stateid4 State { get; set; } = new stateid4();

        /// <summary>
        /// File handle.
        /// </summary>
        public byte[] File { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// State of the delegation; null when none was granted.
        /// </summary>
        public stateid4? Delegation { get; set; } = null;

        /// <summary>
        /// The delegation is a write delegation.
        /// </summary>
        public bool IsWrite { get; set; } = false;

        /// <summary>
        /// The server wants the delegation back at once.
        /// </summary>
        public bool RecallAtOnce { get; set; } = false;
    }
}
