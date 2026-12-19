namespace PepperX.Core.Models
{
    using PepperX.Core.Enums;

    /// <summary>
    /// What became of one shard that was written.
    /// </summary>
    public class ShardResult
    {
        /// <summary>
        /// Index of the shard.
        /// </summary>
        public int ShardIndex { get; set; } = 0;

        /// <summary>
        /// Generation.
        /// </summary>
        public int Generation { get; set; } = 1;

        /// <summary>
        /// Durable, Missing when it did not land, or Deleting when another storage node took its place.
        /// </summary>
        public ShardStateEnum State { get; set; } = ShardStateEnum.Durable;

        /// <summary>
        /// Size of the body.
        /// </summary>
        public long SizeBytes { get; set; } = 0;

        /// <summary>
        /// SHA-256 of the body, hexadecimal.
        /// </summary>
        public string? BodySha256 { get; set; } = null;
    }
}
