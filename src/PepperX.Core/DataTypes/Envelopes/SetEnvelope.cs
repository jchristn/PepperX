namespace PepperX.Core.DataTypes.Envelopes
{
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// A set: members in member-byte order.
    /// </summary>
    public sealed class SetEnvelope : ValueEnvelope
    {
        /// <inheritdoc />
        public override ValueTypeEnum ValueType => ValueTypeEnum.Set;

        /// <summary>
        /// Members.
        /// </summary>
        public List<byte[]> Members { get; set; } = new List<byte[]>();

        /// <inheritdoc />
        public override long PresentCount() => Members.Count;
    }
}
