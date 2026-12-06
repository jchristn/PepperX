namespace PepperX.Core.DataTypes.Envelopes
{
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// A list: elements head to tail. Duplicates are allowed.
    /// </summary>
    public sealed class ListEnvelope : ValueEnvelope
    {
        /// <inheritdoc />
        public override ValueTypeEnum ValueType => ValueTypeEnum.List;

        /// <summary>
        /// Elements, head first.
        /// </summary>
        public List<byte[]> Elements { get; set; } = new List<byte[]>();

        /// <inheritdoc />
        public override long PresentCount() => Elements.Count;
    }
}
