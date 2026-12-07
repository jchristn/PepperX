namespace PepperX.Core.DataTypes.Envelopes
{
    using System;

    /// <summary>
    /// One entry of a consumer group's pending entries list. Kept in snapshots so rehydration restores the
    /// list; the JSON envelope does not carry it.
    /// </summary>
    public sealed class StreamPendingEntry
    {
        /// <summary>
        /// Entry id.
        /// </summary>
        public StreamId Id { get; set; } = StreamId.Min;

        /// <summary>
        /// Owning consumer name.
        /// </summary>
        public byte[] Consumer { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Last delivery time, Unix milliseconds.
        /// </summary>
        public long DeliveredUnixMs { get; set; } = 0;

        /// <summary>
        /// Delivery count.
        /// </summary>
        public long DeliveryCount { get; set; } = 1;
    }
}
