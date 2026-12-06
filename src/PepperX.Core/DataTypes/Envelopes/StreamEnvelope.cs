namespace PepperX.Core.DataTypes.Envelopes
{
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// A stream: entries in id order, the last generated id, and consumer groups.
    /// </summary>
    public sealed class StreamEnvelope : ValueEnvelope
    {
        /// <inheritdoc />
        public override ValueTypeEnum ValueType => ValueTypeEnum.Stream;

        /// <summary>
        /// Entries, in increasing id order.
        /// </summary>
        public List<StreamEntry> Entries { get; set; } = new List<StreamEntry>();

        /// <summary>
        /// The stream's last generated id (informational on write; the restored stream's last id is its
        /// greatest entry id).
        /// </summary>
        public StreamId LastId { get; set; } = StreamId.Min;

        /// <summary>
        /// Entries ever added (Redis <c>entries-added</c>). Snapshots keep it; the envelope does not carry it,
        /// and a stream written from an envelope starts it at its entry count.
        /// </summary>
        public long EntriesAdded { get; set; } = 0;

        /// <summary>
        /// Greatest deleted entry id (Redis <c>max-deleted-entry-id</c>). Snapshots keep it.
        /// </summary>
        public StreamId MaxDeletedId { get; set; } = StreamId.Min;

        /// <summary>
        /// Consumer groups, by name.
        /// </summary>
        public List<StreamGroupSnapshot> Groups { get; set; } = new List<StreamGroupSnapshot>();

        /// <inheritdoc />
        public override long PresentCount() => Entries.Count;
    }
}
