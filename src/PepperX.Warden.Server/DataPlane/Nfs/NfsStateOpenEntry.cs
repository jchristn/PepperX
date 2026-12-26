namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using System.Threading;

    /// <summary>
    /// An NFSv4 open of a client of this Warden.
    /// </summary>
    internal sealed class NfsStateOpenEntry
    {
        /// <summary>
        /// One change at a time, so they reach the nodes in order.
        /// </summary>
        public SemaphoreSlim Gate { get; } = new SemaphoreSlim(1, 1);

        /// <summary>
        /// OpenNFS's key.
        /// </summary>
        public string Key { get; }

        /// <summary>
        /// OpenNFS's key of the client.
        /// </summary>
        public string ClientKey { get; }

        /// <summary>
        /// Access bits.
        /// </summary>
        public uint Access { get; set; }

        /// <summary>
        /// Deny bits.
        /// </summary>
        public uint Deny { get; set; }

        /// <summary>
        /// Whether the client still has the open.
        /// </summary>
        public bool Held { get; set; } = false;

        /// <summary>
        /// Whether the nodes may have something else than this.
        /// </summary>
        public bool Unsettled { get; set; } = false;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="key">OpenNFS's key.</param>
        /// <param name="clientKey">OpenNFS's key of the client.</param>
        /// <param name="access">Access bits.</param>
        /// <param name="deny">Deny bits.</param>
        public NfsStateOpenEntry(string key, string clientKey, uint access, uint deny)
        {
            Key = key ?? throw new ArgumentNullException(nameof(key));
            ClientKey = clientKey ?? throw new ArgumentNullException(nameof(clientKey));
            Access = access;
            Deny = deny;
        }
    }
}
