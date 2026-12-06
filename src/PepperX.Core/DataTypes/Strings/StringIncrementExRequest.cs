namespace PepperX.Core.DataTypes.Strings
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Increment with bounds and an expiry in one step (<c>INCREX</c>, Redis 8.8). A missing key counts as 0.
    /// </summary>
    public sealed class StringIncrementExRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Float mode (<c>BYFLOAT</c>) rather than integer mode (<c>BYINT</c> or no increment).
        /// </summary>
        public bool IsFloat { get; set; }

        /// <summary>
        /// Integer increment (<c>BYINT</c>, default 1).
        /// </summary>
        public long IntegerDelta { get; set; } = 1;

        /// <summary>
        /// Float increment (<c>BYFLOAT</c>).
        /// </summary>
        public double FloatDelta { get; set; }

        /// <summary>
        /// Integer lower bound (<c>LBOUND</c> in integer mode).
        /// </summary>
        public long? IntegerLowerBound { get; set; }

        /// <summary>
        /// Integer upper bound (<c>UBOUND</c> in integer mode).
        /// </summary>
        public long? IntegerUpperBound { get; set; }

        /// <summary>
        /// Float lower bound (<c>LBOUND</c> in float mode).
        /// </summary>
        public double? FloatLowerBound { get; set; }

        /// <summary>
        /// Float upper bound (<c>UBOUND</c> in float mode).
        /// </summary>
        public double? FloatUpperBound { get; set; }

        /// <summary>
        /// <c>SATURATE</c>: clamp to the bounds (or the type limits) instead of refusing an out-of-bounds result.
        /// </summary>
        public bool Saturate { get; set; }

        /// <summary>
        /// Expiry to set (<c>EX</c>, <c>PX</c>, <c>EXAT</c>, <c>PXAT</c>, <c>PERSIST</c>);
        /// <see cref="ExpirationKindEnum.None"/> keeps the current expiry.
        /// </summary>
        public ExpirationSpec Expiration { get; set; } = ExpirationSpec.None;

        /// <summary>
        /// <c>ENX</c>: set the expiry only when the key has none.
        /// </summary>
        public bool OnlyIfNoExpiry { get; set; }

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
