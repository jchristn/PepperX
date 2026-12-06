namespace PepperX.Core.DataTypes.Envelopes
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A stream consumer group as the envelope carries it. On write, the group is restored with its last
    /// delivered id, entries-read counter, and consumers; pending entries are not restored.
    /// </summary>
    public sealed class StreamGroupSnapshot
    {
        /// <summary>
        /// Group name bytes.
        /// </summary>
        public byte[] Name { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Last delivered id.
        /// </summary>
        public StreamId LastDeliveredId { get; set; } = StreamId.Min;

        /// <summary>
        /// Entries read (Redis <c>entries-read</c>), or null when Redis would report it as unknown.
        /// </summary>
        public long? EntriesRead { get; set; } = null;

        /// <summary>
        /// Consumer names.
        /// </summary>
        public List<byte[]> Consumers { get; set; } = new List<byte[]>();

        /// <summary>
        /// Pending entries (informational; ignored on write).
        /// </summary>
        public long Pending { get; set; } = 0;

        /// <summary>
        /// The pending entries themselves. Snapshots keep them; the JSON envelope neither renders nor restores
        /// them.
        /// </summary>
        public List<StreamPendingEntry> PendingEntries { get; set; } = new List<StreamPendingEntry>();
    }
}
