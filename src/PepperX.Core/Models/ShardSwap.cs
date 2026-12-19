namespace PepperX.Core.Models
{
    using PepperX.Core.Enums;

    /// <summary>
    /// One shard that takes the place of another.
    /// </summary>
    public class ShardSwap
    {
        /// <summary>
        /// Index of the shard.
        /// </summary>
        public int ShardIndex { get; set; } = 0;

        /// <summary>
        /// Generation of the new shard.
        /// </summary>
        public int Generation { get; set; } = 1;

        /// <summary>
        /// Size of the body.
        /// </summary>
        public long SizeBytes { get; set; } = 0;

        /// <summary>
        /// SHA-256 of the body, hexadecimal.
        /// </summary>
        public string? BodySha256 { get; set; } = null;

        /// <summary>
        /// Generation of the shard that it replaces. Null when there was none with this index.
        /// </summary>
        public int? OldGeneration { get; set; } = null;

        /// <summary>
        /// State in which the old shard must still be.
        /// </summary>
        public ShardStateEnum OldState { get; set; } = ShardStateEnum.Durable;
    }
}
