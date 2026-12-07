namespace PepperX.Core.DataTypes.Strings
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Delete a key, optionally only when its string value or digest matches (<c>DELEX</c>, Redis 8.4).
    /// </summary>
    public sealed class StringDeleteIfRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// <see cref="StringConditionEnum.Always"/>, <c>IfEqual</c>, <c>IfNotEqual</c>, <c>IfDigestEqual</c>, or
        /// <c>IfDigestNotEqual</c>.
        /// </summary>
        public StringConditionEnum Condition { get; set; } = StringConditionEnum.Always;

        /// <summary>
        /// Value or digest to compare, or null when unconditional.
        /// </summary>
        public byte[]? Comparand { get; set; }

        /// <summary>
        /// An error to raise only when the key holds a string (after the wrong-type check), or null. Redis
        /// validates a digest comparand's length (and <c>DELEX</c>'s condition name) only then; for a missing key
        /// the condition simply fails. The parser sets it; the engine raises it with this exact text.
        /// </summary>
        public string? ConditionError { get; set; }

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
