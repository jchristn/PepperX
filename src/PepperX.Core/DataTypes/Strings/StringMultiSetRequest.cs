namespace PepperX.Core.DataTypes.Strings
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Set several strings atomically (<c>MSET</c>, <c>MSETNX</c>, <c>MSETEX</c>). A key named twice takes its
    /// last value.
    /// </summary>
    public sealed class StringMultiSetRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Keys and values in argument order.
        /// </summary>
        public List<StringKeyValue> Entries { get; set; } = new List<StringKeyValue>();

        /// <summary>
        /// <see cref="StringConditionEnum.Always"/>, <see cref="StringConditionEnum.IfNotExists"/> (none of the
        /// keys exist), or <see cref="StringConditionEnum.IfExists"/> (all of them exist).
        /// </summary>
        public StringConditionEnum Condition { get; set; } = StringConditionEnum.Always;

        /// <summary>
        /// Expiration for every key (<c>MSETEX</c>); <see cref="ExpirationKindEnum.None"/> clears expiries as
        /// <c>MSET</c> does.
        /// </summary>
        public ExpirationSpec Expiration { get; set; } = ExpirationSpec.None;

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            List<string> keys = new List<string>();
            foreach (StringKeyValue item in Entries) keys.Add(item.Key);
            return keys;
        }

        #endregion
    }
}
