namespace PepperX.Core.Enums
{
    /// <summary>
    /// The three Redis pub/sub namespaces: plain channels, glob patterns over plain channels, and shard channels.
    /// </summary>
    public enum PubSubKindEnum
    {
        /// <summary>
        /// A plain channel (<c>SUBSCRIBE</c>, <c>PUBLISH</c>).
        /// </summary>
        Channel,

        /// <summary>
        /// A glob pattern over plain channels (<c>PSUBSCRIBE</c>).
        /// </summary>
        Pattern,

        /// <summary>
        /// A shard channel (<c>SSUBSCRIBE</c>, <c>SPUBLISH</c>), a separate namespace from plain channels.
        /// </summary>
        Shard
    }
}
