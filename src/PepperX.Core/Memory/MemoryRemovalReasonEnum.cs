namespace PepperX.Core.Memory
{
    /// <summary>
    /// Why an entry left the Memory store.
    /// </summary>
    public enum MemoryRemovalReasonEnum
    {
        /// <summary>
        /// Deleted by a client or a service (tombstoned, replaced, or deleted outright).
        /// </summary>
        Deleted,

        /// <summary>
        /// Its expiry passed (lazy or active expiry).
        /// </summary>
        Expired,

        /// <summary>
        /// Evicted to stay under the memory limit.
        /// </summary>
        Evicted
    }
}
