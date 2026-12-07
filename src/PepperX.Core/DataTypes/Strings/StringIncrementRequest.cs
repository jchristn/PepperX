namespace PepperX.Core.DataTypes.Strings
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Add an integer to a string holding a 64-bit integer, treating a missing key as 0 (<c>INCR</c>,
    /// <c>DECR</c>, <c>INCRBY</c>, <c>DECRBY</c>).
    /// </summary>
    public sealed class StringIncrementRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Amount to add (negative for <c>DECR</c>/<c>DECRBY</c>; the parser rejects <c>DECRBY</c> of the minimum
        /// value).
        /// </summary>
        public long Delta { get; set; } = 1;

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
