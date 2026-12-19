namespace PepperX.StorageNode.Core.Enums
{
    /// <summary>
    /// Result of checking one shard.
    /// </summary>
    public enum ShardVerifyOutcomeEnum
    {
        /// <summary>
        /// Every checksum matches.
        /// </summary>
        Valid,

        /// <summary>
        /// A checksum does not match, or the file is incomplete.
        /// </summary>
        Corrupt,

        /// <summary>
        /// The storage node has no such shard.
        /// </summary>
        Missing,

        /// <summary>
        /// The file could not be read.
        /// </summary>
        Unreadable
    }
}
