namespace PepperX.Core.DataTypes.Envelopes
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One stream entry: its id and its field, value pairs as a flat list (Redis allows a field name to repeat
    /// within an entry).
    /// </summary>
    public sealed class StreamEntry
    {
        /// <summary>
        /// Entry id.
        /// </summary>
        public StreamId Id { get; }

        /// <summary>
        /// Field, value, field, value, and so on. Always an even, non-zero count.
        /// </summary>
        public IReadOnlyList<byte[]> Fields { get; }

        /// <summary>
        /// Instantiate an entry.
        /// </summary>
        /// <param name="id">Entry id.</param>
        /// <param name="fields">Flat field, value list.</param>
        public StreamEntry(StreamId id, IReadOnlyList<byte[]> fields)
        {
            if (fields == null) throw new ArgumentNullException(nameof(fields));
            if (fields.Count == 0 || fields.Count % 2 != 0) throw new ArgumentException("A stream entry needs one or more field, value pairs.", nameof(fields));
            Id = id;
            Fields = fields;
        }
    }
}
