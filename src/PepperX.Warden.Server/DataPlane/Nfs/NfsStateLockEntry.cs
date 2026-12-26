namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using OpenNFS.Server;
    using OpenNFS.Server.State;

    /// <summary>
    /// The byte-range locks one lock owner of a client of this Warden holds on one file, as the nodes last confirmed them, less
    /// what was unlocked since. Its members are changed with <see cref="Gate"/> held.
    /// </summary>
    internal sealed class NfsStateLockEntry
    {
        /// <summary>
        /// Key in the store.
        /// </summary>
        public string Key { get; }

        /// <summary>
        /// One change at a time, so they reach the nodes in order.
        /// </summary>
        public SemaphoreSlim Gate { get; } = new SemaphoreSlim(1, 1);

        /// <summary>
        /// File.
        /// </summary>
        public NfsStateFile File { get; }

        /// <summary>
        /// Lock owner.
        /// </summary>
        public NfsLockOwner Owner { get; }

        /// <summary>
        /// OpenNFS's key of the client.
        /// </summary>
        public string ClientKey { get; }

        /// <summary>
        /// The client's ID on the nodes, without the instance.
        /// </summary>
        public string NodeClient { get; }

        /// <summary>
        /// The client's identity on the nodes.
        /// </summary>
        public string Identity { get; }

        /// <summary>
        /// The owner's key among reclaimable locks, or null for NLM.
        /// </summary>
        public string? ReclaimKey { get; }

        /// <summary>
        /// The caller an NLM lock was first taken by, or null for NFSv4.
        /// </summary>
        public NfsCallerContext? Caller { get; set; } = null;

        /// <summary>
        /// The key of the principal an NLM lock belongs to, or null for NFSv4.
        /// </summary>
        public string? PrincipalKey { get; }

        /// <summary>
        /// Held ranges.
        /// </summary>
        public List<NfsStateLock> Ranges { get; set; } = new List<NfsStateLock>();

        /// <summary>
        /// Whether the nodes may have something else than this. Nothing new is locked until the two agree.
        /// </summary>
        public bool Unsettled { get; set; } = false;

        /// <summary>
        /// Calls using the entry. Guarded by the store's lock.
        /// </summary>
        public int Users { get; set; } = 0;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="key">Key in the store.</param>
        /// <param name="file">File.</param>
        /// <param name="owner">Lock owner.</param>
        /// <param name="clientKey">OpenNFS's key of the client.</param>
        /// <param name="nodeClient">The client's ID on the nodes, without the instance.</param>
        /// <param name="identity">The client's identity on the nodes.</param>
        /// <param name="reclaimKey">The owner's key among reclaimable locks, or null for NLM.</param>
        /// <param name="principalKey">The key of the principal of an NLM lock, or null for NFSv4.</param>
        public NfsStateLockEntry(string key, NfsStateFile file, NfsLockOwner owner, string clientKey, string nodeClient, string identity, string? reclaimKey, string? principalKey)
        {
            Key = key ?? throw new ArgumentNullException(nameof(key));
            File = file ?? throw new ArgumentNullException(nameof(file));
            Owner = owner ?? throw new ArgumentNullException(nameof(owner));
            ClientKey = clientKey;
            NodeClient = nodeClient;
            Identity = identity;
            ReclaimKey = reclaimKey;
            PrincipalKey = principalKey;
        }
    }
}
