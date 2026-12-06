namespace PepperX.Core.DataTypes.Bits
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Combine strings bitwise into a destination (<c>BITOP</c>), per <see cref="RedisBitOperations.BitOp"/>. An
    /// empty result deletes the destination.
    /// </summary>
    public sealed class BitOperationRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The operation.
        /// </summary>
        public BitOpEnum Operation { get; set; } = BitOpEnum.And;

        /// <summary>
        /// Destination key.
        /// </summary>
        public string Destination { get; set; } = String.Empty;

        /// <summary>
        /// Source keys (one for <c>NOT</c>; at least two for <c>DIFF</c>, <c>DIFF1</c>, and <c>ANDOR</c>).
        /// </summary>
        public List<string> Sources { get; set; } = new List<string>();

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            List<string> keys = new List<string>();
            keys.Add(Destination);
            keys.AddRange(Sources);
            return keys;
        }

        #endregion
    }
}
