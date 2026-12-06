namespace PepperX.Core.Memory
{
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// A consumer of a stream consumer group: its name, seen and active times, and the identifiers it has
    /// pending. Pending entries change only through <see cref="MemoryStreamValue"/> so accounting stays exact.
    /// </summary>
    public sealed class MemoryStreamConsumer
    {
        #region Public-Members

        /// <summary>
        /// Consumer name.
        /// </summary>
        public ByteKey Name { get; }

        /// <summary>
        /// Last time the consumer was seen, Unix milliseconds.
        /// </summary>
        public long SeenTimeMs { get; set; }

        /// <summary>
        /// Last time the consumer read or claimed an entry, Unix milliseconds, or -1.
        /// </summary>
        public long ActiveTimeMs { get; set; } = -1;

        /// <summary>
        /// Pending identifiers, ascending.
        /// </summary>
        public IReadOnlyCollection<StreamId> Pending
        {
            get
            {
                return _Pending;
            }
        }

        #endregion

        #region Private-Members

        private readonly SortedSet<StreamId> _Pending = new SortedSet<StreamId>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a consumer.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="nowMs">Creation time, Unix milliseconds.</param>
        public MemoryStreamConsumer(ByteKey name, long nowMs)
        {
            Name = name;
            SeenTimeMs = nowMs;
        }

        #endregion

        #region Internal-Methods

        internal SortedSet<StreamId> PendingSet
        {
            get
            {
                return _Pending;
            }
        }

        #endregion
    }
}
