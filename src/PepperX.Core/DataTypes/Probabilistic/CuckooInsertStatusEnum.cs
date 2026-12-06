namespace PepperX.Core.DataTypes.Probabilistic
{
    /// <summary>
    /// Outcome of a Cuckoo insert (RedisBloom's <c>CuckooInsertStatus</c>, same numeric values).
    /// </summary>
    public enum CuckooInsertStatusEnum
    {
        /// <summary>
        /// The fingerprint was stored.
        /// </summary>
        Inserted = 1,

        /// <summary>
        /// <c>ADDNX</c>/<c>INSERTNX</c>: the item may already exist; nothing stored.
        /// </summary>
        Exists = 0,

        /// <summary>
        /// No room and the filter may not grow.
        /// </summary>
        NoSpace = -1,

        /// <summary>
        /// A new sub-filter could not be allocated.
        /// </summary>
        MemAllocFailed = -2
    }
}
