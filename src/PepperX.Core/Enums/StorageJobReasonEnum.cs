namespace PepperX.Core.Enums
{
    /// <summary>
    /// Why a storage job exists.
    /// </summary>
    public enum StorageJobReasonEnum
    {
        /// <summary>
        /// A storage node or volume is gone.
        /// </summary>
        StorageNodeDown,

        /// <summary>
        /// A write landed on fewer storage nodes than its policy asks for.
        /// </summary>
        DegradedWrite,

        /// <summary>
        /// A checksum failed.
        /// </summary>
        CorruptShard,

        /// <summary>
        /// A storage node does not have a shard that it should have.
        /// </summary>
        MissingShard,

        /// <summary>
        /// An operator asked for it.
        /// </summary>
        OperatorRequest,

        /// <summary>
        /// It was due.
        /// </summary>
        Schedule
    }
}
