namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using OpenNFS.Server.State;

    /// <summary>
    /// An NFSv4 client of this Warden, and the tenants in whose containers it has opened or locked something. The nodes have one
    /// client record for each of them, so no state of one tenant is ever under a record of another's.
    /// </summary>
    internal sealed class NfsStateClientEntry
    {
        /// <summary>
        /// One change of the client's records at a time.
        /// </summary>
        public SemaphoreSlim Gate { get; } = new SemaphoreSlim(1, 1);

        /// <summary>
        /// The client as OpenNFS has it, with its lease.
        /// </summary>
        public NfsStateClient Client { get; set; }

        /// <summary>
        /// Tenants the nodes have a record for. Changed with <see cref="Gate"/> held.
        /// </summary>
        public HashSet<string> Tenants { get; } = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>
        /// Whether OpenNFS removed the client; its records are removed as soon as a node answers.
        /// </summary>
        public bool Removed { get; set; } = false;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="client">Client.</param>
        public NfsStateClientEntry(NfsStateClient client)
        {
            Client = client ?? throw new ArgumentNullException(nameof(client));
        }
    }
}
