namespace PepperX.Core.Memory
{
    using PepperX.Core.DataTypes;

    /// <summary>
    /// One entry of a consumer group's pending entries list: delivered to a consumer and not yet acknowledged.
    /// </summary>
    public sealed class MemoryStreamPendingEntry
    {
        #region Public-Members

        /// <summary>
        /// Entry identifier.
        /// </summary>
        public StreamId Id { get; }

        /// <summary>
        /// Owning consumer.
        /// </summary>
        public ByteKey Consumer { get; set; }

        /// <summary>
        /// Last delivery time, Unix milliseconds.
        /// </summary>
        public long DeliveryTimeMs { get; set; }

        /// <summary>
        /// Delivery count.
        /// </summary>
        public long DeliveryCount { get; set; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a pending entry.
        /// </summary>
        /// <param name="id">Entry identifier.</param>
        /// <param name="consumer">Owning consumer.</param>
        /// <param name="deliveryTimeMs">Delivery time, Unix milliseconds.</param>
        public MemoryStreamPendingEntry(StreamId id, ByteKey consumer, long deliveryTimeMs)
        {
            Id = id;
            Consumer = consumer;
            DeliveryTimeMs = deliveryTimeMs;
            DeliveryCount = 1;
        }

        #endregion
    }
}
