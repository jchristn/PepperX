namespace PepperX.Core.DataTypes.Rdb
{
    using System.Collections.Generic;

    /// <summary>
    /// What a stream's RDB value keeps beyond the <see cref="PepperX.Core.DataTypes.Envelopes.StreamEnvelope"/>: the
    /// first entry id, consumer times, entries released with <c>XNACK</c>, and the idempotent-producer state of
    /// Redis 8.12. When absent at encode time, the defaults Redis gives a new stream are written.
    /// </summary>
    public sealed class RdbStreamMetadata
    {
        #region Public-Members

        /// <summary>
        /// First entry id (Redis keeps <c>0-0</c> for an empty stream). Null computes it from the entries.
        /// </summary>
        public StreamId? FirstId { get; set; } = null;

        /// <summary>
        /// Consumer times, one per consumer of every group.
        /// </summary>
        public List<RdbStreamConsumer> Consumers { get; set; } = new List<RdbStreamConsumer>();

        /// <summary>
        /// Entries released with <c>XNACK</c>, per group, in the group's delivery-time order.
        /// </summary>
        public List<RdbStreamNackedEntry> NackedEntries { get; set; } = new List<RdbStreamNackedEntry>();

        /// <summary>
        /// Idempotent-producer record lifetime, seconds (<c>stream-idmp-duration</c>, default 100).
        /// </summary>
        public long IdmpDurationSeconds { get; set; } = 100;

        /// <summary>
        /// Idempotent-producer records kept per producer (<c>stream-idmp-maxsize</c>, default 100).
        /// </summary>
        public long IdmpMaxEntries { get; set; } = 100;

        /// <summary>
        /// Idempotent producers, by producer id.
        /// </summary>
        public List<RdbStreamIdmpProducer> IdmpProducers { get; set; } = new List<RdbStreamIdmpProducer>();

        /// <summary>
        /// Idempotency ids ever added.
        /// </summary>
        public long IidsAdded { get; set; } = 0;

        /// <summary>
        /// Duplicate idempotency ids ever detected.
        /// </summary>
        public long IidsDuplicates { get; set; } = 0;

        #endregion
    }
}
