namespace PepperX.Core.DataTypes.Envelopes
{
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// A sorted set: members by score, then member bytes. Geo keys are sorted sets whose scores are 52-bit
    /// geohashes.
    /// </summary>
    public sealed class SortedSetEnvelope : ValueEnvelope
    {
        /// <inheritdoc />
        public override ValueTypeEnum ValueType => ValueTypeEnum.SortedSet;

        /// <summary>
        /// Entries.
        /// </summary>
        public List<SortedSetEntry> Entries { get; set; } = new List<SortedSetEntry>();

        /// <inheritdoc />
        public override long PresentCount() => Entries.Count;
    }
}
