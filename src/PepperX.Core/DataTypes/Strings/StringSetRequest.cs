namespace PepperX.Core.DataTypes.Strings
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Set a string (<c>SET</c> with every option, <c>SETNX</c>, <c>SETEX</c>, <c>PSETEX</c>, <c>GETSET</c>).
    /// Replaces a value of any type unless a condition or <see cref="ReturnOldValue"/> requires a string.
    /// </summary>
    public sealed class StringSetRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// The new value.
        /// </summary>
        public byte[] Value { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Write condition.
        /// </summary>
        public StringConditionEnum Condition { get; set; } = StringConditionEnum.Always;

        /// <summary>
        /// For <c>IFEQ</c>/<c>IFNE</c> the value to compare; for <c>IFDEQ</c>/<c>IFDNE</c> the digest as 16
        /// lowercase hex characters. Null otherwise.
        /// </summary>
        public byte[]? Comparand { get; set; }

        /// <summary>
        /// An error to raise only when the key holds a string (after the wrong-type check), or null. Redis
        /// validates a digest comparand's length (and <c>DELEX</c>'s condition name) only then; for a missing key
        /// the condition simply fails. The parser sets it; the engine raises it with this exact text.
        /// </summary>
        public string? ConditionError { get; set; }

        /// <summary>
        /// Return the previous value (<c>GET</c> option, <c>GETSET</c>); the old value must be a string or
        /// missing.
        /// </summary>
        public bool ReturnOldValue { get; set; }

        /// <summary>
        /// Expiration (<c>EX</c>, <c>PX</c>, <c>EXAT</c>, <c>PXAT</c>, <c>KEEPTTL</c>);
        /// <see cref="ExpirationKindEnum.None"/> clears any expiry.
        /// </summary>
        public ExpirationSpec Expiration { get; set; } = ExpirationSpec.None;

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
