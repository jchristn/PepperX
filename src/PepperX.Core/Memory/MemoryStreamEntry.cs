namespace PepperX.Core.Memory
{
    using System;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// One stream entry: its identifier and its field-value pairs, stored flat (field, value, field, value).
    /// Immutable.
    /// </summary>
    public sealed class MemoryStreamEntry
    {
        #region Public-Members

        /// <summary>
        /// Entry identifier.
        /// </summary>
        public StreamId Id
        {
            get
            {
                return _Id;
            }
        }

        /// <summary>
        /// Fields and values, alternating.
        /// </summary>
        public byte[][] FieldsAndValues
        {
            get
            {
                return _FieldsAndValues;
            }
        }

        /// <summary>
        /// Accounted bytes: per pair, field length plus value length plus 48, and 64 for the entry.
        /// </summary>
        public long AccountedBytes
        {
            get
            {
                return _AccountedBytes;
            }
        }

        #endregion

        #region Private-Members

        private readonly StreamId _Id;
        private readonly byte[][] _FieldsAndValues;
        private readonly long _AccountedBytes;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an entry.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="fieldsAndValues">Fields and values, alternating (an even count; owned afterwards).</param>
        public MemoryStreamEntry(StreamId id, byte[][] fieldsAndValues)
        {
            if (fieldsAndValues == null) throw new ArgumentNullException(nameof(fieldsAndValues));
            if (fieldsAndValues.Length % 2 != 0) throw new ArgumentException("Fields and values must pair up.", nameof(fieldsAndValues));
            _Id = id;
            _FieldsAndValues = fieldsAndValues;
            long bytes = MemoryAccountant.StreamEntryBytes;
            for (int i = 0; i < fieldsAndValues.Length; i += 2)
                bytes += MemoryAccountant.StreamFieldBytes(fieldsAndValues[i].Length, fieldsAndValues[i + 1].Length);
            _AccountedBytes = bytes;
        }

        #endregion
    }
}
