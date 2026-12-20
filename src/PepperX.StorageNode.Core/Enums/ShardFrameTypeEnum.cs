namespace PepperX.StorageNode.Core.Enums
{
    /// <summary>
    /// Frames of the shard wire format.
    /// </summary>
    public enum ShardFrameTypeEnum
    {
        /// <summary>
        /// JSON description of the shard. The first frame.
        /// </summary>
        Head = 1,

        /// <summary>
        /// One chunk of the body.
        /// </summary>
        Data = 2,

        /// <summary>
        /// JSON with what is only known once the body is written: size, digest, and the extent header.
        /// </summary>
        Trailer = 3,

        /// <summary>
        /// The last frame. Without it the shard is incomplete.
        /// </summary>
        End = 4,

        /// <summary>
        /// JSON error, in place of the rest of a response.
        /// </summary>
        Error = 9
    }
}
