namespace PepperX.Core.DataTypes.Bits
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Find the first bit with a value (<c>BITPOS</c>), per <see cref="RedisBitOperations.BitPos"/>.
    /// </summary>
    public sealed class BitPositionRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// 0 or 1.
        /// </summary>
        public int Bit { get; set; }

        /// <summary>
        /// Range start, or null.
        /// </summary>
        public long? Start { get; set; }

        /// <summary>
        /// Range end, or null (an explicit end changes the rule for a clear bit past the end).
        /// </summary>
        public long? End { get; set; }

        /// <summary>
        /// Offsets are bits rather than bytes.
        /// </summary>
        public bool BitUnit { get; set; }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            return new string[] { Key };
        }

        #endregion
    }
}
