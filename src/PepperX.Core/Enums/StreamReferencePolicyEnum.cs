namespace PepperX.Core.Enums
{
    /// <summary>
    /// What happens to consumer-group references when entries are deleted or trimmed (Redis 8.2 <c>KEEPREF</c>,
    /// <c>DELREF</c>, <c>ACKED</c>).
    /// </summary>
    public enum StreamReferencePolicyEnum
    {
        /// <summary>
        /// <c>KEEPREF</c> (the default): delete the entries and keep pending-entry references to them.
        /// </summary>
        KeepRef,

        /// <summary>
        /// <c>DELREF</c>: delete the entries and every pending-entry reference to them.
        /// </summary>
        DelRef,

        /// <summary>
        /// <c>ACKED</c>: delete only entries that every consumer group has acknowledged.
        /// </summary>
        Acked
    }
}
