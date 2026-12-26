namespace PepperX.Core.Enums
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// What a server outside the cluster asks of the NFS state (<c>POST /v1.0/fs/state/instances/{id}/nfs</c>, internal).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum FileNfsStateOperationEnum
    {
        /// <summary>
        /// Register or renew a client.
        /// </summary>
        SetClient,

        /// <summary>
        /// Remove a client and what it holds.
        /// </summary>
        RemoveClient,

        /// <summary>
        /// Whether an open would be allowed.
        /// </summary>
        CheckOpen,

        /// <summary>
        /// Record an open.
        /// </summary>
        AddOpen,

        /// <summary>
        /// Change the share modes of an open.
        /// </summary>
        SetOpen,

        /// <summary>
        /// Remove an open.
        /// </summary>
        RemoveOpen,

        /// <summary>
        /// Whether a lock would be granted.
        /// </summary>
        TestLock,

        /// <summary>
        /// Take a lock.
        /// </summary>
        AcquireLock,

        /// <summary>
        /// Set all the ranges an owner holds on a file; none releases them.
        /// </summary>
        SetLocks,

        /// <summary>
        /// Read the grace period.
        /// </summary>
        ReadGrace,

        /// <summary>
        /// End a grace period.
        /// </summary>
        EndGrace,

        /// <summary>
        /// Whether a client may reclaim an open.
        /// </summary>
        CanReclaimOpen,

        /// <summary>
        /// Whether a client may reclaim the locks of an owner.
        /// </summary>
        CanReclaimLock,

        /// <summary>
        /// Whether bytes conflict with what another client may still reclaim.
        /// </summary>
        ConflictsWithReclaim,

        /// <summary>
        /// A client reclaimed all it wants.
        /// </summary>
        CompleteReclaim
    }
}
