namespace PepperX.Core.DataTypes.Envelopes
{
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// A hash: fields in field-byte order, with optional field expiries.
    /// </summary>
    public sealed class HashEnvelope : ValueEnvelope
    {
        /// <inheritdoc />
        public override ValueTypeEnum ValueType => ValueTypeEnum.Hash;

        /// <summary>
        /// Fields.
        /// </summary>
        public List<HashFieldEntry> Fields { get; set; } = new List<HashFieldEntry>();

        /// <inheritdoc />
        public override long PresentCount() => Fields.Count;
    }
}
