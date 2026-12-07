namespace PepperX.Core.Memory
{
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// A stream consumer group: last delivered identifier, entries read, consumers, and the pending entries
    /// list indexed by identifier (and by consumer, on each <see cref="MemoryStreamConsumer"/>). Consumers and
    /// pending entries change only through <see cref="MemoryStreamValue"/> so accounting stays exact.
    /// </summary>
    public sealed class MemoryStreamGroup
    {
        #region Public-Members

        /// <summary>
        /// Group name.
        /// </summary>
        public ByteKey Name { get; }

        /// <summary>
        /// Last delivered identifier.
        /// </summary>
        public StreamId LastDeliveredId { get; set; }

        /// <summary>
        /// Logical entries read counter, or -1 when unknown (Redis <c>entries-read</c>).
        /// </summary>
        public long EntriesRead { get; set; } = -1;

        /// <summary>
        /// Consumers by name.
        /// </summary>
        public IReadOnlyDictionary<ByteKey, MemoryStreamConsumer> Consumers
        {
            get
            {
                return _Consumers;
            }
        }

        /// <summary>
        /// Pending entries by identifier, ascending.
        /// </summary>
        public IReadOnlyDictionary<StreamId, MemoryStreamPendingEntry> Pending
        {
            get
            {
                return _Pending;
            }
        }

        #endregion

        #region Private-Members

        private readonly Dictionary<ByteKey, MemoryStreamConsumer> _Consumers = new Dictionary<ByteKey, MemoryStreamConsumer>();
        private readonly SortedDictionary<StreamId, MemoryStreamPendingEntry> _Pending = new SortedDictionary<StreamId, MemoryStreamPendingEntry>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a group.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="lastDeliveredId">Starting last delivered identifier.</param>
        public MemoryStreamGroup(ByteKey name, StreamId lastDeliveredId)
        {
            Name = name;
            LastDeliveredId = lastDeliveredId;
        }

        #endregion

        #region Internal-Methods

        internal Dictionary<ByteKey, MemoryStreamConsumer> ConsumerMap
        {
            get
            {
                return _Consumers;
            }
        }

        internal SortedDictionary<StreamId, MemoryStreamPendingEntry> PendingMap
        {
            get
            {
                return _Pending;
            }
        }

        #endregion
    }
}
